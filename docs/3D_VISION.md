# 3D 视觉模块说明

`VirtualPathVision.Vision3D` 是无 WPF / OpenCV 依赖的纯 C# 3D 视觉算法库，桌面端的 **3D** 面板（`Views/Vision3DPanel.xaml`）和交互式点云视图（`Views/Controls/PointCloudView.cs`）在其上提供完整的可视化与交互流程，并可与 `Virtual-Path-Core` 的虚拟深度相机联动。

## 功能对照

| 主题 | 实现 |
|------|------|
| 3D 视觉概述 | 深度图、点云、相机内参、包围盒、点云中心、深度到点云投影 |
| 相机成像与畸变 | 针孔模型 `CameraIntrinsics.Unproject` / `Project`；Brown-Conrady 径向/切向畸变 `k1,k2,p1,p2` 的投影与迭代反畸变；深度比例换算 |
| 与 Core 联动 | 读取 Core 的 `/cam1/depth`（16-bit PNG 毫米）、`/cam1/rgb`（JPEG 彩色）、`/cam1/intrinsics`（JSON），支持单帧获取与约 1 fps 实时刷新；本地也可加载深度图、彩色图、PLY/PCD 点云及 OBJ/STL 网格 |
| 3D 显示与交互 | `PointCloudView` 软件渲染：高度/点云颜色/单色三种着色模式，左键旋转、滚轮缩放、右键平移、双击复位；单击拾取最近点并输出坐标；坐标轴、拾取标记与提示 |
| 局部点云提取 | ROI 包围盒、局部位姿包围盒、球体 ROI、Z/深度范围提取；对应 `CropBox`、`CropBoxByPose`、`CropSphere`、`CropDepthRange`、`MaskByDepthRange` |
| 深度图转 3D 模型 | `DepthProcessing.ToPointCloud`，可将 RGB 颜色附加到点云；支持 Gray16/Gray8/Gray32Float 及彩色图回退亮度 |
| 滤波、降采样、连通 | 深度图中值/双边滤波、体素降采样、统计离群点滤波、半径滤波、欧氏连通域聚类；聚类后可选择单个簇继续处理 |
| 平面拟合 | 最小二乘、RANSAC、多平面分割（最多 3 个，可调）、点到平面距离统计（min/max/meanAbs/RMS/maxAbs）、由平面法向建立平面坐标系位姿（`CreatePlanePose`） |
| 配准 | PCA 主成分粗配准、基于 3D 表面描述子的特征粗配准（`AlignByFeatures`）、点到点 ICP、点到面 ICP（`UsePointToPlane`）、多视角逐帧配准与融合（`RegisterMultiView`） |
| 三角化与网格 | 有组织深度图三角化、平面投影 Delaunay 三角化、Surface Nets 隐式曲面重建（近似水密网格，法向朝向质心外侧）；Laplacian 平滑、边界孔洞填补、顶点法向计算 |
| 数据导入与导出 | 点云：PLY 读取（ASCII / 二进制小端 / 二进制大端，支持 x/y/z、rgb(a)、法向）与导出（ASCII，可带颜色）；PCD 读取（`DATA ascii` / `DATA binary` 小端，支持 `x y z rgb` 或分离 `r g b`）与导出（ASCII，带 packed rgb）。网格：OBJ 读取（多边形扇形三角化、`v/vt/vn` 索引与负索引）与导出；STL 读取（ASCII / 二进制，顶点去重）与二进制导出；`MeshIo.ToPointCloud` 由网格顶点生成点云。相机标定：导出 OpenCV `FileStorage` YAML 与 ROS `sensor_msgs/CameraInfo` YAML（含畸变系数与投影矩阵） |
| 3D 表面匹配 | 局部几何特征描述子 + 互近邻匹配 + RANSAC 对应点投票 + ICP 精化；支持参数面板、表面模型二进制存取（`.sm3d`）、多模板库与最佳模板匹配；返回 6DoF 位姿、得分、内点与 RMSE |
| 性能/体验 | Core 获取、点云匹配、表面模型创建、三角化、隐式重建、多视角配准等耗时操作在后台线程运行；按钮在执行期间禁用，状态栏提示进度 |

