# 3D 视觉模块说明

`VirtualPathVision.Vision3D` 是无 WPF / OpenCV 依赖的纯 C# 3D 视觉算法库，桌面端的 **3D** 面板（`Views/Vision3DPanel.xaml`）和交互式点云视图（`Views/Controls/PointCloudView.cs`）在其上提供完整的可视化与交互流程。

## 功能对照

| 主题 | 实现 |
|------|------|
| 3D 视觉概述 | 深度图、点云、相机内参、点云中心/包围盒、深度到点云投影 |
| 点云应用与相机成像 | 针孔相机模型：`CameraIntrinsics.Unproject` / `Project`，深度比例换算 |
| 3D 显示与交互 | `PointCloudView` 软件渲染：按高度/点云颜色着色，左键旋转、滚轮缩放、右键平移、双击复位，底部坐标轴和提示 |
| 局部点云提取 | `PointCloudSegmentation.CropBox`、`CropBoxByPose`、`CropSphere`、`CropDepthRange`、`MaskByDepthRange` |
| 深度图转 3D 模型 | `DepthProcessing.ToPointCloud`；16-bit/8-bit/32-bit 浮点灰度 PNG/TIFF/BMP 加载（8-bit 彩色图回退为亮度） |
| 滤波、降采样、连通 | `Downsampling.VoxelGrid`、`OutlierRemoval.Statistical`、`OutlierRemoval.Radius`、`Clustering.Euclidean`、`DepthProcessing.MedianFilter` |
| 平面拟合 | `PlaneFitting.FitLeastSquares`、`FitRansac`、`SegmentPlanes`、`Split` |
| 配准 | `PointCloudRegistration.AlignByPrincipalAxes`（主成分粗配准）、`Icp`（最近邻 + Horn 闭式刚体解 + 迭代精化） |
| 三角化 | `Triangulation.FromDepthFrame`（有组织深度图网格三角化）、`TriangulateDelaunay`（投影到最佳拟合平面的 Delaunay 三角化） |
| 3D 表面匹配 | `SurfaceModel.Create`、`SurfaceMatching.FindMatches`：局部几何特征描述子 + 互近邻匹配 + RANSAC 对应点投票 + ICP 精化，返回 6DoF 位姿、得分、内点与 RMSE |

## 桌面端使用

左侧栏点击 **3D** 进入面板。

1. **加载数据**：点击“示例场景”生成 192×144 的合成深度图（地面 + 三个高度不同的工件），或点击“加载深度图...”选择深度图片。图片像素值乘以“深度比例”得到毫米深度；`fx/fy/cx/cy` 为相机内参，加载图片时会自动把主点设为图像中心。点击“深度图转点云”按当前参数重新生成点云。
2. **可视化交互**：左键拖动旋转，滚轮缩放，右键拖动平移，双击复位。颜色默认按高度渐变；聚类后按簇着色。
3. **局部提取**：ROI 包围盒的 X/Y/Z 最小/最大值默认填入当前点云包围盒，修改后点击“提取 ROI 包围盒”裁剪点云。
4. **滤波/降采样/连通**：
   - “体素降采样”按体素质心合并点；
   - “统计滤波去离群点”按 K 邻域平均距离的均值 + 标准差倍数剔除离群点；
   - “欧氏聚类（连通分量）”用距离阈值 `eps` 和最小点数把点云分成多个连通簇并着色；
   - “深度图中值滤波”对当前深度图做 3×3 中值滤波后重新生成点云。
5. **平面拟合**：设置内点阈值和迭代次数，点击“RANSAC 拟合平面”输出法向、平面偏移 `d`、内点比例和 RMSE；“移除主平面”保留非平面点。
6. **配准**：先在参考点云上点击“保存当前点云为参考”；再加载/生成待配准点云，点击“当前点云配准到参考”。流程为主成分粗配准 + ICP 精配准，输出重合率、内点数、RMSE 与平移量。
7. **三角化**：设置最大边长后点击“三角化（Delaunay）”。点数超过 1400 时会自动体素降采样以控制 Delaunay 复杂度，网格以叠加线框显示在点云视图上。
8. **3D 表面匹配**：
   - 手工流程：在目标工件点云上点击“从当前点云创建表面模型”，加载包含该工件（可含背景）的场景点云，再点击“在当前点云中匹配模型”；匹配到的模型会以绿色叠加显示。
   - 演示流程：点击“运行表面匹配演示”，自动生成阶梯形模型、施加已知旋转平移并加入噪声和杂点，匹配结果会与真值比较误差。
9. 所有步骤的结果都会追加到面板底部的 **输出** 文本框，同时写入应用日志（`3D: ...`）。

## 算法约定

- 点云坐标单位为毫米（mm），深度图存储为毫米，或通过“深度比例”换算。
- 相机内参：`u = fx * X / Z + cx`，`v = fy * Y / Z + cy`；反投影 `X = (u - cx) * Z / fx`，`Y = (v - cy) * Z / fy`。
- 深度值 `<= 0`、`NaN`、`Infinity` 视为无效像素。
- 刚体变换使用 `System.Numerics.Matrix4x4`（行向量约定，`Compose(first, second)` 表示先应用 `first` 再应用 `second`）。
- 表面匹配参数默认值：采样体素 4 mm、特征半径 18 mm、最多 30 邻域、RANSAC 3000 次、内点阈值 3 mm、最低得分 0.25；可在 `SurfaceModelOptions` 中修改。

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

var mesh = Triangulation.TriangulateDelaunay(clean, maxEdgeLength: 30f);

var surface = SurfaceModel.Create(clean, new SurfaceModelOptions());
var matches = SurfaceMatching.FindMatches(surface, sceneCloud);
if (matches.Count > 0)
{
    Matrix4x4 pose = matches[0].Pose; // model -> scene
    float score = matches[0].Score;
}
```

## 测试

`VirtualPathVision.Tests/Vision3DTests.cs` 覆盖针孔反投影、深度中值滤波、ROI 裁剪（含局部坐标系）、体素降采样、统计/半径离群点滤波、连通域聚类、RANSAC 平面拟合、Horn 刚体求解、ICP、主成分粗配准 + ICP、有组织深度三角化、Delaunay 三角化、法向估计、3D 表面匹配定位精度以及完整示例场景聚类。

```powershell
dotnet run --project VirtualPathVision.Tests/VirtualPathVision.Tests.csproj
```

## 已知限制

- Delaunay 三角化先投影到主平面，适合单层表面；对多层、自遮挡或封闭体积点云应优先使用深度图的组织化三角化或先按聚类拆分。
- 表面匹配依赖目标表面具有可区分几何结构；纯平面或高度对称目标可能产生多个等价解或无法匹配。
- 深度图加载的本征参数需用户按相机标定结果填写；未做镜头畸变自动校正，强畸变镜头应先在外部去畸变。
- 表面匹配为单机 CPU 实现，处理器资源有限时大分辨率场景可先做 ROI 裁剪和体素降采样。
