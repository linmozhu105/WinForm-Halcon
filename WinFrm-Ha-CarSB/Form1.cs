//======================================================================================
// 文件：Form1.cs
// 项目：WinFrm-Ha-CarSB（C# WinForm + HALCON 24.05 Progress）
// 功能：车牌定位与字符识别 —— 摆正 → 增强 → HSV 饱和度定位车牌 → 长宽比筛选
//       → 内缩取字符区 → 字符分割排序 → MLP 分类器逐字识别 → 输出车牌号
//--------------------------------------------------------------------------------------
// 代码结构（一次检测 = 一个入口方法 + 六个步骤方法，读代码时按编号顺序看即可）
//   button2_Click        检测入口：判空 → 建临时对象表 → 依次调用步骤 → 显示 → 释放
//   CorrectOrientation   步骤 1  估计文本行方向并反向旋转，把车牌摆正
//   EnhanceContrast      步骤 2  emphasize 增强局部对比度
//   MedianDenoise        步骤 3  median_image 中值滤波（OCR 用这一张图）
//   LocatePlate          步骤 4  HSV 饱和度自动阈值 + 面积/矩形度初筛 + 膨胀填孔 + 转旋转矩形
//   SelectPlateRegion    步骤 5  按最小外接矩形长宽比 2.8~4.3 挑出车牌
//   ExtractCharacters    步骤 6  内缩取字符区 → 自动阈值 → 连通域 → 按轮廓长/面积筛字符
//                                → 膨胀合并 → 求交整理 → 按行排序
//   RecognizePlate       步骤 7  调用 MLP 分类器逐字识别
//   DisplayResult        步骤 8  窗口显示与日志输出
//--------------------------------------------------------------------------------------
// 资源管理（本次整理的重点）
//   一次检测会创建十几个 HImage / HRegion，原先全部挂在字段上且从不释放，
//   连续检测时句柄只增不减。现在改为：
//     1. 只有一个原图 hi_Image 作为会话级字段，跨按钮保留；
//     2. 其余中间对象一律是方法内局部变量，创建后立刻登记进 aTempObjects 列表；
//     3. 检测入口用 finally 调 FreeObjects 统一释放，无论成功、失败还是提前返回都会释放；
//     4. OCR 分类器 HOCRMlp 属于句柄对象，在 RecognizePlate 内用 try/finally 单独释放。
//--------------------------------------------------------------------------------------
// 算法参数（全部沿用原程序取值，未做任何调整，改动前请先在 HDevelop 中重测）
//   方向搜索范围 ±50°，字符高度 50，emphasize(7,7,1)，median_image('circle',5,'mirrored')
//   饱和度自动阈值 'max_separability'/'light'，开运算半径 2.0
//   车牌初筛 area 32000~350000、rectangularity 0.4~1、row 0~2780
//   车牌长宽比 2.8~4.3，膨胀半径 8.0
//   单车牌分支：腐蚀 80×80，字符 area 下限 500；多车牌分支：按面积 110000~340000 重筛，腐蚀 80×120，字符 area 下限 600
//   字符筛选 contlength 105~150000、area 下限 500/600、上限 100000
//--------------------------------------------------------------------------------------
// 编程接口
//   全部使用 HALCON 的面向对象封装：HImage / HRegion / HOCRMlp / HTuple 的实例方法。
//   返回值约定：算子的第一个输出作为方法返回值，其余输出用 out 参数带出，
//   例如 Decompose3(out imageG, out imageB) 的返回值就是 R 通道。
//--------------------------------------------------------------------------------------
// 运行前提
//   1. 平台目标必须是 x64：HALCON 24.05 只提供 64 位运行库（bin\x64-win64）；
//   2. OCR 分类器 charact.omc 必须位于 exe 同目录（代码取 Application.StartupPath）；
//   3. 被检图应为正对拍摄的彩色车牌图，倾斜角度在 ±50° 以内。
//--------------------------------------------------------------------------------------
// 窗体控件与事件对应关系
//   button1（打开图片）  -> button1_Click   选择图像并显示到左侧窗口
//   button2（检测图像）  -> button2_Click   定位车牌、识别字符并显示到右侧窗口
//   hSmartWindowControl1 / hSmartWindowControl2   原图窗口（左） / 结果窗口（右）
//   listBox1            操作日志，本次起同时记录识别结果（中文在 WinForm 控件里不会变方块）
//   dataGridView1       预留的数据表格，本工程未写入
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

