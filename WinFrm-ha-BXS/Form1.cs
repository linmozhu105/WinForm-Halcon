//======================================================================================
// 文件：Form1.cs
// 项目：WinFrm-ha-BXS（C# WinForm + HALCON 24.05 Progress）
// 功能：彩色保险丝颜色识别与计数 —— 对应 HDevelop 例程《color_fuses.hdev》
//       按颜色把同一幅图里的保险丝分成 5 档（5A / 10A / 15A / 20A / 30A），
//       在每颗保险丝中心写出"颜色 + 额定电流"，并在左侧逐类汇总数量
//--------------------------------------------------------------------------------------
// 算法总流程（与 button2_Click 内的 6 个步骤一一对应）
//   步骤 1  右侧窗口先铺底图，避免最后重绘把标注覆盖
//   步骤 2  decompose3：把三通道彩色图拆成 R / G / B
//   步骤 3  trans_from_rgb：RGB 转 HSV，得到 色调 H、饱和度 S、亮度 I
//   步骤 4  threshold：在饱和度通道上取 60~255，得到"彩色像素掩膜"
//   步骤 5  reduce_domain：把色调通道裁剪到彩色掩膜内，排除灰白背景干扰
//   步骤 6  逐类循环：色调阈值 → 连通域 → 填孔 → 面积筛选 → 写中心标注 → 汇总数量
//--------------------------------------------------------------------------------------
// 为什么用 HSV 而不是 RGB
//   同一种颜色的保险丝，在 RGB 三个通道上的数值会随光照强弱同时变化，
//   单纯用 R/G/B 阈值很难把"橙"和"红"分开；转到 HSV 后，颜色信息集中在 H（色调）上，
//   亮度变化只影响 V（亮度），因此按 H 分段即可稳定区分颜色。
//   HALCON 中 H 的取值范围是 0~255（不是 0~360），本工程用的就是 0~255 的刻度。
//--------------------------------------------------------------------------------------
// 运行前提
//   1. 平台目标必须是 x64：HALCON 24.05 只提供 64 位运行库（bin\x64-win64）；
//   2. PATH 中需包含 %HALCONROOT%\bin\x64-win64，否则加载不到 halcon.dll；
//   3. 图像中的保险丝应为同一规格、同一拍摄高度，面积区间 6000~20000 才有效。
//--------------------------------------------------------------------------------------
// 窗体控件与事件对应关系
//   button1（打开图片）  -> button1_Click   选择图像并显示到左侧原图窗口
//   button2（检测图像）  -> button2_Click   执行颜色分类并把标注写到右窗口
//   hWindowControl1     原图显示窗口（左侧）
//   hWindowControl2     检测结果显示窗口（右侧，图像打底 + 文字标注）
//   dataGridView1       预留的数据表格，本工程未写入
//   （本窗体没有 listBox，分类结果只显示在 HALCON 窗口上）
//======================================================================================

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using HalconDotNet;

namespace WinFrm_ha_BXS
{
    /// <summary>
    /// 彩色保险丝颜色识别窗体
    /// 处理流程：打开图像 → RGB 分解 → 转 HSV 颜色空间 → 按饱和度提取彩色区域
    ///           → 逐类按色调分割 → 面积过滤 → 取中心位置写标注
    /// 对应 HDevelop 例程：color_fuses.hdev（classify fuses by color）
    /// 坐标系约定：Row 行号向下增大，Column 列号向右增大，单位为像素
    /// </summary>
    public partial class Form1 : Form
    {
        /// <summary>
        /// 窗体构造函数：调用设计器生成的 InitializeComponent，创建并布局全部控件
        /// </summary>
        public Form1()
        {
            InitializeComponent();
        }

        // ==================== 1. 五类保险丝配置（下标一一对应） ====================

        /// <summary>保险丝额定档位（A），与 FuseColors、HueRanges 使用同一套下标</summary>
        List<int> FuseTypes = new List<int> { 5, 10, 15, 20, 30 };

