//======================================================================================
// 文件：Form1.cs
// 项目：WinFrm-Ha-PCB（C# WinForm + HALCON 24.05 Progress）
// 功能：PCB 针脚检测 —— 用形状模板把 PCB 定位，再在定位点上下各取一条带状 ROI，
//       统计两排针脚的个数；上下各 14 个判 OK，否则判 NG
//--------------------------------------------------------------------------------------
// 算法总流程（与 button2_Click 内的注释分段一一对应）
//   步骤 1  载入形状模板：Model\DLB.shm（由本文件中被注释掉的那段代码预先训练生成）
//   步骤 2  find_shape_model 全角度搜索（-360°~+360°），得到 Row / Column / Angle / Score
//   步骤 3  以上下各偏移 100 像素、沿角度旋转的 320×40 矩形作 ROI（半长 160、半宽 20）
//   步骤 4  两个 ROI 内各自 threshold(100,255) → connection → select_shape(area 150~9999)
//   步骤 5  area_center 取针脚个数与中心坐标，areaTop.Length / areaBottem.Length 即针脚数
//   步骤 6  上下均为 14 个 → 写 "OK"，否则写 "NG"
//--------------------------------------------------------------------------------------
// 编程接口
//   与 WinFrm-Ha-CarSB 相同，全部使用 HALCON 的面向对象封装（HImage / HRegion / HShapeModel），
//   不再写 HOperatorSet.xxx(...) 的过程式调用。返回值约定：算子的第一个输出作为方法返回值，
//   其余输出用 out 参数带出，例如 AreaCenter(out row, out column) 的返回值是面积。
//   窗口控件同样使用 HSmartWindowControl，显示范围靠 SetFullImagePart() 自适应。
//--------------------------------------------------------------------------------------
// 运行前提
//   1. 平台目标必须是 x64：HALCON 24.05 只提供 64 位运行库（bin\x64-win64）；
//   2. 模板文件必须位于 exe 同目录下的 Model 子目录（代码取 Application.StartupPath\Model），
//      缺失时 new HShapeModel(path) 会抛异常；当前目录下同时存在 DLB.shm 与 pcb.shm，
//      代码读取的是 DLB.shm，换模板时注意改这一行；
//   3. 被检图为 PCB 正面、针脚与背景反差足够的图像（针脚取亮区，阈值 100 起）。
//--------------------------------------------------------------------------------------
// 窗体控件与事件对应关系
//   button1（打开图片）  -> button1_Click   选择图像并显示到左侧窗口
//   button2（检测图像）  -> button2_Click   模板定位、针脚计数、结果写右侧窗口
//   hSmartWindowControl1 / hSmartWindowControl2   原图窗口（左） / 结果窗口（右）
//   listBox1            操作日志，只记录"载入图像"
//   dataGridView1       预留的数据表格，本工程未写入
//======================================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Data.Common;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using HalconDotNet;