namespace WinFrm_Ha_CarSB
{
    public partial class Form1 : Form
    {
        // 创建窗体并初始化设计器生成的控件
        public Form1()
        {
            InitializeComponent();
        }

        #region 1. 会话级字段
        // 只有原图需要跨按钮保留：打开图片时写入，检测时读取。
        // 其余中间对象已经全部改为方法内局部变量 + 临时表统一释放，不再挂在字段上。
        private HImage hi_Image;
        #endregion

        #region 2. 打开图片
        // 单击按钮后，选择并载入待处理图像
        private void button1_Click(object sender, EventArgs e)
        {
            // 创建文件选择对话框
            OpenFileDialog ofd = new OpenFileDialog();
            // 设置对话框标题
            ofd.Title = "选择图片";
            // 关闭对话框后恢复到之前的目录
            ofd.RestoreDirectory = true;
            // 限定可选择的图像文件格式
            ofd.Filter = "图像文件|*.png;*.jpg;*.bmp;*.jpeg";
            // 只允许选择一个文件
            ofd.Multiselect = false;
            // 用户取消选择时，结束本次操作
            if (ofd.ShowDialog() != DialogResult.OK) return;

            // 释放之前载入的图像，避免重复载入造成资源占用
            if (hi_Image != null && hi_Image.IsInitialized()) hi_Image.Dispose();

            // 从所选文件创建 Halcon 图像对象
            hi_Image = new HImage(ofd.FileName);

            // 在左侧窗口显示原始图像，并自适应整幅图
            hSmartWindowControl1.HalconWindow.DispObj(hi_Image);
            hSmartWindowControl1.SetFullImagePart();

            // 在日志列表中记录载入时间和文件名
            listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  载入图像：" + ofd.SafeFileName);
        }
        #endregion

