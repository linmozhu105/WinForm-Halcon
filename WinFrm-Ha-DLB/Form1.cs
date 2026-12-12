//======================================================================================
// 文件：Form1.cs
// 项目：WinFrm-Ha-DLB（C# WinForm + HALCON 24.05 Progress）
// 功能：灰度形态学 + 动态阈值检测 —— 四个工程中算法链最短的一个，用于验证局部阈值
//       先用灰度开运算抹掉小亮斑、用灰度闭运算抹掉小暗斑，再把两幅图逐像素相减，
//       差值超过 75 灰度级的像素就是与背景不一致的局部异常（亮斑 / 暗斑）
//--------------------------------------------------------------------------------------
// 算子链（与 button2_Click 内的四行算子一一对应）
//   gray_opening_shape  → 灰度开运算，7×7 八边形结构元，抹掉小于结构元的亮斑
//   gray_closing_shape  → 灰度闭运算，7×7 八边形结构元，抹掉小于结构元的暗斑
//   dyn_threshold       → 动态阈值，比较两幅图，|差值| > 75 的像素被取出
//   disp_obj            → 用红色把异常区域画在右侧结果窗口上
//--------------------------------------------------------------------------------------
// 与另外三个工程的区别（本工程刻意保持最简）
//   1. 不涉及位姿求解、不做仿射变换、不生成药仓模板，属于"单幅图局部阈值"这一类，
//      是动态阈值算子的最小可运行验证程序；
//   2. 中间对象全部用字段保存，未做 Dispose（见文末"已知问题"），
//      连续点检时句柄会持续增长，作为练习工程可以接受，正式项目必须补上释放；
//   3. 有前置判空与 try/catch，但没有 finally 释放，异常路径下中间对象同样残留。
//--------------------------------------------------------------------------------------
// 运行前提
//   1. 平台目标必须是 x64：HALCON 24.05 只提供 64 位运行库（bin\x64-win64），
//      以 AnyCPU（默认首选 32 位）运行时会在 new HWindowControl() 处报
//      BadImageFormatException；
//   2. PATH 中需包含 %HALCONROOT%\bin\x64-win64，否则加载不到 halcon.dll。
//--------------------------------------------------------------------------------------
// 坐标系与单位约定（HALCON 与 WinForm 不同，务必分清）
//   Row    ：行坐标，图像纵向，向下为正
//   Column ：列坐标，图像横向，向右为正
//   set_part 的四个参数顺序是（起始行, 起始列, 结束行, 结束列），不是常见的 x / y / 宽 / 高
//--------------------------------------------------------------------------------------
// 窗体控件与事件对应关系
//   button1（打开图片）  -> button1_Click   选择图像并显示到左侧原图窗口
//   button2（检测图像）  -> button2_Click   执行灰度形态学 + 动态阈值，结果显示到右窗口
//   hWindowControl1     原图显示窗口（左侧）
//   hWindowControl2     检测结果显示窗口（右侧）
//   listBox1            操作日志（本工程只记录"载入图像"，未记录检测结论）
//   dataGridView1       预留的数据表格，本工程未使用
//======================================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using HalconDotNet;

