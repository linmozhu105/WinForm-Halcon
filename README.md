# WinForm-Halcon

C# WinForm + HALCON 24.05 机器视觉检测合集：一个解决方案里放了六个可独立运行的视觉检测工程，覆盖**几何定位、模板阵列、颜色空间分析、灰度形态学、形状模板匹配、OCR 识别**六类典型任务。全部代码带中文注释，并配有两份中文说明文档（项目分类、待完善清单）。

> 定位：个人学习与毕设/课程实践用的视觉检测示例集。每个工程都是"打开图片 → 点检测 → 看结果"的最小可运行闭环，算法流程与 HALCON 官方 HDevelop 例程对应。

## 工程一览

| 工程 | 检测任务 | 核心算法 | 关键算子 | 编程接口 |
| --- | --- | --- | --- | --- |
| **WinFrm-Ha-bister** | 胶囊泡罩板：误装 / 漏装判定 | 位姿对齐 + 5×3 药仓模板 + 局部阈值分割 + 交集判定 | `vector_angle_to_rigid`、`affine_trans_image`、`gen_rectangle2`、`union1`、`var_threshold`、`intersection` | `HOperatorSet` |
| **WinFrm-Ha-bisterLX** | 同上（算法等价的独立实现版） | 同上，写法不同：全局部变量 + 手写文字 | 同上 | `HOperatorSet` |
| **WinFrm-ha-BXS** | 彩色保险丝按颜色分档计数 | RGB→HSV，按色调分段 + 面积筛选 + 中心标注 | `trans_from_rgb`、`threshold`、`reduce_domain`、`select_shape` | `HOperatorSet` |
| **WinFrm-Ha-DLB** | 亮斑 / 暗斑缺陷提取 | 灰度开闭运算 + 动态阈值 | `gray_opening_shape`、`gray_closing_shape`、`dyn_threshold` | `HOperatorSet` |
| **WinFrm-Ha-PCB** | PCB 针脚数量核验（上下各 14 脚） | 形状模板匹配定位 + 上下带状 ROI 计数 | `find_shape_model`、`gen_rectangle2`、`reduce_domain`、`select_shape` | `HImage` / `HShapeModel` |
| **WinFrm-Ha-CarSB** | 车牌定位与字符识别 | 文本方向校正 + HSV 定位 + 字符分割排序 + MLP 识别 | `text_line_orientation`、`rotate_image`、`binary_threshold`、`sort_region`、`do_ocr_multi_class_mlp` | `HImage` / `HOCRMlp` |

> **在建工程**：`WinFrm-Ha-YWJC`（目录 `WinFrm-Ha-YW`）已建好第二代窗体骨架（`HSmartWindowControl` × 2 + 日志 + 数据表格 + 工具栏）并加入解决方案，算法尚未实现，`Form1.cs` 目前只有构造函数。纳入仓库是为了保证 `.sln` 能完整加载，不做功能承诺。

六个工程的界面由同一套模板复制而来（菜单栏 / 工具栏 / 状态栏 / 左右两个显示窗口 / 日志 / 数据表格），差别在算法内核与显示控件的代次：

- **第一代**（bister、bisterLX、BXS、DLB）：`HWindowControl` + 手算 `set_part` + `HOperatorSet` 过程式调用；
- **第二代**（PCB、CarSB）：`HSmartWindowControl`（支持缩放拖动）+ `SetFullImagePart()` + 面向对象封装（`HImage` / `HRegion` / `HShapeModel` / `HOCRMlp`）。

## 环境要求

| 项 | 版本 |
| --- | --- |
| 操作系统 | Windows 10 / 11 x64 |
| IDE | Visual Studio 2022（含 .NET 桌面开发工作负载） |
| 运行时 | .NET Framework 4.8 |
| 视觉库 | HALCON 24.05 Progress（64 位） |

三条硬性前提：