namespace WinFrm_Ha_PCB
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }
        HImage hi_Image, yangPinImage, yangPinReduce, imageReduceTop, imageReduceBottem;
        HTuple Row, Column, Angle, Score;
        HTuple areaTop, rowTop, columnTop;
        HTuple rowBottem, columnBottem, areaBottem;
        HRegion regionRectangle, regionRectangleTop, regionThreshold, connectedRegions, selectedRegions;
        HRegion regionRectangleBottem;
        HShapeModel shapeModel;
        private void button1_Click(object sender, EventArgs e)
        {
            // OpenFileDialog：选择本地图像文件
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择图片";                                   // 对话框标题
            ofd.RestoreDirectory = true;                                  // 每次打开回到上次的目录
            ofd.Filter = "图像文件|*.png;*.jpg;*.bmp;*.jpeg";              // 过滤常见图像格式
            ofd.Multiselect = false;                                      // 只允许选一张
            if (ofd.ShowDialog() != DialogResult.OK) { return; }      // 用户点了取消，直接结束
            // 重复打开图片时，先把上一张图释放掉，否则每打开一次就泄漏一张图像的内存
            if (hi_Image != null && hi_Image.IsInitialized())
            {
                hi_Image.Dispose();
            }
            hi_Image = new HImage(ofd.FileName);
            // disp_obj：把图像画到窗口上。HalconWindow 是 HWindowControl 里真正的绘图窗口句柄
            hSmartWindowControl1.HalconWindow.DispObj(hi_Image);
            // 
            hSmartWindowControl1.SetFullImagePart();

            // 操作日志：SafeFileName 只取文件名，不带路径，显示更清爽
            listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  载入图像：" + ofd.SafeFileName);
        }
        private void button2_Click(object sender, EventArgs e)
        {
            // ---------------- 模板的两种用法（下面的注释块是"建模板"，实际跑的是"用模板"） ----------------
            // 建模板（训练阶段，只需在 HDevelop 或本程序里跑一次，产物保存为 .shm 文件）：
            //   读标准图 → 用矩形 ROI 圈出要匹配的特征 → create_shape_model 生成 HShapeModel
            //   → write_shape_model 存盘。下面被注释掉的五行就是这一过程。
            // 用模板（检测阶段，每次检测都要跑）：
            //   直接 new HShapeModel(路径) 从 .shm 读入，再 FindShapeModel 在待检图中搜索。
            // 两种用法不要混：建模板要用标准图，用模板要用被检图。
            //string path = Path.Combine(Application.StartupPath, "yangPin.png");
            //yangPinImage = new HImage(path);
            ////声明一个矩形区域
            //regionRectangle = new HRegion(183.0, 148, 308, 458);
            //// 裁剪矩形区域
            //yangPinReduce = yangPinImage.ReduceDomain(regionRectangle);
            //// 创建模板
            //shapeModel = new HShapeModel(yangPinReduce, "auto", (new HTuple(360)).TupleRad(), (new HTuple(-360)).TupleRad(), "auto", "auto", "","auto", "auto");
            // 从 .shm 文件读入已训练好的形状模板（检测阶段的标准做法）
            string path = Path.Combine(Application.StartupPath, "Model", "DLB.shm");
            shapeModel = new HShapeModel(path);
            //模板匹配
            // find_shape_model 参数依次是：待检图、起始角、终止角、最小得分 0.5、最多匹配个数 1、
            //   最大重叠 0.5（只找一个时可任意）、亚像素模式 "least_squares"、
            //   金字塔层数 0（自动）、贪心阈值 0.9；
            //   输出 Row / Column / Angle / Score，各是一个长度为 1 的 tuple（只找到一个匹配）。
            //   注意：Score 这里取到后没有参与判定，即"匹配得不准"也不会被拦下，属于待改进点。
            shapeModel.FindShapeModel(hi_Image, (new HTuple(-360)).TupleRad(), (new HTuple(360)).TupleRad(), 0.5, 1, 0.5, "least_squares", 0, 0.9, out Row, out Column, out Angle, out Score);
            //模板匹配的上半部分
            // gen_rectangle2 的参数顺序是：中心行、中心列、角度、半长、半宽（不是左上角+宽高）。
            // 中心点取在匹配点的偏移位置：行减 100×cosθ、列减 100×sinθ，即沿某个方向平移 100 像素；
            // 矩形随 θ 一起旋转，因此针脚倾斜时 ROI 仍贴合针脚排列方向（半长 160、半宽 20，实际 320×40）。
            // 待核实：沿角度 θ 方向的单位向量严格写应为（sinθ, cosθ）作用于（行, 列），
            //         此处用的是（cosθ, sinθ），相当于方向旋转了 90°；实测能取到针脚，改动前请先核对落点。
            regionRectangleTop = new HRegion();
            regionRectangleTop.GenRectangle2(Row - (100 * (Angle.TupleCos())), Column - (100 * (Angle.TupleSin())), Angle, 160, 20);
            // 采集针脚的上半部分区域，返回图像
            imageReduceTop = hi_Image.ReduceDomain(regionRectangleTop);
            // 阈值分割
            regionThreshold = imageReduceTop.Threshold(100.0, 255);
            // 联通
            connectedRegions = regionThreshold.Connection();
            // 特征提取
            selectedRegions = connectedRegions.SelectShape("area", "and", 150, 9999);
            // 获得针脚的上半部分区域中心点坐标和面积
            areaTop = selectedRegions.AreaCenter(out rowTop, out columnTop);

            //模板匹配的下半部分
            // 注意：regionThreshold、connectedRegions、selectedRegions 三个字段在这里被第二次赋值，
            //       上半部分的中间结果会被直接覆盖。之所以不影响结论，是因为上半部分的针脚个数
            //       已经通过 AreaCenter 取到 areaTop 里，后续只用到这条数据，不再用中间区域。
            regionRectangleBottem = new HRegion();
            regionRectangleBottem.GenRectangle2(Row + (100 * (Angle.TupleCos())), Column + (100 * (Angle.TupleSin())), Angle, 160, 20);
            // 采集针脚的下半部分区域，返回图像
            imageReduceBottem = hi_Image.ReduceDomain(regionRectangleBottem);
            // 阈值分割
            regionThreshold = imageReduceBottem.Threshold(100.0, 255);
            // 联通
            connectedRegions = regionThreshold.Connection();
            // 特征提取
            selectedRegions = connectedRegions.SelectShape("area", "and", 150, 9999);
            // 获得针脚的下半部分区域中心点坐标和面积
            areaBottem = selectedRegions.AreaCenter(out rowBottem, out columnBottem);

            hSmartWindowControl2.HalconWindow.DispObj(hi_Image);
            HTuple handler = hSmartWindowControl2.HalconWindow;
            // set_tposition 的坐标是（行, 列），从窗口左上角算起，与图像坐标无关
            HOperatorSet.SetTposition(handler, 12, 12);
            // areaTop.Length 就是上半部分检出的区域个数（每颗针脚一个连通域），即针脚数；
            // 14 是该型号 PCB 单排针脚的规格值，属于硬编码，换型号（如 16 脚）必须同步修改。
            // 判定为"上下都恰好 14 个"才 OK：少一颗（缺针/漏焊）或多一颗（连锡）都判 NG。
            if (areaTop.Length == 14 && areaBottem.Length == 14)
            {
                // 下面两行 disp_message 是备选写法：它能一次设定颜色与底框，比 write_string 好看，
                // 但 HalconAPI 这个类只存在于 WinFrm-Ha-bister 工程，本工程没有引用它，
                // 取消注释会直接编译失败（若要启用，需把 HalconAPI.cs 复制进本工程）。
                //HalconAPI.disp_message(handler, "OK", "window", 12, 12, "forest green", "true");
                HOperatorSet.WriteString(handler, "OK");
            }
            else
            {
                //HalconAPI.disp_message(handler, "NG", "window", 12, 12, "red", "true");
                HOperatorSet.WriteString(handler, "NG");
            }
        }

        //----------------------------------------------------------------------------------
        // 已知问题（按代码现状记录，未修改逻辑）
        //   1. 无 try/catch 与前置判空：未载入图像就点"检测图像"，hi_Image 为 null，
        //      FindShapeModel 会抛异常；模板文件缺失时 new HShapeModel(path) 同样直接抛异常；
        //   2. 中间对象（regionRectangleTop / imageReduceTop / regionThreshold / connectedRegions /
        //      selectedRegions / shapeModel）均未 Dispose，连续检测会造成句柄持续增长；
        //   3. Score 输出未参与判定，模板匹配"匹配失败"或"匹配偏了"时依然会往下算，
        //      建议加一句 Score < 0.7 就判 NG 并跳出；
        //   4. 针脚数 14 是硬编码，换型号必须改；两个 ROI 的偏移量 100 与矩形尺寸 320×40
        //      同样与当前相机分辨率绑定；
        //   5. 结果显示只写 "OK"/"NG" 两个字，既不标出缺针位置，也不写入 listBox1 / dataGridView1，
        //      排查不良品时无法知道是哪一颗针脚有问题；
        //   6. 右侧窗口直接 DispObj(hi_Image) 后没有调用 SetFullImagePart()，
        //      图像尺寸大于窗口时会只显示左上角一块。
        //----------------------------------------------------------------------------------
    }
}