        /// <summary>
        /// 每类颜色在 HSV 色调（H）通道上的取值区间，[下限, 上限] 成对排列：
        /// 下标 0-1 橙 10-30；2-3 红 0-10；4-5 蓝 125-162；6-7 黄 30-64；8-9 绿 96-128
        /// </summary>
        List<int> HueRanges = new List<int> { 10, 30, 0, 10, 125, 162, 30, 64, 96, 128 };

        /// <summary>五类颜色名称，仅用于窗口标注文字显示</summary>
        List<string> FuseColors = new List<string> { "Orange", "Red", "Blue", "Yellow", "Green" };

        // ==================== 2. 输入图像相关 ====================

        /// <summary>当前打开的被测图像（按钮之间保留，检测结束后不释放）</summary>
        private HObject ho_Image;

        /// <summary>图像宽（列数）、高（行数），由 get_image_size 输出</summary>
        private HTuple width, height;

        /// <summary>选中图片的完整路径</summary>
        private HTuple filePath;

        // ==================== 3. 颜色空间分解中间结果 ====================

        /// <summary>RGB 三通道分解结果：红、绿、蓝</summary>
        HObject ho_ImageR, ho_ImageG, ho_ImageB;

        /// <summary>HSV 三通道：色调 Hue、饱和度 Saturation、亮度 Intensity</summary>
        HObject ho_Hue, ho_Saturation, ho_Intensity;

        /// <summary>饱和度掩膜（彩色像素集合）；色调通道经饱和度掩膜裁剪后的区域</summary>
        HObject ho_Saturated, ho_HueSaturated;

        // ==================== 4. 当前颜色分类链（每轮循环复用，用完释放） ====================

        /// <summary>当前颜色阈值区域 → 连通域 → 填充孔洞后区域 → 面积筛选后区域</summary>
        HObject ho_CurrentFuse, ho_CurrentFuseConn, ho_CurrentFuseFill, ho_CurrentFuseSel;

        // ==================== 5. 判定结果 ====================

        /// <summary>各筛选后区域的面积元组；各区域中心行；各区域中心列</summary>
        HTuple hv_FuseArea, hv_Row1, hv_Column1;

        /// <summary>
        /// 打开图片：弹出文件选择框，读取图像并显示到左侧窗口
        /// </summary>
        private void button1_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = "请选择检测图片";
            openFileDialog.RestoreDirectory = true;
            openFileDialog.Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff";
            openFileDialog.Multiselect = false;

            if (openFileDialog.ShowDialog() == DialogResult.OK)
            {
                filePath = openFileDialog.FileName;

                // 重新读图前先释放上一张图像句柄，避免反复打开导致句柄堆积
                if (ho_Image != null)
                {
                    ho_Image.Dispose();
                }

                // read_image：按路径读取图像，结果存入 ho_Image
                HOperatorSet.ReadImage(out ho_Image, filePath);

                // get_image_size：取图像尺寸，输出顺序为（宽, 高），对应列数、行数
                HOperatorSet.GetImageSize(ho_Image, out width, out height);

                // set_part：设置窗口显示的图像区域，四参数为（起始行, 起始列, 结束行, 结束列）
                // （0, 0, 高-1, 宽-1）表示整幅图自适应铺满窗口
                HOperatorSet.SetPart(hWindowControl1.HalconWindow, 0, 0, height - 1, width - 1);

                // disp_obj：把图像绘制到左侧窗口
                hWindowControl1.HalconWindow.DispObj(ho_Image);
            }
        }