namespace WinFrm_Ha_DLB
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }

        #region 1. 字段声明
        // 说明：HALCON 的数据分两类，声明时不要把两者混在一起
        //   HObject —— 图标变量（图像、区域、轮廓），占的是图像数据，必须手动 Dispose
        //   HTuple  —— 控制变量（数字、字符串、数组），占的是参数值

        // 输入：被检原图。读入后一直保留，供按钮 1 显示、按钮 2 反复运算
        HObject ho_Image;
        // 中间结果：灰度开运算输出（亮斑已被抹平）、灰度闭运算输出（暗斑已被抹平）
        HObject ho_ImageOpening, ho_ImageClosing;
        // 最终结果：动态阈值切出的异常区域（亮斑 + 暗斑），直接用于显示
        HObject ho_RegionDynThresh;

        // 被检图的完整路径（HTuple 也能直接存字符串，取字符串时用 .S）
        HTuple path;
        // 图像宽（列数）、高（行数），用于窗口自适应 SetPart
        HTuple width, height;
        #endregion

        #region 2. 打开图片（对应 HDevelop：read_image + dev_open_window_fit_image）
        private void button1_Click(object sender, EventArgs e)
        {
            // OpenFileDialog：选择本地图像文件
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择胶囊图片";                                   // 对话框标题
            ofd.RestoreDirectory = true;                                  // 每次打开回到上次的目录
            ofd.Filter = "图像文件|*.png;*.jpg;*.bmp;*.jpeg";              // 过滤常见图像格式
            ofd.Multiselect = false;                                      // 只允许选一张

            if (ofd.ShowDialog() != DialogResult.OK) { return; }      // 用户点了取消，直接结束
            path = ofd.FileName;                                          // 记下完整路径，供后续读取与显示

            // 重复打开图片时，先把上一张图释放掉，否则每打开一次就泄漏一张图像的内存
            if (ho_Image != null && ho_Image.IsInitialized())
            {
                ho_Image.Dispose();
            }

            // read_image：从硬盘读取图像。第二个参数可直接给路径字符串
            HOperatorSet.ReadImage(out ho_Image, path);

            // get_image_size：取图像尺寸。HALCON 输出顺序是（宽, 高），
            // 对应列数、行数，别和 Row/Column 的用法搞混
            HOperatorSet.GetImageSize(ho_Image, out width, out height);

            // set_part：设定窗口能显示图像的多大范围。四个参数依次是
            // 起始行、起始列、结束行、结束列；这里取 (0, 0, 高-1, 宽-1) 就是整幅图像，
            // 也就是课件里说的“窗口自适应”
            HOperatorSet.SetPart(hWindowControl1.HalconWindow, 0, 0, height - 1, width - 1);

            // disp_obj：把图像画到窗口上。HalconWindow 是 HWindowControl 里真正的绘图窗口句柄
            hWindowControl1.HalconWindow.DispObj(ho_Image);

            // 操作日志：SafeFileName 只取文件名，不带路径，显示更清爽
            listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  载入图像：" + ofd.SafeFileName);
        }
        #endregion

        #region 3. 检测图像（灰度形态学 + 动态阈值）
        private void button2_Click(object sender, EventArgs e)
        {
            // 前置检查：未打开图像时提示并直接返回。
            // 不加这一步，下面的 SetPart 会拿空的 height / width 去运算，
            // 抛出 #1401（控制参数个数不对）这类难以理解的异常
            if (ho_Image == null || !ho_Image.IsInitialized())
            {
                MessageBox.Show("请先选择一张图像！", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                //========== 3.1 右侧结果窗口先铺底图 ==========
                // set_part 仍按原图尺寸做自适应，否则右窗口只显示左上角一块
                HOperatorSet.SetPart(hWindowControl2.HalconWindow, 0, 0, height - 1, width - 1);
                // disp_obj：把图像画到窗口上。HalconWindow 是 HWindowControl 里真正的绘图窗口句柄
                // 顺序很重要：先画图像打底，后面再画红色区域，区域才不会被图像盖住
                hWindowControl2.HalconWindow.DispObj(ho_Image);

                //========== 3.2 gray_opening_shape：灰度开运算（先取局部最小值，再取局部最大值） ==========
                // 参数依次是：输入图、输出图、结构元宽 7、结构元高 7、结构元形状 "octagon"（八边形）
                // 作用：凡是"尺寸小于 7×7 结构元"的亮斑都会被抹掉，只保留大面积的背景亮度分布。
                // 注意这是"灰度"开运算，不是区域的 opening_circle：
                //   前者处理像素灰度（输出仍是一幅图像），后者处理区域（输出是一个区域）
                HOperatorSet.GrayOpeningShape(ho_Image, out ho_ImageOpening, 7, 7, "octagon");

                //========== 3.3 gray_closing_shape：灰度闭运算（先取局部最大值，再取局部最小值） ==========
                // 参数含义与开运算完全相同；作用相反：抹掉"尺寸小于结构元"的暗斑，
                // 把背景的暗部（划痕、暗点）填平，得到一幅"不含暗斑"的背景估计
                HOperatorSet.GrayClosingShape(ho_Image, out ho_ImageClosing, 7, 7, "octagon");

                //========== 3.4 dyn_threshold：动态阈值（局部自适应阈值） ==========
                // 参数依次是：输入图（开运算结果）、比较图（闭运算结果）、输出区域、
                //             灰度偏移量 75、选取方式 "not_equal"
                // 判定规则：|输入图灰度 − 比较图灰度| > 75 的像素被选中。
                // 两幅图分别抹掉了亮斑与暗斑，凡差异巨大的位置，就是既不属于背景亮区、
                // 也不属于背景暗区的局部异常（本工程用于找亮斑 / 暗斑缺陷）。
                // 与全局 threshold 的区别：阈值随位置变化，能适应光照不均；
                // 偏移量 75 是实验值：改小会引入噪声，改大会漏掉对比度低的缺陷
                HOperatorSet.DynThreshold(ho_ImageOpening, ho_ImageClosing, out ho_RegionDynThresh, 75, "not_equal");

                //========== 3.5 显示结果 ==========
                // set_color：设定后续绘制使用的颜色，这里用红色标出异常区域
                HOperatorSet.SetColor(hWindowControl2.HalconWindow, "red");
                // disp_obj：把区域画到窗口上。此处保持默认填充方式，区域会被红色实心填充
                hWindowControl2.HalconWindow.DispObj(ho_RegionDynThresh);
            }
            catch (Exception ex)
            {
                // 捕获 HALCON 算子抛出的异常，把原始信息一并显示，便于定位是哪一步出错
                MessageBox.Show("检测过程出错：" + ex, "Halcon 错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                // 本工程把中间对象都存成了字段，没有在这里释放，
                // 因此每点一次检测，旧的开 / 闭运算图像与区域句柄就被新对象覆盖一次，
                // 造成内存与句柄缓慢增长。正式项目应在此处调用 FreeHObject 批量释放，
                // 写法可参考 WinFrm-Ha-bister/Form1.cs 中的 FreeResultObjects / FreeHObject
            }

        }
        #endregion

        //----------------------------------------------------------------------------------
        // 已知问题（作为练习工程保留原样，正式项目必须处理）
        //   1. ho_ImageOpening、ho_ImageClosing、ho_RegionDynThresh 每点一次检测就被新对象
        //      覆盖一次，旧句柄没有 Dispose，连续点击会造成内存与句柄持续增长；
        //   2. finally 为空，异常路径下本次已生成的中间对象不会被释放；
        //   3. 结果只画在窗口上，没有写入 listBox1 或 dataGridView1，
        //      与 WinFrm-Ha-bister 的"窗口 + 日志 + 数据表"三段式输出不一致。
        //----------------------------------------------------------------------------------
    }
}
