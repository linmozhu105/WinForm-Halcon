//======================================================================================
// 文件：Form1.cs
// 项目：WinFrm-Ha-bisterLX（C# WinForm + HALCON 24.05 Progress）
// 功能：胶囊泡罩检测的"独立实现版"—— 与 WinFrm-Ha-bister 的算法完全等价，
//       区别只在工程写法：本文件不依赖 HalconAPI.cs 的 disp_message，
//       全部中间对象改为方法内局部变量并集中声明、集中释放
//--------------------------------------------------------------------------------------
// 算法总流程（与 button2_Click 内的 3.1~3.6 六个分段一一对应）
//   3.1  求基准位姿：读同目录 blister_reference.png，算出标准图泡罩的中心与朝向
//   3.2  摆正被检图：阈值 → 连通域 → 面积筛选 → 凸包 → 求位姿 → 仿射变换对齐
//   3.3  生成 5 行 × 3 列共 15 个药仓矩形，并 union1 合成一个 ROI
//   3.4  在 ROI 内分割药片：reduce_domain → decompose3 → 蓝通道可变阈值
//        → 闭运算 → 填孔 → 面积筛选 → 开运算分离粘连 → 凸包
//   3.5  逐个药仓与药片求交，按面积与最暗灰度判定误装 / 漏装
//   3.6  统计个数，窗口显示 OK / Not OK，并把中文结论写入 listBox1
//--------------------------------------------------------------------------------------
// 与 WinFrm-Ha-bister 的三点差异（对照阅读时注意）
//   1. 变量作用域：本文件把中间对象写在 button2_Click 内部（局部变量），
//      方法结束即失去引用，finally 里一次释放；bister 则全部提为字段，靠 FreeResultObjects 释放；
//   2. 文字绘制：本文件用 set_tposition + write_string 手工定位写字（英文），
//      bister 用 HDevelop 导出的 disp_message（支持多行、颜色数组、底框）；
//   3. 标准图缺失时的处理：本文件会退化为"拿被检图自己当基准"继续跑，
//      bister 则直接抛 HalconException 报错，两种策略各有取舍，见 GetRefPose 注释。
//--------------------------------------------------------------------------------------
// 运行前提
//   1. 平台目标必须是 x64：HALCON 24.05 只提供 64 位运行库（bin\x64-win64），
//      以 AnyCPU 运行时会在 new HWindowControl() 处报 BadImageFormatException；
//   2. 被检图与标准图 blister_reference.png 建议放在同一目录（缺失时按第 3 条退化处理）；
//   3. PATH 中需包含 %HALCONROOT%\bin\x64-win64。
//--------------------------------------------------------------------------------------
// 坐标系与单位约定
//   Row 行向下为正、Column 列向右为正；角度为弧度制，逆时针为正，rad(180) = π
//--------------------------------------------------------------------------------------
// 窗体控件与事件对应关系
//   button1（打开图片）  -> button1_Click   在原图窗口显示被检图
//   button2（检测图像）  -> button2_Click   执行完整检测流程
//   hWindowControl1 / hWindowControl2      原图窗口（左） / 结果窗口（右）
//   listBox1            操作日志，记录每张图的检测结论
//   dataGridView1       预留：后续可做检测数据表格（本工程未写入）
//======================================================================================

using System;
using System.Drawing;
using System.Windows.Forms;
using HalconDotNet;