## 桌面端使用

左侧栏点击 **3D** 进入面板。

1. **加载数据**
   - **示例场景**：生成 192×144 合成深度图（地面 + 三个高度不同的工件）。
   - **加载深度图...**：选择深度图片。像素值乘以“深度比例”得到毫米深度；`fx/fy/cx/cy` 为相机内参，加载图片时主点自动设为图像中心。
   - **虚拟相机会话**：先启动 Virtual-Path-Core 的虚拟相机服务（见下节），在“Virtual-Path-Core 服务地址”填 `http://127.0.0.1:8080`，点击 **从 Core 获取深度帧** 一次读取深度/彩色/内参；勾选 **Core 实时刷新** 约每 0.9 秒刷新一次。
   - **加载彩色图...**：为已有深度图附加 RGB 颜色（分辨率不同时最近邻重采样到深度图尺寸）。着色方式下拉框可选 按高度 / 点云颜色 / 单色。
   - **加载 Vision 包...**：直接选择 `Virtual-Path-Core` 导出的 Vision 数据包目录，自动读取 `depth.png`、`rgb.png`、`intrinsics.json` 并显示 `instances.json` 中的标注对象数量与名称。
   - **导入点云 / 网格...**：打开 `PLY` / `PCD` 点云或 `OBJ` / `STL` 网格文件；网格会以其顶点生成点云并同时在视图中显示网格，随后可继续做 ROI、滤波、配准与表面匹配。导入后自动回填 ROI 范围。
   - 畸变输入 `k1,k2,p1,p2` 默认 0；非零时在深度图转点云/反投影时进行畸变校正。
2. **可视化交互**：左键拖动旋转，滚轮缩放，右键拖动平移，双击复位，单击点云/叠加模型拾取最近点，坐标输出到“输出”文本框。
3. **局部提取**：ROI 包围盒的 X/Y/Z 范围默认填入当前点云包围盒；可点“提取 ROI 包围盒”、“提取球体 ROI”（球心 + 半径）、“按 Z 范围提取”、“按局部 ROI 位姿提取”（平移 tx/ty/tz + 欧拉角 rx/ry/rz 度）。
4. **滤波/降采样/连通**
   - 体素降采样按体素质心合并点；
   - 统计滤波（K 邻域平均距离的均值 + 标准差倍数）与半径滤波（半径 + 最少邻点数）；
   - 深度图中值滤波 / 双边滤波后重新生成点云；
   - 欧氏聚类（连通分量）按 `eps` 与最小点数分成多个着色簇；聚类下拉框选择一个簇，点击“使用选中簇”把当前点云切换为该簇。
5. **平面拟合**：RANSAC 拟合输出法向、偏移 `d`、内点比例、RMSE；“移除主平面”保留非平面点；“多平面分割”最多分割 3 个平面并逐个报告；“距离统计与平面坐标系”输出点到平面距离统计与平面位姿。
6. **配准**：保存参考点云后，将当前点云主成分粗配准 + ICP 精配准到参考，输出重合率、内点数、RMSE 与平移量；“运行多视角配准演示”将 3 个视角点云配准并融合为一个点云。
7. **三角化与网格**：Delaunay 三角化（点数 >1400 自动体素降采样）；“隐式曲面重建（Surface Nets）”生成近似水密网格；“网格平滑（Laplacian）”、“填补网格边界孔洞”；“导出网格”为 OBJ/STL，“导出点云”为 PLY 或 PCD。
   - **导出相机标定...**：把当前 `fx/fy/cx/cy/k1/k2/p1/p2` 导出为 OpenCV YAML（`camera_matrix` + `distortion_coefficients`）或 ROS `camera_info` YAML（`distortion_model: plumb_bob`、校正矩阵与投影矩阵）；分辨率取当前深度图宽高，未加载深度图时使用 1280×720。