1. **平台目标必须是 x64**。HALCON 24.05 只提供 64 位运行库，以 32 位进程运行会在创建 HALCON 窗口控件处抛 `BadImageFormatException`；
2. **PATH 需要包含 `%HALCONROOT%\bin\x64-win64`**，否则加载不到 `halcon.dll`；
3. **仓库不包含 `halcondotnet.dll`**（版权归 MVTec），需自行安装 HALCON 后再引用。

## 快速开始

### 1. 克隆并打开

```bash
git clone https://github.com/linmozhu105/WinForm-Halcon.git
```

双击 `WinFrm-Ha-bister.sln` 用 VS2022 打开。

### 2. 把 HALCON 引用指到自己的安装目录

各工程的 csproj 里，`halcondotnet.dll` 的引用路径写的是开发机上的相对路径：

```xml
<HintPath>..\..\..\..\2.develop\Halcon\HALCON-24.05-Progress\bin\dotnet35\halcondotnet.dll</HintPath>
```

在 VS 里展开任一工程的「引用」，找到 `halcondotnet` → 属性 → 把「路径」改成自己的安装位置，例如：

```
C:\Program Files\MVTec\HALCON-24.05-Progress\bin\dotnet35\halcondotnet.dll
```

七个工程各改一次。

### 3. 确认平台目标为 x64

`Debug|AnyCPU` 已配置为 `x64`。注意：bister、BXS、DLB、PCB、CarSB 五个工程的 `Release|AnyCPU` 仍是 `AnyCPU`，切到 Release 前请先改成本工程的 `x64`（详见 `待完善清单.md` 的 B-1 / X-3 / D-3 / P-5）。

### 4. 准备外部数据文件

以下文件不随仓库提交（体积、版权、样本隐私），需要自己提供：

| 文件 | 用于 | 放置位置 | 来源 |
| --- | --- | --- | --- |
| `blister_reference.png` | bister、bisterLX 的基准标准图 | 与被检图**同一目录** | 自备一张合格的泡罩板标准图 |
| `charact.omc` | CarSB 的 OCR 分类器 | 与 exe 同目录（`bin\Debug\`） | HALCON 安装目录的 `ocr` 文件夹内同类 MLP 分类器，或用自己样本训练 |
| `Model\DLB.shm` | PCB 的形状模板 | exe 同目录下的 `Model\` 子目录 | 按 `WinFrm-Ha-PCB\Form1.cs` 中注释掉的建模板代码生成后 `write_shape_model` 存盘 |

## 各工程算法流程

### 胶囊泡罩检测（bister / bisterLX）

1. 读标准图，求基准位姿（中心行列 + 朝向角）；
2. 按基准位姿生成 5 行 × 3 列共 15 个药仓矩形（行距 70、列距 150、半长 64、半宽 30），`union1` 合成 ROI；
3. 被检图阈值分割 → 连通域 → 面积筛选 → 凸包 → 求位姿 → 仿射变换对齐到基准；
4. ROI 内裁图 → 拆通道 → 蓝通道可变阈值 → 闭运算 → 填孔 → 面积筛选 → 开运算分离粘连 → 凸包；
5. 逐个药仓与药片求交，按交集面积与最暗灰度判误装，交集为空判漏装；
6. 统计个数，窗口显示 OK / Not OK，结论写入日志。

### 保险丝颜色识别（BXS）

拆 R/G/B → 转 HSV → 饱和度阈值得彩色掩膜 → 把色调通道裁剪到掩膜内 → 五类颜色循环（色调阈值 → 连通域 → 填孔 → 面积筛选 → 中心写标注 → 汇总数量）。

### 动态阈值（DLB）

灰度开运算抹掉亮斑、灰度闭运算抹掉暗斑 → `dyn_threshold(..., 75, 'not_equal')` 取出两图差异大的像素 → 红色显示。全工程只有四个算子，用来理解"局部阈值 vs 全局阈值"。

### PCB 针脚检测（PCB）

读形状模板 → `find_shape_model` 全角度搜索得定位点 → 以定位点上下各偏移 100 像素生成两条旋转矩形 ROI → 各 ROI 内阈值 + 连通域 + 面积筛选 → 上下各 14 个判 OK。

### 车牌识别（CarSB）

估计文本行方向并反向旋转 → 增强 + 中值滤波 → 拆通道 → 转 HSV → 饱和度自动阈值 → 面积/矩形度初筛 → 膨胀填孔 → 转旋转矩形 → 按长宽比 2.8~4.3 挑出车牌 → 内缩排除边框 → 字符自动阈值与筛选 → 膨胀合并求交 → 按行排序 → MLP 分类器逐字识别。

该工程经过一次结构重构：字段从 20 个精简到 1 个，检测流程拆成 8 个步骤方法，所有中间对象登记到临时表后由 `finally` 统一释放（详见 `待完善清单.md` 第七节）。

## 目录结构

```
WinFrm-Ha-bister.sln              解决方案（7 个工程，其中 6 个可运行）
LICENSE                           MIT
README.md
项目分类说明.md                    六个工程的分类、算子链对比、共性问题
待完善清单.md                      五个工程的待完善项与建议改法
WinFrm-Ha-bister/                 胶囊泡罩检测·标杆版
  Form1.cs                        主逻辑（字段化 + 统一释放 + 日志）
  HalconAPI.cs                    HDevelop 导出的 disp_message 封装
  胶囊检测.cs                      HDevelop 导出过程（参考副本，工程内未调用）