        /// <summary>
        /// 检测结果：分解颜色空间 → 饱和度筛选 → 逐类色调分割 → 面积过滤 → 中心位置写标注
        /// </summary>
        private void button2_Click(object sender, EventArgs e)
        {
            // 前置检查：未打开图像时提示并直接返回
            if (ho_Image == null || !ho_Image.IsInitialized())
            {
                MessageBox.Show("请先选择一张图像！", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                // 1. 右侧窗口先铺背景图：先 set_part 整幅图自适应，再 disp_obj 打底，
                //    后续文字写在图像上层，避免最后重绘图像把标注覆盖
                HOperatorSet.SetPart(hWindowControl2.HalconWindow, 0, 0, height - 1, width - 1);
                hWindowControl2.HalconWindow.DispObj(ho_Image);

                // 2. decompose3：三通道彩色图分解为 R、G、B 三个单通道图像
                FreeObject(ho_ImageR, ho_ImageG, ho_ImageB);
                HOperatorSet.Decompose3(ho_Image, out ho_ImageR, out ho_ImageG, out ho_ImageB);

                // 3. trans_from_rgb：RGB 转 HSV 颜色空间；'hsv' 指定转换模型，
                //    依次输出 色调 Hue、饱和度 Saturation、亮度 Intensity
                FreeObject(ho_Hue, ho_Saturation, ho_Intensity);
                HOperatorSet.TransFromRgb(ho_ImageR, ho_ImageG, ho_ImageB, out ho_Hue, out ho_Saturation, out ho_Intensity, "hsv");

                // 4. threshold：饱和度阈值 60~255，筛掉灰白低饱和像素，得到彩色掩膜 Saturated
                FreeObject(ho_Saturated);
                HOperatorSet.Threshold(ho_Saturation, out ho_Saturated, 60, 255);

                // 5. reduce_domain：把色调通道的定义域裁剪到彩色掩膜上，
                //    后续只在彩色区域内判断色调，排除背景干扰
                FreeObject(ho_HueSaturated);
                HOperatorSet.ReduceDomain(ho_Hue, ho_Saturated, out ho_HueSaturated);

                // 6. 逐类颜色分割：五类依次处理
                for (int i = 0; i < FuseTypes.Count; i++)
                {
                    // 6.1 threshold：在色调通道上取当前颜色的色调区间（下限、上限）
                    FreeObject(ho_CurrentFuse);
                    HOperatorSet.Threshold(ho_HueSaturated, out ho_CurrentFuse, HueRanges[i * 2], HueRanges[i * 2 + 1]);

                    // 6.2 connection：把相邻同色像素连成连通域，每个连通域对应一颗候选保险丝
                    FreeObject(ho_CurrentFuseConn);
                    HOperatorSet.Connection(ho_CurrentFuse, out ho_CurrentFuseConn);

                    // 6.3 fill_up：填充连通域内部孔洞（反光、缝隙造成的空洞）
                    FreeObject(ho_CurrentFuseFill);
                    HOperatorSet.FillUp(ho_CurrentFuseConn, out ho_CurrentFuseFill);

                    // 6.4 select_shape：按面积筛选；'area' 为形状特征，'and' 表示上下限同时满足，
                    //     面积范围 6000~20000 像素，剔除过小碎块和过大粘连区域
                    FreeObject(ho_CurrentFuseSel);
                    HOperatorSet.SelectShape(ho_CurrentFuseFill, out ho_CurrentFuseSel, "area", "and", 6000, 20000);

                    // 6.5 area_center：取每个筛选后区域的面积、中心行、中心列
                    //     三个输出都是 tuple：第 j 个元素对应第 j 颗保险丝，
                    //     hv_FuseArea.Length 就是这一类的个数
                    FreeTuple(hv_FuseArea, hv_Row1, hv_Column1);
                    HOperatorSet.AreaCenter(ho_CurrentFuseSel, out hv_FuseArea, out hv_Row1, out hv_Column1);

                    // 标注文字颜色表：下标与 FuseTypes / FuseColors / HueRanges 完全对齐，
                    // 依次是 橙、红、蓝、黄、绿。颜色只影响文字显示，不参与任何判定，
                    // 因此这里不必与保险丝的真实颜色一致，取的是在深灰窗口背景下最易读的几种
                    string[] labelColors = { "black", "red", "blue", "green", "magenta" };
                    // 循环内：先设颜色，再写字。set_color 是"状态"，设置后一直有效，
                    // 直到下一次 set_color 才改变，所以每轮都要重设一次
                    HOperatorSet.SetColor(hWindowControl2.HalconWindow, labelColors[i]);

                    // 6.6 内层循环：在每颗保险丝中心写标注；hv_FuseArea.Length = 区域个数（保险丝数量）
                    for (int j = 0; j < hv_FuseArea.Length; j++)
                    {
                        // set_tposition：设置当前文字位置（行, 列），WriteString 从该位置开始写
                        HOperatorSet.SetTposition(hWindowControl2.HalconWindow, hv_Row1[j], hv_Column1[j]);
                        HOperatorSet.WriteString(hWindowControl2.HalconWindow, FuseColors[i] + "" + FuseTypes[i] + "Ampere");
                    }

                    // 6.7 当前颜色数量汇总：行 24*(i+1)、列 12，写到窗口左侧
                    HOperatorSet.SetTposition(hWindowControl2.HalconWindow, 24 * (i + 1), 12);
                    HOperatorSet.WriteString(hWindowControl2.HalconWindow, FuseColors[i] + "数量:" + hv_FuseArea.Length);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("检测过程出错：" + ex, "Halcon 错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                // 统一释放中间图像/区域句柄与结果元组；ho_Image 保留，供下一次检测使用
                FreeObject(ho_ImageR, ho_ImageG, ho_ImageB,
                    ho_Hue, ho_Saturation, ho_Intensity,
                    ho_Saturated, ho_HueSaturated,
                    ho_CurrentFuse, ho_CurrentFuseConn, ho_CurrentFuseFill, ho_CurrentFuseSel);
                FreeTuple(hv_FuseArea, hv_Row1, hv_Column1);
            }
        }
        private void Form1_FormClosed(object sender, FormClosedEventArgs e)
        {
            FreeObject(ho_ImageR, ho_ImageG, ho_ImageB,ho_Hue, ho_Saturation, ho_Intensity,ho_Saturated, 
                ho_HueSaturated,ho_CurrentFuse, ho_CurrentFuseConn, ho_CurrentFuseFill, ho_CurrentFuseSel);
            FreeTuple(hv_FuseArea, hv_Row1, hv_Column1);
        }
        /// <summary>
        /// 释放一组 HObject 句柄（空引用跳过，不重复释放）
        /// </summary>
        private void FreeObject(params HObject[] objs)
        {
            if (objs == null) return;
            foreach (HObject obj in objs)
            {
                if (obj != null)
                {
                    obj.Dispose();
                }
            }
        }

        /// <summary>
        /// 释放一组 HTuple 元组（空引用跳过，不重复释放）
        /// </summary>
        private void FreeTuple(params HTuple[] tuples)
        {
            if (tuples == null) return;
            foreach (HTuple t in tuples)
            {
                if (t != null)
                {
                    t.Dispose();
                }
            }
        }

        //----------------------------------------------------------------------------------
        // 已知问题（按代码现状记录，未修改逻辑）
        //   1. 色调区间在边界上重叠：橙 10~30 与 红 0~10 共用端点 10，H = 10 的像素
        //      会同时进入两类，导致个别保险丝被重复计数。严格写法应把其中一端改为
        //      开区间（例如红取 0~9，橙取 10~30），或在 threshold 之后再做一次差集。
        //   2. 面积区间 6000~20000 是写死的实验值，更换镜头、更换拍摄距离后必须重测，
        //      否则会出现"整类漏检"或"一颗被拆成两颗"。
        //   3. 结果只写在 HALCON 窗口上，没有写入 dataGridView1，也没有滚动日志，
        //      与 WinFrm-Ha-bister 的"窗口 + 日志 + 数据表"三段式输出不一致。
        //   4. 每轮循环用 FreeObject 释放"上一轮"的中间对象，最后一次的结果靠 finally
        //      统一释放，逻辑正确；但若循环中途抛异常，当前轮已生成的对象由 finally 兜底，
        //      这一点依赖 finally 的执行顺序，阅读时不要误认为漏释放。
        //----------------------------------------------------------------------------------
    }
}