8. **3D 表面匹配**：
   - 参数面板：采样体素、特征半径、内点距离、最低得分。
   - “从当前点云创建表面模型”会添加到模型库；“在当前点云中匹配模型库”搜索所有模型并返回最佳模板编号、得分、内点/RMSE，匹配到的模型以绿色叠加显示。
   - 模型库下拉框可选择模板；“保存模型.../加载模型...”存取 `.sm3d` 文件；“移除”删除选中模板。
   - “运行表面匹配演示”自动生成阶梯形模型、已知旋转平移、噪声与地面杂点并报告与真值的位姿误差。
9. 所有步骤的结果都会追加到底部 **输出** 文本框，并写入应用日志（`3D: ...`）。

## 与 Virtual-Path-Core 联动

Core 的 CameraBridge 虚拟相机在原有 `/cam1` MJPEG 流之外新增三个只读 HTTP 端点：

```powershell
# 启动 Core 虚拟相机（headless；先克隆上游仓库，CameraBridge 项目位于仓库根目录）
git clone https://github.com/Virtual-Path/virtual-path-core.git
cd virtual-path-core
dotnet run --project VirtualPathCore.CameraBridge -- --serve --port 8080
```

- `GET http://127.0.0.1:8080/cam1`：原有 MJPEG RGB 视频流
- `GET http://127.0.0.1:8080/cam1/depth`：16-bit 灰度 PNG 深度图，单位毫米（无效/背景像素为 0）
- `GET http://127.0.0.1:8080/cam1/rgb`：JPEG 彩色帧
- `GET http://127.0.0.1:8080/cam1/intrinsics`：JSON，包含 `width,height,fx,fy,cx,cy,near,far,depthUnit:"mm",depthScale` 及相机位置/朝向

Core 侧由 OpenGL 深度缓冲线性化为相机 Z 并生成 16-bit PNG；内参由相机垂直视场角和图像尺寸计算。Vision 3D 面板直接读取这些端点，因此得到的是与 Core 渲染画面像素对齐的深度图、彩色图与内参。

## 算法约定

- 点云坐标单位为毫米（mm）。
- 相机内参：`u = fx * X / Z + cx`，`v = fy * Y / Z + cy`；有径向/切向畸变时先对归一化坐标做 Brown-Conrady 畸变再乘内参。
- 深度值 `<= 0`、`NaN`、`Infinity` 视为无效像素。
- 刚体变换使用 `System.Numerics.Matrix4x4`（行向量约定，`Compose(first, second)` 表示先应用 `first` 再应用 `second`）。
- 表面匹配默认参数：采样体素 4 mm、特征半径 18 mm、最多 30 邻域、RANSAC 3000 次、内点阈值 3 mm、最低得分 0.25；可在面板修改或在 `SurfaceModelOptions` 中设置。
- 隐式 Surface Nets 重建假设法向朝向物体质心外侧，适用于封闭/近似凸的目标；开放凹面扫描建议用 Delaunay 或外部法向定向。

## 代码示例