WinFrm-Ha-bisterLX/               胶囊泡罩检测·独立实现版
WinFrm-ha-BXS/                    保险丝颜色识别
  color_fuses.cs                  HDevelop 导出原例程（参考副本，未调用）
WinFrm-Ha-DLB/                    灰度形态学 + 动态阈值
WinFrm-Ha-PCB/                    PCB 针脚检测
WinFrm-Ha-CarSB/                  车牌识别
WinFrm-Ha-YW/                     在建：窗体骨架（工程名 WinFrm-Ha-YWJC，算法待实现）
```

每个工程内部的 `Form1.Designer.cs`、`Form1.resx`、`Program.cs`、`Properties/` 均为 VS 自动生成文件。

## 配套文档

- **`项目分类说明.md`**：六个工程按任务、算法手段、编程接口、完备度、学习阶段五种维度的分类；算子链横向对比表；工程要素对比表；参数硬编码清单；五条待核实的逻辑点。
- **`待完善清单.md`**：五个工程共 40 余条待完善项，每条含「问题 / 影响 / 建议改法 / 优先级」，供按需取舍。

## 已知限制

1. **Release 配置**：五个工程的 `Release|AnyCPU` 仍为 `AnyCPU`，Release 生成会得到 32 位进程并崩溃，请先改 x64；
2. **窗口中文**：HALCON 绘图窗口默认字体不含中文字形，直接写中文会显示为方块，因此窗口内文字统一用英文，中文结论写入 WinForms 日志控件；
3. **参数硬编码**：所有阈值、面积区间、模板阵列间距都是按当前样本与相机分辨率试出来的实验值，换光源、镜头、拍摄距离后必须重测；
4. **部分工程未做资源释放**：BXS、DLB、PCB 的中间对象释放不完整，连续检测时句柄会增长，见 `待完善清单.md`；
5. **判定逻辑待核实**：泡罩检测里"误装"的灰度判据方向与注释描述相反，需用实测样本确认后再改（见 `项目分类说明.md` 5.4）。

## 免责声明

- 各工程的算法思路参考 MVTec HALCON 官方 HDevelop 例程（如 `color_fuses.hdev`、泡罩检测例程等），C# 代码为本人改写与注释，仅供学习交流；
- 仓库内的 `胶囊检测.cs`、`color_fuses.cs`、`HalconAPI.cs` 由 HDevelop 自动导出，生成工具与原始例程版权归 MVTec Software GmbH 所有，此处仅作对照参考，不含任何商业用途；
- `HALCON` 为 MVTec Software GmbH 的注册商标，本项目与 MVTec 无隶属关系；
- 生产环境使用前请自行完成样本验证与参数标定，作者不对检测结果负责。

## 许可证

[MIT](LICENSE)
