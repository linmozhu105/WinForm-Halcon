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

namespace WinFrm_Ha_YWJC
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }

        // hi_Image：当前显示的图像。ImageModel：建模板时的裁剪图，本工程改为读 shm，暂时用不到
        private HImage hi_Image, ImageModel;

        // Rectangle：建模板的裁剪框。AcceptLevel：合格带。FillLevel：液面处小方框。ChamberSingle：瓶身腔体框
        private HRegion Rectangle, AcceptLevel, FillLevel, ChamberSingle;

        // 十字标记属于 XLD 轮廓类，不是 Region，别和 HRegion 混用
        private HXLDCont Cross;

        // 一维测量句柄，内部记着图像尺寸和剖面位置，measure_pos 靠它工作
        private HMeasure MeasureHandle;

        // 形状模板句柄，直接由 .shm 文件构造，不用每次重算
        private HShapeModel ModelID;

        // 模板匹配输出：每个瓶头一个元素，分别是行、列、角度、得分
        private HTuple Row, Column, Angle, Score;

        // 一次测量的输出：边缘行、边缘列、梯度幅值、相邻边缘间距
        private HTuple RowEdge, ColumnEdge, Amplitude, Distance;

        // 累加所有瓶子的液面行坐标和边缘列坐标
        private HTuple FillLevelHeight, ColumnEdges;

        // 图像像素宽高，gen_measure_rectangle2 必须与它一致，否则 measure_pos 报 #8554
        private HTuple Width, Height;

        // 不合格瓶数量
        private int NGnum;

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
            // SetFullImagePart()：把图像显示到窗口的整个区域，而不是只显示图像的一部分
            hSmartWindowControl1.SetFullImagePart();
        }

        private void button2_Click(object sender, EventArgs e)
        {
            if (hi_Image == null || !hi_Image.IsInitialized())
            {
                MessageBox.Show("请先点击“打开图片”");
                return;
            }
            #region 创建模板 已从文件获取

            //// 先创建空区域对象，GenRectangle1 才有东西可写
            //Rectangle = new HRegion();
            //// 参数顺序：左上角行、左上角列、右下角行、右下角列
            //Rectangle.GenRectangle1(230.0, 280, 317, 330);
            //ImageModel = hi_Image.ReduceDomain(Rectangle);
            //ModelID = ImageModel.CreateShapeModel("auto", 0, 0," auto"," auto", "use_polarity", "auto"," auto");

            #endregion 创建模板 已从文件获取

            // get_image_size：取当前图像的像素宽高。测量句柄必须和它是同一个尺寸
            hi_Image.GetImageSize(out Width, out Height);
            // 取显示控件的绘图窗口句柄，后面所有显示和画图都用它
            HWindow windowTarget = hSmartWindowControl2.HalconWindow;
            // 清空窗口，避免上一轮的结果和这一轮叠在一起
            windowTarget.ClearWindow();
            // 默认用绿色画，后续按 OK/NG 再临时改色
            windowTarget.SetColor("green");
            // margin 表示只画区域轮廓不填充，这样不会挡住图像
            windowTarget.SetDraw("margin");
            // 先把图像画上去，区域必须画在图像之后，否则会被图像覆盖
            windowTarget.DispObj(hi_Image);
            // 让图像铺满整个控件显示区
            hSmartWindowControl2.SetFullImagePart();
            try
            {
                // 拼出模板文件的完整路径，放在程序运行目录（bin\Debug）下
                string strModelPath = Path.Combine(Application.StartupPath, "YWJC.shm");
                // 模板文件不存在就没法继续，直接给出明确提示
                if (!File.Exists(strModelPath))
                {
                    throw new FileNotFoundException("缺少 shm 模板文件：" + strModelPath);
                }
                // 直接读 shm 构造形状模板句柄，省掉每帧重建模板的开销
                ModelID = new HShapeModel(strModelPath);
                // 先创建空的测量句柄对象，GenMeasureRectangle2 才有东西可写
                MeasureHandle = new HMeasure();
                // 参数依次为：中心行、中心列、Phi=90 度（剖面竖直）、半长 75、半宽 20、图像宽、图像高、插值方式
                // 中心和长度这里先给初值，真正位置靠下面 translate_measure 平移过去
                MeasureHandle.GenMeasureRectangle2(0, 0, (new HTuple(90)).TupleRad(), 75, 20, Width, Height, "bilinear");
                //for (int i = 0; i < 10; i++)
                //{
                // find_shape_model：在整幅图里找所有瓶头。MinScore 0.7，NumMatches 0 表示不限个数
                // 输出 Row/Column 是每个瓶头的中心坐标，Score 是各自的匹配得分
                ModelID.FindShapeModel(hi_Image, 0, 0, 0.7, 0, 0.1, "least_squares", 0, 0.9, out Row, out Column, out Angle, out Score);
                // 先建空的区域对象，GenRectangle2 才能往里写
                if (Score.Length == 0)
                {
                    MessageBox.Show("没有匹配到瓶头，请检查模板或降低 MinScore");
                    return;
                }
                AcceptLevel = new HRegion();
                // 画合格带：中心行 = 瓶头平均行 - 160（瓶头到标准液面的固定距离），横向半长按最左最右瓶铺满
                // 半宽 15 就是允许的液位偏差范围
                AcceptLevel.GenRectangle2(Row.TupleMean() - 160, Column.TupleMean(), 0, 30 + (Column.TupleMax() - Column.TupleMin()) / 2, 15);
                // 计数器清零，每点一次检测重新统计
                NGnum = 0;
                // 累加器清零，对应 HDevelop 里的 FillLevelHeight := []、ColumnEdges := []
                FillLevelHeight = new HTuple();
                ColumnEdges = new HTuple();
                // 按匹配到的瓶头数量逐个测量，Score.Length 就是瓶子个数
                for (int j = 0; j < Score.Length; j++)
                {
                    // translate_measure：把测量矩形平移到这一瓶的液面附近，只平移不改角度
                    // 行 = 瓶头平均行 - 135，列 = 这一瓶自己的列坐标
                    MeasureHandle.TranslateMeasure(Row.TupleMean() - 135, Column[j]);
                    // measure_pos：沿剖面找边缘。Sigma 2 平滑，Threshold 7 梯度下限，'all' 明暗都算，'first' 取第一个
                    // 输出 RowEdge/ColumnEdge 是边缘坐标，Amplitude 是梯度强度，Distance 是相邻边缘间距
                    hi_Image.MeasurePos(MeasureHandle, 2, 7, "all", "first", out RowEdge, out ColumnEdge, out Amplitude, out Distance);
                    // 把这一瓶的液面行、边缘列追加到元组末尾，相当于 HDevelop 的 [FillLevelHeight, RowEdge]
                    FillLevelHeight = FillLevelHeight.TupleConcat(RowEdge);
                    ColumnEdges = ColumnEdges.TupleConcat(ColumnEdge);
                    // 新建十字轮廓对象，再把十字画到液面坐标上
                    Cross = new HXLDCont();
                    Cross.GenCrossContourXld(RowEdge, ColumnEdge, 15, 0);
                    // 新建区域对象，再在液面处生成一个小方框
                    FillLevel = new HRegion();
                    FillLevel.GenRectangle2(RowEdge, ColumnEdge, 0, 28, 20);
                    // 判定：液面行与标准液位的差值超过容差就判 NG
                    if ((FillLevelHeight[j] - Row.TupleMean() + 160).TupleAbs() >= 15)
                    {
                        // NG 时额外框出整个瓶身腔体，方便人眼复核
                        ChamberSingle = new HRegion();
                        ChamberSingle.GenRectangle2(Row.TupleMean() - 133, Column[j], 0, 35, 90);
                        // 用累加后的元组重新画一次十字和小方框，保证和下面显示用的是同一组坐标
                        Cross.GenCrossContourXld(FillLevelHeight[j], ColumnEdges[j], 15.0, 0);
                        FillLevel.GenRectangle2(FillLevelHeight[j], ColumnEdges[j], 0.0, 28, 20);
                        NGnum++;
                        windowTarget.SetColor("red");
                        // 瓶身腔体框在最下层，最后再画十字，避免被盖住
                        windowTarget.DispObj(ChamberSingle);
                        YWJCAPI.disp_message(windowTarget, "NG", "image", FillLevelHeight[j] - 50, ColumnEdges[j] - 10, "red", "false");
                    }
                    else
                    {
                        YWJCAPI.disp_message(windowTarget, "OK", "image", FillLevelHeight[j] - 50, ColumnEdges[j] - 10, "green", "false");
                        windowTarget.SetColor("green");
                    }
                    // 液面处的小矩形和十字标记
                    windowTarget.DispObj(FillLevel);
                    windowTarget.DispObj(Cross);
                    // 这一瓶已经画到窗口上，本轮临时图形用完即释放，避免每瓶都留一个句柄在内存里
                    if (Cross != null && Cross.IsInitialized()) { Cross.Dispose(); }
                    if (FillLevel != null && FillLevel.IsInitialized()) { FillLevel.Dispose(); }
                    if (ChamberSingle != null && ChamberSingle.IsInitialized()) { ChamberSingle.Dispose(); }
                }
                if (NGnum > 0)
                {
                    YWJCAPI.disp_message(windowTarget, "NG:" + NGnum, "window", 50, 30, "red", "true");
                }
                else
                {
                    YWJCAPI.disp_message(windowTarget, "全部合格", "window", 50, 30, "green", "true");
                }
                //}
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
            finally
            {
                // 捕获异常后，本轮产生的 HALCON 对象也要释放，避免内存泄漏
                FreeResultObjects();
            }
        }
        /// <summary>
        /// 批量释放 HALCON 的图标对象。
        /// 逐个判空 + IsInitialized()，是因为同一对象可能被重复释放过，
        /// 直接 Dispose 已释放的对象会抛异常。
        /// </summary>
        private void FreeHObj(params HObject[] hObjects)
        {
            for (int i = 0; i < hObjects.Length; i++)
            {
                if (hObjects[i] != null && hObjects[i].IsInitialized())
                {
                    hObjects[i].Dispose();
                }
            }
        }
        /// <summary>
        /// 批量释放 HALCON 的句柄对象，测量句柄和模板句柄走这里。
        /// HMeasure、HShapeModel 继承自 HHandle，不是 HObject，
        /// 塞进 FreeHObj 的 params 数组会编译失败。
        /// </summary>
        private void FreeHandle(params HHandle[] hHandles)
        {
            for (int i = 0; i < hHandles.Length; i++)
            {
                if (hHandles[i] != null && hHandles[i].IsInitialized())
                {
                    hHandles[i].Dispose();
                }
            }
        }
        /// <summary>
        /// 释放本轮检测产生的全部 HALCON 对象，按钮结尾调一次。
        /// hi_Image 不在这里释放，它还要留在窗口显示，换图时由 button1 释放。
        /// </summary>
        private void FreeResultObjects()
        {
            // 图标类：合格带、液面小方框、瓶身腔体框、模板裁剪框、十字轮廓、建模板用的裁剪图
            FreeHObj(AcceptLevel, FillLevel, ChamberSingle, Rectangle, Cross, ImageModel);
            // 句柄类：一维测量句柄、形状模板句柄
            FreeHandle(MeasureHandle, ModelID);
            // 释放后置空，下次新建之前不会被误用到已释放的对象
            AcceptLevel = null;
            FillLevel = null;
            ChamberSingle = null;
            Cross = null;
            MeasureHandle = null;
            ModelID = null;
        }

    }
}