```csharp
using VirtualPathVision.Vision3D;

var camera = new CameraIntrinsics(fx: 300, fy: 300, cx: 96, cy: 72);
var frame = new DepthFrame(width, height, depthInMillimetres);
PointCloud3D cloud = DepthProcessing.ToPointCloud(frame, camera, depthScale: 1f);

var roi = PointCloudSegmentation.CropBox(cloud, new Vector3(-60, -40, 0), new Vector3(60, 40, 700));
var down = Downsampling.VoxelGrid(roi, 4f);
var clean = OutlierRemoval.Statistical(down, k: 10, stdDevMultiplier: 1.0f);
var clusters = Clustering.Euclidean(clean, eps: 5f, minPoints: 30);

var plane = PlaneFitting.FitRansac(clusters[0], distanceThreshold: 2f, maxIterations: 800);
var stats = PlaneFitting.DistanceStatistics(clusters[0], plane.Plane);
var planePose = PlaneFitting.CreatePlanePose(plane.Plane, clusters[0].GetCentroid(), out _);

var mesh = Triangulation.TriangulateDelaunay(clean, maxEdgeLength: 30f);
var smooth = MeshProcessing.LaplacianSmooth(mesh, 2, 0.5f);
var filled = MeshProcessing.FillBoundaryHoles(smooth);
MeshIo.SaveObj(filled, "mesh.obj");
PointCloudIo.SavePcd(clean, "cloud.pcd");
PointCloud3D imported = PointCloudIo.LoadPly("scan.ply");
TriangleMesh importedMesh = MeshIo.LoadStl("fixture.stl");
CameraCalibrationIo.SaveOpenCvYaml("intrinsics.yml", camera, width: 1280, height: 720);
CameraCalibrationIo.SaveRosCameraInfoYaml("camera_info.yaml", camera, width: 1280, height: 720);

var surface = SurfaceModel.Create(clean, new SurfaceModelOptions());
surface.SaveToFile("model.sm3d");
var loaded = SurfaceModel.LoadFromFile("model.sm3d");
var matches = SurfaceMatching.FindMatches(new[] { loaded }, sceneCloud);
if (matches.Count > 0)
{
    int modelIndex = matches[0].ModelIndex;
    Matrix4x4 pose = matches[0].Match.Pose; // model -> scene
    float score = matches[0].Match.Score;
}

var multi = PointCloudRegistration.RegisterMultiView(new[] { viewA, viewB, viewC });
PointCloud3D fused = multi.FusedCloud;
```

## 测试

`VirtualPathVision.Tests/Vision3DTests.cs` 覆盖针孔反投影/畸变往返、深度颜色附加、中值/双边滤波、ROI（包围盒/局部 Pose/球体）、体素降采样、统计/半径离群点滤波、连通域聚类、RANSAC 最小二乘与多平面拟合、平面距离统计与平面坐标系、Horn 刚体求解、点到点/点到面 ICP、主成分粗配准、特征粗配准、多视角配准与融合、深度组织化三角化、Delaunay 三角化、Surface Nets 隐式重建、网格平滑/补洞/导出、PLY/OBJ/STL 导出、表面模型存取、多模板匹配以及示例场景聚类。

`VirtualPathVision.Tests/InteropTests.cs` 额外覆盖 PLY ASCII 与二进制小端往返、PCD ASCII 与二进制往返（含 packed rgb）、OBJ 保存/四边形扇形三角化、STL 二进制/ASCII 读取与保存往返，以及 OpenCV / ROS 标定 YAML 输出。

```powershell
dotnet run --project VirtualPathVision.Tests/VirtualPathVision.Tests.csproj
```

## 已知限制

- Delaunay 三角化先投影到主平面，适合单层表面；多层、自遮挡或封闭体积点云可用 Surface Nets 重建（法向需朝外近似）或深度图组织化三角化。
- 表面匹配依赖目标表面具有可区分几何结构；纯平面或高度对称目标可能产生多个等价解。
- Surface Nets 隐式重建不是严格泊松求解：对明显凹陷或无法用质心外法向描述的开放表面，网格可能不准确。
- 自动棋盘格标定向导尚未内置：相机内参可由 Core 的 `/cam1/intrinsics` 直接获取，或手工填入/在外部标定后输入；面板支持输入 `k1,k2,p1,p2` 畸变参数。
- 3D 表面匹配为 CPU 实现，处理大分辨率场景前建议先 ROI 裁剪和体素降采样。
- Vision 数据包导入仍读取 `depth.png` / `rgb.png` / `intrinsics.json` 并展示 `instances.json` 标注摘要，不会自动采用包内 `pointcloud.ply`，也不按实例自动分割点云；外部 `PLY` / `PCD` / `OBJ` / `STL` 需通过“导入点云 / 网格”手动加载。
- 数据格式限制：PLY/PCD 仅支持未压缩点云（不支持 PCD LZF 压缩）；PLY 导入可读取法向，但 PLY/PCD 导出不写回法向；OBJ/STL 导入只读取几何（不加载材质、贴图、顶点色）；标定仅支持导出，不支持导入 OpenCV/ROS YAML；尚无 glTF / ROS 2 原生消息与自动棋盘格标定。
