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

namespace WinFrm_Ha_DLBLH3
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }
        HImage image = null; // 用于存储图像的HImage对象
        HDevEngine hDevEngine = new HDevEngine();   // 定义Halcon开发引擎，用于执行Halcon HDev程序
        HDevProgram hDevProgram = null;     // 定义HDevProgram对象，用于加载HDev程序       
        HDevProgramCall hDevProgramCall = null;     // 定义HDevProgramCall对象，用于调用执行HDev程序
        private void button1_Click(object sender, EventArgs e)
        {
            // 创建OpenFileDialog对象，用于选择本地图像文件
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择图片";                                   // 设置对话框标题
            ofd.RestoreDirectory = true;                              // 每次打开对话框时恢复到上次访问的目录
            ofd.Filter = "图像文件|*.png;*.jpg;*.bmp;*.jpeg";         // 设置文件过滤器，只显示常见图像格式
            ofd.Multiselect = false;                                  // 只允许选择单个文件

            // 如果用户取消选择，则直接返回
            if (ofd.ShowDialog() != DialogResult.OK) { return; }

            // 如果已有图像对象，先释放其资源，避免内存泄漏
            if (image != null && image.IsInitialized())
            {
                image.Dispose();
            }

            // 创建新的HImage对象，加载选择的图像文件
            image = new HImage(ofd.FileName);

            // 将图像显示到第一个Halcon窗口控件中
            hSmartWindowControl1.HalconWindow.DispObj(image);

            // 设置图像以完整方式显示在窗口中
            hSmartWindowControl1.SetFullImagePart();
        }

        private void button2_Click(object sender, EventArgs e)
        {
            // 构建HDev程序的完整路径
            string path = Path.Combine(Application.StartupPath, "HDev", "DianLuBan.hdev");
            // 创建HDevProgram对象，加载指定的HDev程序
            hDevProgram = new HDevProgram(path);
            // 将当前图像设置为全局图标变量
            hDevEngine.SetGlobalIconicVarObject("SearchImage", image);
            // 创建HDevProgramCall对象，准备执行程序
            hDevProgramCall = new HDevProgramCall(hDevProgram);
            // 执行HDev程序
            hDevProgramCall.Execute();

            // 从程序执行结果中获取处理后的图像和区域
            HTuple Area1 = hDevProgramCall.GetCtrlVarTuple("Area1");
            HTuple Area2 = hDevProgramCall.GetCtrlVarTuple("Area2");
            HRegion SortedRegions1 = hDevProgramCall.GetIconicVarRegion("SelectedRegions1");
            HRegion SortedRegions2 = hDevProgramCall.GetIconicVarRegion("SelectedRegions2");


            // 准备第二个Halcon窗口用于显示结果
            HWindow window = hSmartWindowControl2.HalconWindow;
            window.SetColor("green");          // 设置绘制颜色为绿色
            window.SetDraw("margin");          // 设置绘制模式为边缘
            if (Area1.Length == 14 && Area2.Length == 14)
            {
                textBox1.Text = "OK";
            }
            else
            {
                textBox1.Text = "NG";
            }
            // 在第二个窗口中显示处理后的图像和检测到的区域
            hSmartWindowControl2.HalconWindow.DispObj(image);
            hSmartWindowControl2.HalconWindow.DispObj(SortedRegions1);
            hSmartWindowControl2.HalconWindow.DispObj(SortedRegions2);
            window.SetTposition(50, 30);  // 设置文本的起始位置
            window.WriteString(textBox1.Text);  // 在窗口中写入文本
            // 设置图像以完整方式显示在窗口中
            hSmartWindowControl2.SetFullImagePart();
        }
    }
}