        #region 3. 检测入口（编排整个流程，不写具体算子）
        // 单击按钮后，执行完整检测流程：判空 → 登记临时对象 → 七步处理 → 显示 → 统一释放
        private void button2_Click(object sender, EventArgs e)
        {
            // 前置检查：未载入图像时提示并直接返回，避免对 null 调用 HALCON 方法
            if (hi_Image == null || !hi_Image.IsInitialized())
            {
                MessageBox.Show("请先点击\"打开图片\"载入一张车牌图像！", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 本次检测创建的所有 HImage / HRegion 都登记在这里，最后由 finally 统一释放
            List<HObject> aTempObjects = new List<HObject>();

            try
            {
                // ---------- 步骤 1：方向校正，得到摆正后的图像 ----------
                HTuple hv_OrientationAngle;
                HImage imageRotate = CorrectOrientation(hi_Image, aTempObjects, out hv_OrientationAngle);

                // ---------- 步骤 2、3：增强与中值滤波 ----------
                HImage imageEmphasize = EnhanceContrast(imageRotate, aTempObjects);
                HImage imageMedian = MedianDenoise(imageEmphasize, aTempObjects);

                // ---------- 步骤 4：HSV 定位车牌候选区域 ----------
                HRegion regionCandidates = LocatePlate(imageEmphasize, aTempObjects);

                // ---------- 步骤 5：按长宽比挑出车牌 ----------
                HRegion regionPlate = SelectPlateRegion(regionCandidates, aTempObjects);
                int nPlateCount = regionPlate.CountObj();

                // 一个都没挑到就没必要继续：直接在主窗口给出提示，然后走 finally 释放
                if (nPlateCount < 1)
                {
                    DisplayImage(imageRotate);
                    listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  未检测到车牌区域");
                    MessageBox.Show("未检测到车牌区域，请确认图像中车牌完整、对比度足够。", "提示",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                // ---------- 步骤 6：字符分割与排序 ----------
                HImage imageReduced;
                HRegion regionChars = ExtractCharacters(regionPlate, imageMedian, nPlateCount,aTempObjects, out imageReduced);

                // ---------- 步骤 7：逐字识别 ----------
                HTuple hv_Confidence;
                HTuple hv_Text = RecognizePlate(regionChars, imageReduced, out hv_Confidence);

                // ---------- 步骤 8：显示与日志 ----------
                DisplayResult(imageRotate, regionPlate, hv_Text);
                WriteLog(hv_Text, hv_Confidence);
            }
            catch (HalconException hex)
            {
                // HALCON 算子异常：显示错误号与英文描述，便于定位是哪一步出错
                MessageBox.Show("检测过程出错：" + hex.GetErrorMessage(), "Halcon 错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                // 非 HALCON 异常（如 OCR 模型文件缺失）
                MessageBox.Show("检测过程出错：" + ex.Message, "错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                // 无论成功、异常还是提前 return，本次检测的中间对象都要释放，
                // 否则每点一次"检测图像"就残留十几个图像/区域句柄
                FreeObjects(aTempObjects);
            }
        }
        #endregion

        #region 4. 处理步骤（每步只做一件事，参数全部沿用原程序）
        /// <summary>
        /// 步骤 1：估计文本行方向并把图像转正。
        /// text_line_orientation 在 ±50° 范围内搜索，输出的是弧度；
        /// rotate_image 需要角度，所以先 TupleDeg() 转成度，再取负号反向旋转。
        /// </summary>
        private HImage CorrectOrientation(HImage imageSource, List<HObject> aTempObjects,out HTuple hv_OrientationAngle)
        {
            // 取图像有效区域，用于估计文本行方向
            HRegion regionDomain = imageSource.GetDomain();
            aTempObjects.Add(regionDomain);

            // 搜索范围：-50°~+50°，转成弧度传入
            HTuple hv_Start = (new HTuple(-50)).TupleRad();
            HTuple hv_End = (new HTuple(50)).TupleRad();

            // 第二个参数 50 是字符高度，HALCON 依此决定参与方向估计的文本行尺度
            hv_OrientationAngle = regionDomain.TextLineOrientation(imageSource, 50, hv_Start, hv_End);

            // 反向旋转：'constant' 表示旋转后区域外按常数（黑）填充
            HImage imageRotate = imageSource.RotateImage(-(hv_OrientationAngle.TupleDeg()), "constant");
            aTempObjects.Add(imageRotate);
            return imageRotate;
        }

        /// <summary>
        /// 步骤 2：增强局部对比度。参数（掩膜宽 7、掩膜高 7、增强强度 1）沿用原程序。
        /// </summary>
        private HImage EnhanceContrast(HImage imageSource, List<HObject> aTempObjects)
        {
            HImage imageEmphasize = imageSource.Emphasize(7, 7, 1);
            aTempObjects.Add(imageEmphasize);
            return imageEmphasize;
        }

        /// <summary>
        /// 步骤 3：中值滤波降噪。'circle' 圆形掩膜、半径 5、边界 'mirrored' 镜像填充。
        /// 注意：OCR 识别用的是这一张滤波后的图，不是上面的增强图。
        /// </summary>
        private HImage MedianDenoise(HImage imageSource, List<HObject> aTempObjects)
        {
            HImage imageMedian = imageSource.MedianImage("circle", 5, "mirrored");
            aTempObjects.Add(imageMedian);
            return imageMedian;
        }

        /// <summary>
        /// 步骤 4：用饱和度通道定位车牌候选区域，输出转成最小外接矩形的候选集合。
        /// 车牌底色鲜艳、饱和度高，所以先按饱和度做自动阈值，再按面积/矩形度/行坐标初筛。
        /// </summary>
        private HRegion LocatePlate(HImage imageEmphasize, List<HObject> aTempObjects)
        {
            // 拆 R/G/B 三通道（返回值是 R 通道，其余用 out 带出）
            HImage imageG, imageB;
            HImage imageR = imageEmphasize.Decompose3(out imageG, out imageB);
            aTempObjects.Add(imageR);
            aTempObjects.Add(imageG);
            aTempObjects.Add(imageB);

            // RGB 转 HSV：H 色调、S 饱和度、V 亮度，返回值是 H 通道
            HImage imageS, imageV;
            HImage imageH = imageR.TransFromRgb(imageG, imageB, out imageS, out imageV, "hsv");
            aTempObjects.Add(imageH);
            aTempObjects.Add(imageS);
            aTempObjects.Add(imageV);

            // 在饱和度通道上做自动阈值：'max_separability' 最大类间方差、'light' 取亮区
            HTuple hv_UsedThreshold;
            HRegion regionSaturated = imageS.BinaryThreshold("max_separability", "light", out hv_UsedThreshold);
            aTempObjects.Add(regionSaturated);

            // 圆形开运算去除细小干扰（半径 2.0）
            HRegion regionOpening = regionSaturated.OpeningCircle(2.0);
            aTempObjects.Add(regionOpening);

            // 拆成独立连通域，每个连通域是一块候选车牌
            HRegion regionConnected = regionOpening.Connection();
            aTempObjects.Add(regionConnected);

            // 初筛：面积 32000~350000、矩形度 0.4~1、区域中心行 0~2780，
            // 'and' 表示三个条件同时满足；row 上限用于排除图像下方的干扰块
            HTuple hv_Features = new HTuple("area", "rectangularity", "row");
            HTuple hv_Min = new HTuple(32000, 0.4, 0);
            HTuple hv_Max = new HTuple(350000, 1, 2780);
            HRegion regionSelected = regionConnected.SelectShape(hv_Features, "and", hv_Min, hv_Max);
            aTempObjects.Add(regionSelected);

            // 膨胀 8 像素，让邻近的碎块连成整块车牌
            HRegion regionDilated = regionSelected.DilationCircle(8.0);
            aTempObjects.Add(regionDilated);

            // 填孔：车牌字符之间的空隙在饱和度图上可能形成孔洞
            HRegion regionFilled = regionDilated.FillUp();
            aTempObjects.Add(regionFilled);

            // 合并为一个区域，再重新拆分（膨胀后可能粘连的块在这里合并成整体）
            HRegion regionUnion = regionFilled.Union1();
            aTempObjects.Add(regionUnion);

            HRegion regionConnected2 = regionUnion.Connection();
            aTempObjects.Add(regionConnected2);

            // 转最小外接旋转矩形，供下一步按长宽比筛选
            HRegion regionRect2 = regionConnected2.ShapeTrans("rectangle2");
            aTempObjects.Add(regionRect2);
            return regionRect2;
        }

        /// <summary>
        /// 步骤 5：逐个候选算最小外接矩形的长宽比，保留 2.8~4.3 的作为车牌。
        /// 中国车牌标准尺寸 440×140，长宽比约 3.14，落在该区间内；
        /// 这里用"先收集下标、再一次性 select_obj"的写法，避免循环里反复 concat_obj 造成句柄泄漏。
        /// </summary>
        private HRegion SelectPlateRegion(HRegion regionCandidates, List<HObject> aTempObjects)
        {
            int nCount = regionCandidates.CountObj();

            // 收集符合长宽比的候选下标（select_obj 的下标从 1 开始）
            HTuple hv_Indices = new HTuple();
            for (int i = 1; i <= nCount; i++)
            {
                HRegion regionOne = regionCandidates.SelectObj(i);
                try
                {
                    // rect2_len1 / rect2_len2 是旋转矩形的两条边长（单位为像素）
                    double dLen1 = regionOne.RegionFeatures("rect2_len1");
                    double dLen2 = regionOne.RegionFeatures("rect2_len2");
                    double dRate = dLen1 / dLen2;

                    if (dRate > 2.8 && dRate < 4.3)
                    {
                        // 存的是"第几个候选"（下标 i），不是候选区域实体本身：
                        // 下标是整数，能放进 HTuple；区域是图标对象（HObject），进不了 HTuple。
                        // 先攒下标，循环结束后用一次 select_obj 按下标取回，全程只创建 1 个结果对象。
                        hv_Indices = hv_Indices.TupleConcat(i);
                    }
                }
                finally
                {
                    // 单个候选只是临时取出来量尺寸，量完立即释放
                    regionOne.Dispose();
                }
            }

            // 一次性按下标取出所有合格候选；一个都没有时返回空区域，交给调用方判空
            HRegion regionResult;
            if (hv_Indices.Length > 0)
            {
                regionResult = regionCandidates.SelectObj(hv_Indices);
            }
            else
            {
                regionResult = new HRegion();
                regionResult.GenEmptyObj();
            }
            aTempObjects.Add(regionResult);
            return regionResult;
        }

        /// <summary>
        /// 步骤 6：在车牌区域内分割字符。
        /// 先用矩形腐蚀把车牌边框、铆钉等边缘排除，再自动阈值取字符，最后按行排序供 OCR 顺序识别。
        /// 两个分支的差异只在"腐蚀尺寸"和"字符面积下限"，所以用参数传入，避免复制两段几乎相同的代码。
        /// </summary>
        private HRegion ExtractCharacters(HRegion regionPlate, HImage imageMedian, int nPlateCount,
            List<HObject> aTempObjects, out HImage imageReduced)
        {
            HRegion regionInner;

            if (nPlateCount == 1)
            {
                // 只找到一块车牌：直接内缩 80×80，字符面积下限 500
                regionInner = regionPlate.ErosionRectangle1(80, 80);
                aTempObjects.Add(regionInner);
                return BuildCharRegions(regionInner, imageMedian, 500, aTempObjects, out imageReduced);
            }

            // 找到多块（含误检）：先按面积 110000~340000 再筛一次，然后内缩 80×120，字符面积下限 600
            HRegion regionByArea = regionPlate.SelectShape("area", "and", 110000, 340000);
            aTempObjects.Add(regionByArea);

            // 重筛后可能一块都不剩，此时返回空区域，避免对空区域继续做腐蚀
            if (regionByArea.CountObj() < 1)
            {
                imageReduced = new HImage();
                aTempObjects.Add(imageReduced);
                HRegion regionEmpty = new HRegion();
                regionEmpty.GenEmptyObj();
                aTempObjects.Add(regionEmpty);
                return regionEmpty;
            }

            regionInner = regionByArea.ErosionRectangle1(80, 120);
            aTempObjects.Add(regionInner);
            return BuildCharRegions(regionInner, imageMedian, 600, aTempObjects, out imageReduced);
        }

        /// <summary>
        /// 步骤 6 的公共部分：在给定区域内做自动阈值 → 连通域 → 按轮廓长/面积筛字符
        /// → 膨胀合并 → 求交整理轮廓 → 按行排序。
        /// dAreaMin 是两个分支唯一不同的参数（500 或 600）。
        /// </summary>
        private HRegion BuildCharRegions(HRegion regionInner, HImage imageMedian, double dAreaMin,
            List<HObject> aTempObjects, out HImage imageReduced)
        {
            // 只保留车牌区域内的像素，排除周边背景
            imageReduced = imageMedian.ReduceDomain(regionInner);
            aTempObjects.Add(imageReduced);

            // 自动阈值分割字符：字符比车牌底色暗，这里取亮区（车牌底色的亮部），
            // 与后面求交配合使用，得到的仍是字符轮廓
            HTuple hv_UsedThreshold;
            HRegion regionThreshold = imageReduced.BinaryThreshold("max_separability", "light", out hv_UsedThreshold);
            aTempObjects.Add(regionThreshold);

            HRegion regionCharConn = regionThreshold.Connection();
            aTempObjects.Add(regionCharConn);

            // 按轮廓长度与面积筛掉过小噪点和过大粘连块
            HTuple hv_Features = new HTuple("contlength", "area");
            HTuple hv_Min = new HTuple(105, dAreaMin);
            HTuple hv_Max = new HTuple(150000, 100000);
            HRegion regionCharSelected = regionCharConn.SelectShape(hv_Features, "and", hv_Min, hv_Max);
            aTempObjects.Add(regionCharSelected);

            // 膨胀把同一字符的断裂笔画连起来
            HRegion regionDilated = regionCharSelected.DilationCircle(8.0);
            aTempObjects.Add(regionDilated);

            HRegion regionUnion = regionDilated.Union1();
            aTempObjects.Add(regionUnion);

            HRegion regionMerged = regionUnion.Connection();
            aTempObjects.Add(regionMerged);

            // 与原始连通域求交：用膨胀后的"整字块"去切原始笔画，得到规整的字符轮廓
            HRegion regionIntersection = regionMerged.Intersection(regionCharConn);
            aTempObjects.Add(regionIntersection);

            // 按字符顺序从上到下、从左到右排序（'row' 为行优先）
            HRegion regionSorted = regionIntersection.SortRegion("character", "true", "row");
            aTempObjects.Add(regionSorted);
            return regionSorted;
        }

        /// <summary>
        /// 步骤 7：调用 MLP 分类器逐字识别。
        /// HOCRMlp 是句柄对象，用完必须 Dispose，否则每检测一次泄漏一个分类器句柄。
        /// </summary>
        private HTuple RecognizePlate(HRegion regionChars, HImage imageReduced, out HTuple hv_Confidence)
        {
            hv_Confidence = new HTuple();

            // 分类器文件必须与 exe 同目录；缺失时给出明确提示，而不是让 HALCON 抛晦涩异常
            string strModelPath = Path.Combine(Application.StartupPath, "charact.omc");
            if (!File.Exists(strModelPath))
            {
                throw new FileNotFoundException("缺少 OCR 分类器文件：" + strModelPath);
            }

            HTuple hv_Result = new HTuple();
            HOCRMlp ocrClassifier = null;
            try
            {
                ocrClassifier = new HOCRMlp(strModelPath);
                // 逐字识别，confidence 输出每个字符的置信度（0~1）
                hv_Result = ocrClassifier.DoOcrMultiClassMlp(regionChars, imageReduced, out hv_Confidence);
            }
            finally
            {
                if (ocrClassifier != null)
                {
                    ocrClassifier.Dispose();
                }
            }
            return hv_Result;
        }
        #endregion

        #region 5. 显示与日志
        /// <summary>
        /// 步骤 8：结果窗口显示摆正后的图像 + 车牌区域 + 识别文字。
        /// 注意：HALCON 窗口默认字体不含中文字形，"车牌号：" 会显示成方块，
        /// 所以中文结论同时写入 listBox1（WinForm 控件显示中文没有字体问题）。
        /// </summary>
        private void DisplayResult(HImage imageShow, HRegion regionPlate, HTuple hv_Text)
        {
            DisplayImage(imageShow);

            // 车牌区域只画轮廓不填充，避免盖住字符本身
            HWindow windowTarget = hSmartWindowControl2.HalconWindow;
            windowTarget.SetColor("green");
            windowTarget.SetDraw("margin");
            windowTarget.DispObj(regionPlate);

            // set_tposition 的坐标是（行, 列），从窗口左上角算起，与图像坐标无关
            windowTarget.SetTposition(100, 50);
            windowTarget.WriteString("车牌号：" + hv_Text.ToString());
        }

        /// <summary>
        /// 只在结果窗口显示一张图像（清屏 → 铺图 → 自适应整幅图）。
        /// </summary>
        private void DisplayImage(HImage imageShow)
        {
            HWindow windowTarget = hSmartWindowControl2.HalconWindow;
            windowTarget.ClearWindow();
            windowTarget.SetColor("green");
            windowTarget.SetDraw("margin");
            windowTarget.DispObj(imageShow);
            hSmartWindowControl2.SetFullImagePart();
        }

        /// <summary>
        /// 把识别结果写入操作日志。中文在这里正常显示，日志超 200 条自动清空并滚动到最新。
        /// </summary>
        private void WriteLog(HTuple hv_Text, HTuple hv_Confidence)
        {
            string strText = hv_Text.Length > 0 ? hv_Text.ToString() : "未识别";
            listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  车牌号：" + strText);

            if (hv_Confidence != null && hv_Confidence.Length > 0)
            {
                listBox1.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  最低置信度：" +
                    hv_Confidence.TupleMin().D.ToString("F3"));
            }

            if (listBox1.Items.Count > 200)
            {
                listBox1.Items.Clear();
            }
            listBox1.TopIndex = listBox1.Items.Count - 1;
        }
        #endregion

        #region 6. 资源释放
        /// <summary>
        /// 释放本次检测登记的全部 HALCON 图标对象（HImage / HRegion 均继承自 HObject）。
        /// 逐个判空 + IsInitialized()，避免对已释放对象重复 Dispose。
        /// </summary>
        private static void FreeObjects(List<HObject> aObjects)
        {
            if (aObjects == null) return;

            for (int i = 0; i < aObjects.Count; i++)
            {
                HObject objTemp = aObjects[i];
                if (objTemp != null && objTemp.IsInitialized())
                {
                    objTemp.Dispose();
                }
            }
            aObjects.Clear();
        }

        // 窗体关闭：释放跨按钮保留的原图。
        // 这里用重写 OnFormClosed 而不是给 FormClosed 事件挂处理方法，
        // 原因是设计器里没有绑定事件，重写虚方法无需改动 Designer.cs 就能生效。
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (hi_Image != null && hi_Image.IsInitialized())
            {
                hi_Image.Dispose();
            }
            base.OnFormClosed(e);
        }
        #endregion
    }
}
