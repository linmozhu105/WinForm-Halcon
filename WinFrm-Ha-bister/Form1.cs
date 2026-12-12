//======================================================================================
// 文件：Form1.cs
// 项目：WinFrm-Ha-bister（C# WinForm + HALCON 24.05 Progress）
// 功能：胶囊泡罩检测 —— 对应 HDevelop 例程《胶囊检测.hdev》
//       对被检图像中的泡罩板逐个药仓判断：药片是否装错（误装）、是否没装（漏装）
//--------------------------------------------------------------------------------------
// 算法总流程（与方法里的 6 个分段一一对应）
//   步骤 1  用标准图 blister_reference.png 求基准位姿 (RowRef, ColumnRef, PhiRef)
//   步骤 2  按基准位姿生成 5 行 × 3 列共 15 个药仓矩形，并合成 ROI
//   步骤 3  把被检图像中的泡罩摆正，对齐到基准位姿
//   步骤 4  在药仓 ROI 内用可变阈值分割药片（蓝通道最暗）
//   步骤 5  逐个药仓与药片求交集，按面积和灰度判定误装 / 漏装
//   步骤 6  统计个数并在窗口和日志区输出结果
//--------------------------------------------------------------------------------------
// 运行前提
//   1. 平台目标必须是 x64：HALCON 24.05 只提供 64 位运行库（bin\x64-win64），
//      用 AnyCPU（默认首选 32 位）会在 new HWindowControl() 处报 BadImageFormatException。
//   2. 被检图片与标准图 blister_reference.png 必须位于同一目录，
//      程序靠被检图路径去反推标准图路径。
//   3. PATH 中需要包含 %HALCONROOT%\bin\x64-win64，否则加载不到 halcon.dll。
//--------------------------------------------------------------------------------------
// 坐标系与单位约定（HALCON 与 WinForm 不同，务必分清）
//   Row    ：行坐标，图像纵向，向下为正
//   Column ：列坐标，图像横向，向右为正
//   角度   ：弧度制，逆时针为正；180° = π ≈ 3.14159，所以代码里用 rad(180) 转换
//   图像尺寸：本案例图像为 700 × 480（宽 × 高）
//--------------------------------------------------------------------------------------
// 窗体控件与事件对应关系
//   button1（打开图片）       -> btnOpen_Click      在原图窗口显示被检图
//   button2（检测图像）       -> button2_Click      执行完整检测流程
//   hWindowControl1          原图显示窗口（左侧）
//   hWindowControl2          检测结果显示窗口（右侧）
//   listBox1（操作日志）      记录每张图的检测结论
//   dataGridView1            预留：后续可做检测数据表格（保存数据）
//======================================================================================

using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using HalconDotNet;