namespace WinFrm_Ha_bisterLX
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }

        #region 1. 字段声明
        // 当前打开的原图（彩色，三通道）
        private HObject image;            
        // 原图的完整路径（用它去找同目录的标准图）
        private string strImagePath;      
        // 图像宽、高（窗口自适应用）
        private HTuple width, height;     
        #endregion

        #region 2. 打开图片
        private void button1_Click(object sender, EventArgs e)
        {
            // 创建文件打开对话框
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择胶囊图片";
            ofd.RestoreDirectory = true;
            ofd.Filter = "图像文件|*.png;*.jpg;*.bmp;*.jpeg";
            ofd.Multiselect = false;

            if (ofd.ShowDialog() == DialogResult.OK)
            {
                // 保存图像路径
                strImagePath = ofd.FileName;

                // 连续点"打开图片"时先把上一张释放掉，避免内存越占越多
                if (image != null && image.IsInitialized())
                {
                    image.Dispose();
                }
                // 读取图像文件
                HOperatorSet.ReadImage(out image, strImagePath);

                // 窗口自适应：把窗口的显示区域设成整幅图像
                HOperatorSet.GetImageSize(image, out width, out height);
                HOperatorSet.SetPart(hWindowControl1.HalconWindow, 0, 0, height - 1, width - 1);
                hWindowControl1.HalconWindow.DispObj(image);

                // 在列表框中添加载入日志
                listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  载入图像：" + ofd.SafeFileName);
            }
        }
        #endregion

        #region 3. 检测图像（对应 胶囊检测.hdev）
        private void button2_Click(object sender, EventArgs e)
        {
            // ---------- 3.0 前置检查 ----------
            // 检查是否已载入图像
            if (image == null || !image.IsInitialized())
            {
                MessageBox.Show("请先点击\"打开图片\"载入一张胶囊图像！", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 本次检测用到的临时对象，先集中声明，最后统一释放
            HObject ho_Region = null, ho_ConnectedRegions = null, ho_SelectedRegions = null;
            HObject ho_Blister = null, ho_Image2 = null, ho_Chambers = null, ho_Rectangle = null;
            HObject ho_TmpObj = null, ho_ChambersUnion = null, ho_ImageReduced = null;
            HObject ho_ImageR = null, ho_ImageG = null, ho_ImageB = null;
            HObject ho_RegionTh = null, ho_Conn1 = null, ho_Closed = null, ho_RegionFillUp = null;
            HObject ho_Selected1 = null, ho_RegionOpening = null, ho_Conn2 = null;
            HObject ho_Pills = null, ho_PillsConvex = null;
            HObject ho_WrongPill = null, ho_MissingPill = null;

            try
            {
                // ---------- 3.1 求基准位姿（hdev 前 8 行算出来的 RowRef / ColumnRef / PhiRef） ----------
                // 获取基准位姿参数
                HTuple hv_RowRef, hv_ColumnRef, hv_PhiRef;
                GetRefPose(strImagePath, out hv_RowRef, out hv_ColumnRef, out hv_PhiRef);

                // ---------- 3.2 把待检图像摆正：对齐到基准位姿 ----------
                // 阈值分割：把泡罩（亮区）从背景里分出来
                HOperatorSet.Threshold(image, out ho_Region, 90, 255);
                // 连通域分开，只留面积最大的整块泡罩，去掉背景零散亮点
                HOperatorSet.Connection(ho_Region, out ho_ConnectedRegions);
                HOperatorSet.SelectShape(ho_ConnectedRegions, out ho_SelectedRegions, "area", "and", 5000, 9999999);
                // 转凸包，得到规整的泡罩外轮廓
                HOperatorSet.ShapeTrans(ho_SelectedRegions, out ho_Blister, "convex");

                HTuple hv_Phi, hv_Area1, hv_Row, hv_Column, hv_HomMat2D;
                HOperatorSet.OrientationRegion(ho_Blister, out hv_Phi);
                HOperatorSet.AreaCenter(ho_Blister, out hv_Area1, out hv_Row, out hv_Column);
                // 刚体变换：把"当前位姿"搬到"基准位姿"，得到一个 2D 仿射矩阵
                HOperatorSet.VectorAngleToRigid(hv_Row, hv_Column, hv_Phi,
                    hv_RowRef, hv_ColumnRef, hv_PhiRef, out hv_HomMat2D);
                // 注意：这里必须传三通道原图 image，后面 decompose3 要用 3 个通道
                HOperatorSet.AffineTransImage(image, out ho_Image2, hv_HomMat2D, "constant", "false");

                // ---------- 3.3 生成 5 行 × 3 列的药仓模板 ----------
                HOperatorSet.GenEmptyObj(out ho_Chambers);
                for (int i = 0; i <= 4; i++)                 // 5 行
                {
                    HTuple hv_RowGrid = 88 + i * 70;         // 行间距 70
                    for (int j = 0; j <= 2; j++)             // 3 列
                    {
                        HTuple hv_ColumnGrid = 163 + j * 150;  // 列间距 150
                        // 释放上一轮的矩形，防止内存泄漏
                        FreeHObject(ho_Rectangle);
                        // gen_rectangle2：中心行、中心列、角度、半长、半宽
                        HOperatorSet.GenRectangle2(out ho_Rectangle, hv_RowGrid, hv_ColumnGrid, 0, 64, 30);
                        HOperatorSet.ConcatObj(ho_Chambers, ho_Rectangle, out ho_TmpObj);
                        // 先释放旧的合集再换新，否则旧句柄泄漏
                        ho_Chambers.Dispose();
                        ho_Chambers = ho_TmpObj;
                    }
                }
                // 15 个药仓合成一个 ROI 区域，供 reduce_domain 使用
                HOperatorSet.Union1(ho_Chambers, out ho_ChambersUnion);

                // ---------- 3.4 在 ROI 内分割药片 ----------
                HOperatorSet.ReduceDomain(ho_Image2, ho_ChambersUnion, out ho_ImageReduced);
                HOperatorSet.Decompose3(ho_ImageReduced, out ho_ImageR, out ho_ImageG, out ho_ImageB);
                // 可变阈值：mask 7×7，标准差系数 0.2，绝对阈值 2，取暗区（药片比药仓暗）
                HOperatorSet.VarThreshold(ho_ImageB, out ho_RegionTh, 7, 7, 0.2, 2, "dark");
                HOperatorSet.Connection(ho_RegionTh, out ho_Conn1);
                // 3×3 矩形闭运算：把药片上被反光切断的缝隙连起来
                HOperatorSet.ClosingRectangle1(ho_Conn1, out ho_Closed, 3, 3);
                HOperatorSet.FillUp(ho_Closed, out ho_RegionFillUp);
                // 面积筛选：去掉细碎噪点
                HOperatorSet.SelectShape(ho_RegionFillUp, out ho_Selected1, "area", "and", 1000, 99999);
                // 圆形开运算：把粘连的两个药片分开
                HOperatorSet.OpeningCircle(ho_Selected1, out ho_RegionOpening, 4.5);
                HOperatorSet.Connection(ho_RegionOpening, out ho_Conn2);
                HOperatorSet.SelectShape(ho_Conn2, out ho_Pills, "area", "and", 1000, 99999);
                // 转凸包，得到规整的药片轮廓
                HOperatorSet.ShapeTrans(ho_Pills, out ho_PillsConvex, "convex");

                // ---------- 3.5 逐个药仓判定：误装 / 漏装 ----------
                HTuple hv_Number;
                HOperatorSet.CountObj(ho_Chambers, out hv_Number);   // 药仓个数 15
                HOperatorSet.GenEmptyObj(out ho_WrongPill);          // 误装集合
                HOperatorSet.GenEmptyObj(out ho_MissingPill);        // 漏装集合

                for (int k = 1; k <= hv_Number.I; k++)
                {
                    HObject ho_Chamber = null, ho_Pill = null, ho_Tmp = null;
                    HTuple hv_Area, hv_Row1, hv_Column1;

                    HOperatorSet.SelectObj(ho_Chambers, out ho_Chamber, k);          // 取第 k 个药仓
                    HOperatorSet.Intersection(ho_Chamber, ho_PillsConvex, out ho_Pill); // 与药片求交
                    HOperatorSet.AreaCenter(ho_Pill, out hv_Area, out hv_Row1, out hv_Column1);

                    if (hv_Area.D > 0)          // 药仓里有东西
                    {
                        HTuple hv_Min, hv_Max, hv_Range;
                        // 求交集区域的最暗灰度，用来判断是不是装错的空壳
                        HOperatorSet.MinMaxGray(ho_Pill, ho_ImageB, 0, out hv_Min, out hv_Max, out hv_Range);
                        // 面积不足 3800 或最暗处比 60 还亮 → 判为误装
                        if (hv_Area.D < 3800 || hv_Min.D < 60)
                        {
                            HOperatorSet.ConcatObj(ho_WrongPill, ho_Pill, out ho_Tmp);
                            ho_WrongPill.Dispose();
                            ho_WrongPill = ho_Tmp;
                        }
                    }
                    else                        // 药仓里什么都没有 → 漏装
                    {
                        HOperatorSet.ConcatObj(ho_MissingPill, ho_Chamber, out ho_Tmp);
                        ho_MissingPill.Dispose();
                        ho_MissingPill = ho_Tmp;
                    }

                    FreeHObject(ho_Chamber, ho_Pill);
                }

                // ---------- 3.6 统计与显示 ----------
                HTuple hv_NumberP, hv_NumberWP, hv_NumberMP;
                HOperatorSet.CountObj(ho_PillsConvex, out hv_NumberP);
                HOperatorSet.CountObj(ho_WrongPill, out hv_NumberWP);
                HOperatorSet.CountObj(ho_MissingPill, out hv_NumberMP);

                int nP = hv_NumberP.I;          // 检出的药片数
                int nWP = hv_NumberWP.I;        // 误装数
                int nMP = hv_NumberMP.I;        // 漏装数
                int nOK = nP - nWP;             // 合格数

                // 显示窗口自适应
                HOperatorSet.GetImageSize(ho_Image2, out width, out height);
                HTuple hv_Window = hWindowControl2.HalconWindow;
                HOperatorSet.ClearWindow(hv_Window);
                HOperatorSet.SetPart(hv_Window, 0, 0, height - 1, width - 1);
                HOperatorSet.SetDraw(hv_Window, "margin");
                HOperatorSet.SetLineWidth(hv_Window, 3);

                // 底图 + 合格药片（森林绿）
                HOperatorSet.SetColor(hv_Window, "forest green");
                HOperatorSet.DispObj(ho_Image2, hv_Window);
                HOperatorSet.DispObj(ho_PillsConvex, hv_Window);

                // 误装、漏装（红色）
                HOperatorSet.SetColor(hv_Window, "red");
                HOperatorSet.DispObj(ho_WrongPill, hv_Window);
                HOperatorSet.DispObj(ho_MissingPill, hv_Window);

                // 右上角结论：只写英文，避免 Halcon 窗口字体不支持中文
                HOperatorSet.SetTposition(hv_Window, 12, 612);
                if (nWP > 0 || nMP > 0)
                {
                    HOperatorSet.SetColor(hv_Window, "red");
                    HOperatorSet.WriteString(hv_Window, "Not OK");
                }
                else
                {
                    HOperatorSet.SetColor(hv_Window, "forest green");
                    HOperatorSet.WriteString(hv_Window, "OK");
                }

                // 日志区输出中文统计
                string strResult;
                if (nWP > 0 || nMP > 0)
                {
                    strResult = "Not OK";
                }
                else
                {
                    strResult = "OK";
                }
                listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  合格 " + nOK + " 个，误装 "
                    + nWP + " 个，漏装 " + nMP + " 个 → " + strResult);
                if (listBox1.Items.Count > 200)     // 日志太多会拖慢界面
                {
                    listBox1.Items.Clear();
                }
                listBox1.TopIndex = listBox1.Items.Count - 1;
            }
            catch (HalconException hex)
            {
                MessageBox.Show("检测过程出错：" + hex.GetErrorMessage(), "Halcon 错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                // 统一释放本次检测产生的对象（image 要留着下次用，不释放）
                FreeHObject(ho_Region, ho_ConnectedRegions, ho_SelectedRegions, ho_Blister,
                    ho_Image2, ho_Chambers, ho_Rectangle, ho_ChambersUnion, ho_ImageReduced,
                    ho_ImageR, ho_ImageG, ho_ImageB, ho_RegionTh, ho_Conn1, ho_Closed,
                    ho_RegionFillUp, ho_Selected1, ho_RegionOpening, ho_Conn2, ho_Pills,
                    ho_PillsConvex, ho_WrongPill, ho_MissingPill);
            }
        }
        #endregion

        #region 4. 工具方法
        /// <summary>
        /// 求基准位姿：优先用图片同目录下的 blister_reference.png 当标准图；
        /// 找不到标准图时，就拿传入的这张图自己当基准（单独调试也能跑）。
        /// </summary>
        private void GetRefPose(string strPath, out HTuple hv_RowRef, out HTuple hv_ColumnRef, out HTuple hv_PhiRef)
        {
            hv_RowRef = 0;
            hv_ColumnRef = 0;
            hv_PhiRef = 0;

            string strFolder = System.IO.Path.GetDirectoryName(strPath);
            string strRefPath = strFolder + "\\blister_reference.png";
            if (!System.IO.File.Exists(strRefPath))
            {
                strRefPath = strPath;
            }

            HObject ho_RefImage = null, ho_RefChannel = null, ho_RefRegion = null;
            HObject ho_RefBlister = null, ho_RefBlisterRot = null;
            try
            {
                // 读取参考图像
                HOperatorSet.ReadImage(out ho_RefImage, strRefPath);
                // 提取红色通道
                HOperatorSet.AccessChannel(ho_RefImage, out ho_RefChannel, 1);   // 红色通道
                // 阈值分割
                HOperatorSet.Threshold(ho_RefChannel, out ho_RefRegion, 90, 255);
                // 转凸包
                HOperatorSet.ShapeTrans(ho_RefRegion, out ho_RefBlister, "convex");

                HTuple hv_Phi0, hv_Area0, hv_Row0, hv_Column0, hv_HomMatRef;
                // 获取参考图像的朝向
                HOperatorSet.OrientationRegion(ho_RefBlister, out hv_Phi0);
                // 获取参考图像的面积和中心点
                HOperatorSet.AreaCenter(ho_RefBlister, out hv_Area0, out hv_Row0, out hv_Column0);

                // 先把标准图自己摆正：位姿 (Row0, Column0, Phi0) → (Row0, Column0, 0)
                HOperatorSet.VectorAngleToRigid(hv_Row0, hv_Column0, hv_Phi0,
                    hv_Row0, hv_Column0, 0, out hv_HomMatRef);
                HOperatorSet.AffineTransRegion(ho_RefBlister, out ho_RefBlisterRot,
                    hv_HomMatRef, "nearest_neighbor");

                // 摆正后的位姿再整体加 180°（hdev 原程序就这么写，保证 5×3 网格方向和图像一致）
                HOperatorSet.OrientationRegion(ho_RefBlisterRot, out hv_PhiRef);
                hv_PhiRef = (new HTuple(180)).TupleRad() + hv_PhiRef;
                HOperatorSet.AreaCenter(ho_RefBlisterRot, out hv_Area0, out hv_RowRef, out hv_ColumnRef);
            }
            finally
            {
                // 释放参考图像相关的对象
                FreeHObject(ho_RefImage, ho_RefChannel, ho_RefRegion, ho_RefBlister, ho_RefBlisterRot);
            }
        }

        /// <summary>
        /// 批量释放 Halcon 对象：空引用、已释放的会自动跳过
        /// </summary>
        private void FreeHObject(params HObject[] hObjects)
        {
            for (int i = 0; i < hObjects.Length; i++)
            {
                if (hObjects[i] != null && hObjects[i].IsInitialized())
                {
                    hObjects[i].Dispose();
                }
            }
        }

        private void Form1_FormClosed(object sender, FormClosedEventArgs e)
        {
            // 窗口关闭时释放图像对象
            FreeHObject(image);
        }
        #endregion
    }
}