namespace WinFrm_Ha_bister
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }

        #region 1. 字段声明（按处理阶段分组）

        // 说明：HALCON 的数据分两类，声明时不要把两者混在一起
        //   HObject —— 图标变量（图像、区域、轮廓），占的是图像数据，必须手动 Dispose
        //   HTuple  —— 控制变量（数字、字符串、数组），占的是参数值

        // ---------- 输入：图像与路径 ----------
        private HObject ho_Image;              // 当前被检原图，三通道彩色图（后续靠它做 decompose3）

        private HTuple path;                   // 被检原图的完整路径，用来反推标准图所在目录
        private HTuple width, height;          // 图像宽（列数）、高（行数），用于窗口自适应 SetPart

        // ---------- 阶段一：定位与药仓模板 ----------
        private HObject ho_RegionBright;       // 阈值分割得到的亮区：泡罩板是浅色，背景偏暗

        private HObject ho_ConnectedBright;    // 亮区做连通域后的结果（可能含背景零散亮点）
        private HObject ho_SelectedBright;     // 面积筛选后只剩整块泡罩板
        private HObject ho_Blister;            // 泡罩板的凸包轮廓，用它求位姿最稳定
        private HObject ho_Rectangle;          // 单个药仓矩形（循环中反复复用）
        private HObject ho_Chambers;           // 15 个药仓矩形组成的对象数组
        private HObject ho_ChambersUnion;      // 15 个药仓合并成一个区域，作为后续 ROI

        // ---------- 阶段二：图像对齐与药片分割 ----------
        private HObject ho_ImageAffineTrans;   // 摆正（对齐到基准位姿）后的被检图

        private HObject ho_ImageReduced;       // 只保留药仓区域内的像素，裁掉其余部分
        private HObject ho_ImageRed;           // 红通道
        private HObject ho_ImageGreen;         // 绿通道
        private HObject ho_ImageBlue;          // 蓝通道：药片在蓝通道上与药仓反差最大，用它做阈值
        private HObject ho_RegionDark;         // 可变阈值切出的暗区，即药片候选
        private HObject ho_ConnectedDark;      // 暗区的连通域
        private HObject ho_RegionClosed;       // 闭运算后：把被反光切断的药片连成整体
        private HObject ho_RegionFillUp;       // 填孔后：药片内部的亮斑（反光）被填满
        private HObject ho_SelectedPills;      // 面积筛选后的药片（去掉细碎噪点）
        private HObject ho_RegionOpening;      // 开运算后：把粘连在一起的两颗药片分开
        private HObject ho_ConnectedPills;     // 开运算后的连通域
        private HObject ho_PillsRaw;           // 再次面积筛选后的药片
        private HObject ho_Pills;              // 药片凸包，最终用于判定的药片区域

        // ---------- 阶段三：判定结果 ----------
        private HObject ho_Chamber;            // 循环中当前正在判定的那一个药仓

        private HObject ho_Pill;               // 当前药仓与药片集合的交集（即这个药仓里的药）
        private HObject ho_WrongPill;          // 误装集合：面积偏小或灰度偏亮的药片
        private HObject ho_MissingPill;        // 漏装集合：与任何药片都没有交集的药仓

        // ---------- 控制变量（HTuple） ----------
        private HTuple hv_Phi;                 // 区域朝向角（弧度），由 orientation_region 求得

        private HTuple hv_Row, hv_Column;      // 区域中心的行、列坐标
        private HTuple hv_HomMat2D;            // 2D 仿射变换矩阵（平移 + 旋转 + 缩放，本程序只用前两者）
        private HTuple hv_Area1, hv_Area2, hv_Area3, hv_Area;   // 各阶段区域的面积（像素数）
        private HTuple hv_RowRef, hv_ColumnRef, hv_PhiRef;      // 基准位姿：标准图泡罩的中心行、列、朝向
        private HTuple hv_Number, hv_NumberP, hv_NumberWP, hv_NumberMP;  // 药仓数、药片数、误装数、漏装数
        private HTuple hv_Row1, hv_Column1;    // 交集区域中心（本程序只做占位输出，未参与判定）
        private HTuple hv_Min, hv_Max, hv_Rang; // min_max_gray 输出的最小、最大灰度与差值

        #endregion 1. 字段声明（按处理阶段分组）

        #region 2. 打开图片（对应 HDevelop：read_image + dev_open_window_fit_image）

        private void btnOpen_Click(object sender, EventArgs e)
        {
            // OpenFileDialog：选择本地图像文件
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择胶囊图片";                                   // 对话框标题
            ofd.RestoreDirectory = true;                                  // 每次打开回到上次的目录
            ofd.Filter = "图像文件|*.png;*.jpg;*.bmp;*.jpeg";              // 过滤常见图像格式
            ofd.Multiselect = false;                                      // 只允许选一张

            if (ofd.ShowDialog() != DialogResult.OK)
            {
                return;                                                   // 用户点了取消，直接结束
            }

            path = ofd.FileName;                                          // 记下完整路径，检测时用来找标准图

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

        #endregion 2. 打开图片（对应 HDevelop：read_image + dev_open_window_fit_image）

        #region 3. 检测图像（对应 HDevelop 主程序 main，胶囊泡罩检测）

        private void button2_Click(object sender, EventArgs e)
        {
            //========== 0. 前置检查：没载入图像就直接返回 ==========
            // 不加这一步，下面的 threshold 会拿着空对象去运算，抛出难以理解的 Halcon 异常
            if (ho_Image == null || !ho_Image.IsInitialized())
            {
                MessageBox.Show("请先点击“打开图片”载入一张泡罩图像！", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                //========== 1. 求基准位姿（由标准图 blister_reference.png 决定） ==========
                // 为什么要基准图：药仓模板的坐标（88/163 这一套）是相对“标准图”写死的，
                // 每张被检图都必须先摆成标准图的姿态，模板框才能套准。
                // 若直接用被检图自己的中心当基准，泡罩稍有平移就会整体偏移，
                // 药仓框套到药仓边缘上，后面的分割会把药片切碎甚至全部丢失。
                GetRefPose(out hv_RowRef, out hv_ColumnRef, out hv_PhiRef);

                //========== 2. 生成 5 行 × 3 列的药仓模板 ==========
                // 泡罩板的药仓布局固定为：5 行、每行 3 个，行间距 70 像素、列间距 150 像素
                // gen_empty_obj：先建一个空的对象数组，后面用 concat_obj 往里塞矩形
                HOperatorSet.GenEmptyObj(out ho_Chambers);
                for (int i = 0; i <= 4; i++)                  // 行循环：i = 0~4，共 5 行
                {
                    int rowGrid = 88 + i * 70;                // 第 i 行药仓的中心行坐标
                    for (int j = 0; j <= 2; j++)              // 列循环：j = 0~2，共 3 列
                    {
                        int colGrid = 163 + j * 150;          // 第 j 列药仓的中心列坐标

                        // gen_rectangle2：生成带角度的矩形（有方向的矩形），参数依次是
                        //   输出矩形、中心行、中心列、角度（弧度）、半长（沿长边的一半）、半宽
                        // 这里角度 0 表示矩形是水平的；64 是半长、30 是半宽，
                        // 即一个药仓实际大小 128 × 60 像素
                        // 注意：不能用 gen_rectangle1，那是按“左上角 + 右下角”两个对角点生成，
                        //       参数含义完全不同，写错会生成倒置的空区域
                        HOperatorSet.GenRectangle2(out ho_Rectangle, rowGrid, colGrid, 0, 64, 30);
                            
                        // concat_obj：把两个图标对象首尾拼成一个对象数组
                        // 必须用临时变量接结果再赋值回去：如果把 ho_Chambers 同时当输入和输出，
                        // C# 里旧句柄会被直接覆盖丢掉，循环 15 次就泄漏 14 个对象
                        HObject ho_TmpChambers;
                        HOperatorSet.ConcatObj(ho_Chambers, ho_Rectangle, out ho_TmpChambers);
                        ho_Chambers.Dispose();                // 先释放旧合集，再指向新合集
                        ho_Chambers = ho_TmpChambers;
                    }
                }

                // union1：把对象数组里所有区域合并成一个区域
                // 目的：reduce_domain 只接受“一个区域”作 ROI，不能直接给 15 个矩形
                HOperatorSet.Union1(ho_Chambers, out ho_ChambersUnion);

                //========== 3. 把被检图像对齐到基准位姿 ==========
                // 3.1 threshold：全局阈值分割，把灰度在 [90, 255] 之间的像素取出来
                //     泡罩是浅色（高灰度），背景是深色，90 是实验出来的分界值
                //     注意：这里直接对三通道彩色图做阈值，HALCON 会对三个通道分别判断再取交集
                HOperatorSet.Threshold(ho_Image, out ho_RegionBright, 90, 255);

                // 3.2 connection：把区域按连通性拆成多个独立区域（8 邻域连通）
                HOperatorSet.Connection(ho_RegionBright, out ho_ConnectedBright);

                //     select_shape：按形状特征筛选区域。参数依次是
                //       输入区域、输出区域、特征名 "area"（面积）、逻辑 "and"、下限、上限
                //     整块泡罩约 19 万像素，所以下限取 5000 去掉零散亮点，
                //     上限取 999999 要足够大，否则整块泡罩会被当成“太大”筛掉（常见坑）
                HOperatorSet.SelectShape(ho_ConnectedBright, out ho_SelectedBright, "area", "and", 5000, 999999);

                // 3.3 shape_trans：形状变换。参数 'convex' 表示求凸包，
                //     把泡罩轮廓的凹陷填平，得到一个规整、稳定的外轮廓，
                //     这样求出来的朝向角不会因为内部药仓的缺口而抖动
                HOperatorSet.ShapeTrans(ho_SelectedBright, out ho_Blister, "convex");

                // 3.4 orientation_region：求区域的主方向角，单位弧度，范围 (-π, π]
                HOperatorSet.OrientationRegion(ho_Blister, out hv_Phi);

                //     area_center：同时输出区域面积、中心行坐标、中心列坐标
                HOperatorSet.AreaCenter(ho_Blister, out hv_Area3, out hv_Row, out hv_Column);

                // 3.5 vector_angle_to_rigid：由“一个位姿到另一个位姿”生成 2D 刚体变换矩阵
                //     六个输入参数：起点行、起点列、起点角度、终点行、终点列、终点角度
                //     本程序是：当前图的位姿 → 标准图的基准位姿 (RowRef, ColumnRef, PhiRef)，
                //     矩阵里只含旋转和平移，不会改变图像比例
                HOperatorSet.VectorAngleToRigid(hv_Row, hv_Column, hv_Phi,hv_RowRef, hv_ColumnRef, hv_PhiRef, out hv_HomMat2D);

                // 3.6 affine_trans_image：按矩阵做仿射变换（把图摆正）
                //     参数：输入图、输出图、变换矩阵、插值方式、是否自适应图像尺寸
                //     'constant'：区域外按常数（黑）填充；'false'：输出图尺寸与原图一致
                //     这里必须传三通道原图 ho_Image，不能用单通道图，因为第 4 步要 decompose3
                HOperatorSet.AffineTransImage(ho_Image, out ho_ImageAffineTrans, hv_HomMat2D, "constant", "false");

                //========== 4. 在药仓 ROI 内分割药片 ==========
                // 4.1 reduce_domain：把图像的定义域限制到 ROI 内
                //     效果相当于“只保留 15 个药仓里的像素”，药仓之间的泡罩塑料、边框全部被屏蔽，
                //     后续阈值就不会把边框误当成药片
                HOperatorSet.ReduceDomain(ho_ImageAffineTrans, ho_ChambersUnion, out ho_ImageReduced);

                // 4.2 decompose3：把三通道彩色图拆成红、绿、蓝三个单通道图
                //     药片（深色）与药仓（浅色）在蓝通道上反差最大，所以后面只用蓝通道
                HOperatorSet.Decompose3(ho_ImageReduced, out ho_ImageRed, out ho_ImageGreen, out ho_ImageBlue);

                // 4.3 var_threshold：可变阈值分割（局部自适应阈值），参数依次是
                //       输入图、输出区域、掩膜宽 7、掩膜高 7、标准差系数 0.2、绝对阈值 2、'dark'
                //     含义：在每个 7×7 邻域内算均值与标准差，形成随位置变化的阈值，
                //           比全局 threshold 更适应光照不均；
                //           'dark' 表示取“比局部背景更暗”的像素，正是药片
                HOperatorSet.VarThreshold(ho_ImageBlue, out ho_RegionDark, 7, 7, 0.2, 2, "dark");

                //     connection：把阈值结果拆成一颗颗独立的药片候选
                HOperatorSet.Connection(ho_RegionDark, out ho_ConnectedDark);

                // 4.4 closing_rectangle1：矩形结构元的闭运算（先膨胀后腐蚀）
                //     参数 3, 3 是结构元的宽和高；作用是填补药片中间被反光切开的细缝，
                //     让一颗药片重新连成一个整体
                HOperatorSet.ClosingRectangle1(ho_ConnectedDark, out ho_RegionClosed, 3, 3);

                //     fill_up：填孔。把区域内部被包围的“孔”（药片上的高光点）填满
                HOperatorSet.FillUp(ho_RegionClosed, out ho_RegionFillUp);

                // 4.5 select_shape：面积筛选，1000~99999 像素之间才算有效药片，去掉细小噪点
                HOperatorSet.SelectShape(ho_RegionFillUp, out ho_SelectedPills, "area", "and", 1000, 99999);

                // 4.6 opening_circle：圆形结构元的开运算（先腐蚀后膨胀），半径 4.5
                //     作用：把粘连在一起的两颗药片从细颈处断开，同时磨掉毛刺
                HOperatorSet.OpeningCircle(ho_SelectedPills, out ho_RegionOpening, 4.5);

                //     connection + select_shape：开运算后重新拆分成单颗，再按面积筛一次
                HOperatorSet.Connection(ho_RegionOpening, out ho_ConnectedPills);
                HOperatorSet.SelectShape(ho_ConnectedPills, out ho_PillsRaw, "area", "and", 1000, 99999);

                // 4.7 shape_trans：转凸包，把药片轮廓修成规整形状，
                //     这样后面做 intersection 求交和算面积时结果更稳定
                HOperatorSet.ShapeTrans(ho_PillsRaw, out ho_Pills, "convex");

                //========== 5. 逐个药仓判定：误装 / 漏装 ==========
                // count_obj：数对象数组里有几个对象，正常应为 15 个药仓
                // 如果这里是 0，说明第 2 步的模板没生成成功，后面的循环不会执行任何一次
                HOperatorSet.CountObj(ho_Chambers, out hv_Number);

                // gen_empty_obj：先把两个结果集合建成空对象，后面按需往里 concat
                HOperatorSet.GenEmptyObj(out ho_WrongPill);
                HOperatorSet.GenEmptyObj(out ho_MissingPill);

                // 逐个药仓遍历。注意 select_obj 的索引从 1 开始（1 表示第一个对象），
                // 写成 0 会直接抛 #1301 Wrong value of control parameter
                for (int i = 1; i <= hv_Number; i++)
                {
                    // select_obj：按索引取出对象数组里的第 i 个区域
                    HOperatorSet.SelectObj(ho_Chambers, out ho_Chamber, i);

                    // intersection：求两个区域的交集。药仓 ∩ 药片 = 这个药仓里实际装到的药
                    HOperatorSet.Intersection(ho_Chamber, ho_Pills, out ho_Pill);

                    // area_center：求交集的面积和中心（中心坐标本程序只做占位，不参与判定）
                    HOperatorSet.AreaCenter(ho_Pill, out hv_Area, out hv_Row1, out hv_Column1);

                    if (hv_Area > 0)                              // 面积 > 0：药仓里有东西
                    {
                        // min_max_gray：统计区域在指定图像上的灰度极值。参数 0 表示不做直方图忽略
                        // 这里在蓝通道上统计，用“最暗灰度”判断药片颜色是否正常：
                        // 正常药片是深色（Min 很小）；装成空壳或异物时整体偏亮（Min 偏大）
                        HOperatorSet.MinMaxGray(ho_Pill, ho_ImageBlue, 0, out hv_Min, out hv_Max, out hv_Rang);

                        // 判定条件（两个来源参数，改之前先用 HDevelop 量一遍）：
                        //   面积 < 3800  ：交集太小，说明药片破损或缺角
                        //   最小灰度 < 60 取反：即 Min >= 60，说明不够暗，属于装错（空壳/异物）
                        if (hv_Area < 3800 || hv_Min < 60)
                        {
                            // concat_obj：把这一颗加到“误装”集合里（同样用临时变量防泄漏）
                            HObject ho_TmpWrong;
                            HOperatorSet.ConcatObj(ho_WrongPill, ho_Pill, out ho_TmpWrong);
                            ho_WrongPill.Dispose();
                            ho_WrongPill = ho_TmpWrong;
                        }
                    }
                    else                                          // 面积 = 0：药仓里什么都没有
                    {
                        // 把整个药仓加进“漏装”集合，这样显示时能把空药仓整块标红
                        HObject ho_TmpMissing;
                        HOperatorSet.ConcatObj(ho_MissingPill, ho_Chamber, out ho_TmpMissing);
                        ho_MissingPill.Dispose();
                        ho_MissingPill = ho_TmpMissing;
                    }
                }

                //========== 6. 统计并显示结果 ==========
                // 数药片集合、误装集合、漏装集合里各有多少个对象
                HOperatorSet.CountObj(ho_Pills, out hv_NumberP);        // 药片总数
                HOperatorSet.CountObj(ho_WrongPill, out hv_NumberWP);   // 误装数
                HOperatorSet.CountObj(ho_MissingPill, out hv_NumberMP); // 漏装数

                // HTuple 取整数值用 .I（取浮点用 .D、取字符串用 .S），比强制转换更直观
                int nPills = hv_NumberP.I;
                int nWrong = hv_NumberWP.I;
                int nMissing = hv_NumberMP.I;
                int nOK = nPills - nWrong;                             // 合格数 = 检出总数 - 误装数

                // 6.1 检测结果窗口自适应，并清掉上一次的画面
                HTuple hv_Window = hWindowControl2.HalconWindow;        // 右窗口句柄
                HOperatorSet.GetImageSize(ho_ImageAffineTrans, out width, out height);
                // set_part：让整个摆正后的图像完整显示在窗口里（否则只显示左上角一块）
                HOperatorSet.SetPart(hv_Window, 0, 0, height - 1, width - 1);
                // clear_window：清空窗口，避免这次的画面和上一张图叠在一起
                HOperatorSet.ClearWindow(hv_Window);
                // set_draw 'margin'：区域只画轮廓不填充，方便看清药片本身的图像
                HOperatorSet.SetDraw(hv_Window, "margin");
                // set_line_width：线宽 3，画面更清楚
                HOperatorSet.SetLineWidth(hv_Window, 3);

                // 6.2 先画底图，再画药片（森林绿），先画的在下层
                HOperatorSet.SetColor(hv_Window, "forest green");
                HOperatorSet.DispObj(ho_ImageAffineTrans, hv_Window);
                HOperatorSet.DispObj(ho_Pills, hv_Window);

                // 6.3 误装、漏装用红色标出（与课件效果图保持一致）
                HOperatorSet.SetColor(hv_Window, "red");
                HOperatorSet.DispObj(ho_WrongPill, hv_Window);
                HOperatorSet.DispObj(ho_MissingPill, hv_Window);

                // 6.4 右上角给出总判定。
                //     disp_message 是项目里 HalconAPI.cs 中封装的显示函数（HDevelop 导出），
                //     参数：窗口、文本、坐标系 'window'、行、列、颜色、是否带底框
                //     这里用英文是刻意的：HALCON 窗口默认字体不含中文字形，写中文会变成方块
                if (nWrong > 0 || nMissing > 0)
                {
                    HalconAPI.disp_message(hv_Window, "Not OK", "window", 12, 612, "red", "true");
                }
                else
                {
                    HalconAPI.disp_message(hv_Window, "OK", "window", 12, 612, "forest green", "true");
                }

                // 6.5 左上角三行统计。哪一项不为 0，就把那一行标红，便于一眼看出问题类型
                HTuple hv_Colors = new HTuple("black", "black", "black");   // 默认三行都是黑字
                if (nWrong > 0)
                {
                    hv_Colors[1] = "red";                                  // 第二行：误装
                }
                if (nMissing > 0)
                {
                    hv_Colors[2] = "red";                                  // 第三行：漏装
                }
                // 一个 HTuple 里放三条字符串，disp_message 会逐行显示（行距自动）
                HTuple hv_Message = new HTuple("# OK      : " + nOK,
                                               "# Wrong   : " + nWrong,
                                               "# Missing : " + nMissing);
                HalconAPI.disp_message(hv_Window, hv_Message, "window", 12, 12, hv_Colors, "true");

                // 6.6 操作日志：中文写在 listBox 里（WinForm 控件显示中文没有字体问题）
                string strResult;
                if (nWrong > 0 || nMissing > 0)
                {
                    strResult = "Not OK";
                }
                else
                {
                    strResult = "OK";
                }
                listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  药片 " + nPills
                    + " 个，误装 " + nWrong + " 个，漏装 " + nMissing + " 个 → " + strResult);

                if (listBox1.Items.Count > 200)       // 日志超过 200 条就清空，避免越跑越卡
                {
                    listBox1.Items.Clear();
                }
                listBox1.TopIndex = listBox1.Items.Count - 1;   // 自动滚动到最新一条
            }
            catch (HalconException hex)
            {
                // 捕获 HALCON 算子抛出的异常：显示错误号与英文描述，比“未处理的异常”弹窗有用
                // 常见错误号：#1401 控制参数个数不对（多半是上游输出了空 tuple）
                //            #1301 控制参数取值非法（如 select_obj 索引为 0）
                MessageBox.Show("检测过程出错：" + hex.GetErrorMessage(), "Halcon 错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                // 无论成功还是异常，本次检测生成的中间对象都要释放，
                // 否则每点一次“检测图像”就残留几十个图像/区域句柄，内存和句柄数持续上涨
                FreeResultObjects();
            }
        }

        #endregion 3. 检测图像（对应 HDevelop 主程序 main，胶囊泡罩检测）

        #region 4. 工具方法

        /// <summary>
        /// 求基准位姿：读被检图同目录下的 blister_reference.png，
        /// 算出标准图泡罩的中心 (RowRef, ColumnRef) 和朝向 (PhiRef)，
        /// 作为所有被检图的公共基准（本案例实测约为 228.5 / 320.7 / 0.002）。
        /// </summary>
        private void GetRefPose(out HTuple hv_RowRef, out HTuple hv_ColumnRef, out HTuple hv_PhiRef)
        {
            // out 参数先给默认值，避免异常路径下编译器报“未赋值”
            hv_RowRef = 0;
            hv_ColumnRef = 0;
            hv_PhiRef = 0;

            // 标准图与被检图同目录。path 是 HTuple，取字符串用 .S
            string strRefPath = Path.Combine(Path.GetDirectoryName(path.S), "blister_reference.png");
            if (!File.Exists(strRefPath))
            {
                // 缺少标准图时，药仓模板必然套不准，宁可明确报错，也不要算出似是而非的结果
                throw new HalconException("同目录下缺少标准图 blister_reference.png：" + strRefPath);
            }

            HObject ho_RefImage = null, ho_RefChannel = null, ho_RefRegion = null;
            HObject ho_RefBlister = null, ho_RefRotImage = null, ho_RefBlisterT = null;
            try
            {
                HTuple hv_Phi0, hv_Area0, hv_Row0, hv_Column0, hv_HomMatRef;

                // 与第 3 步同样的思路：先在标准图上定位泡罩
                HOperatorSet.ReadImage(out ho_RefImage, strRefPath);    // 标准图
                HOperatorSet.AccessChannel(ho_RefImage, out ho_RefChannel, 1);   // 取第 1 个通道（红）
                HOperatorSet.Threshold(ho_RefChannel, out ho_RefRegion, 90, 255);   // 二值化
                HOperatorSet.ShapeTrans(ho_RefRegion, out ho_RefBlister, "convex");   // 填平凸包
                HOperatorSet.OrientationRegion(ho_RefBlister, out hv_Phi0);     // 求角度
                HOperatorSet.AreaCenter(ho_RefBlister, out hv_Area0, out hv_Row0, out hv_Column0);  // 求中心

                // 标准图自己先摆正：位姿 (行, 列, 角度) → (行, 列, 0)
                // 起止位置相同，所以只是绕自身中心旋转，中心坐标不变
                HOperatorSet.VectorAngleToRigid(hv_Row0, hv_Column0, hv_Phi0, hv_Row0, hv_Column0, 0, out hv_HomMatRef);

                // 图像和泡罩区域分别做仿射变换（hdev 第 30、40 行）：
                //   AffineTransImage 输出摆正后的图像，用于显示；
                //   AffineTransRegion 输出摆正后的泡罩区域，基准朝向和基准中心必须在这个区域上算，
                //   不能拿图像去求——图像定义域是整幅图，求出的中心会偏到图像中心。
                HOperatorSet.AffineTransImage(ho_RefImage, out ho_RefRotImage, hv_HomMatRef, "constant", "false");
                HOperatorSet.AffineTransRegion(ho_RefBlister, out ho_RefBlisterT, hv_HomMatRef, "nearest_neighbor");

                // 在摆正后的泡罩区域上求朝向，再整体加 180°，与 5×3 药仓网格方向对齐
                HOperatorSet.OrientationRegion(ho_RefBlisterT, out hv_PhiRef);
                hv_PhiRef = (new HTuple(180)).TupleRad() + hv_PhiRef;
                HOperatorSet.AreaCenter(ho_RefBlisterT, out hv_Area0, out hv_RowRef, out hv_ColumnRef);
            }
            finally
            {
                // 标准图相关的对象只在这里用一次，用完立即释放
                FreeHObject(ho_RefImage, ho_RefChannel, ho_RefRegion, ho_RefBlister, ho_RefRotImage, ho_RefBlisterT);
            }
        }

        /// <summary>
        /// 释放本次检测产生的中间对象。
        /// 注意：ho_Image（输入图）、path、width、height 是输入数据，不能在这里释放。
        /// </summary>
        private void FreeResultObjects()
        {
            FreeHObject(ho_RegionBright, ho_ConnectedBright, ho_SelectedBright, ho_Blister,
                ho_Rectangle, ho_Chambers, ho_ChambersUnion, ho_ImageAffineTrans,
                ho_ImageReduced, ho_ImageRed, ho_ImageGreen, ho_ImageBlue,
                ho_RegionDark, ho_ConnectedDark, ho_RegionClosed, ho_RegionFillUp,
                ho_SelectedPills, ho_RegionOpening, ho_ConnectedPills, ho_PillsRaw,
                ho_Pills, ho_Chamber, ho_Pill, ho_WrongPill, ho_MissingPill);
        }

        /// <summary>
        /// 批量释放 HALCON 的图标对象。
        /// 逐个判空 + IsInitialized()，是因为同一对象可能被重复释放过，
        /// 直接 Dispose 已释放的对象会抛异常。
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
            // 窗体关闭：把所有 HALCON 对象释放干净，避免进程退出前内存一直被占着
            FreeResultObjects();
            FreeHObject(ho_Image);
        }

        #endregion 4. 工具方法
    }
}