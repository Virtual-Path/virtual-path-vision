using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using VirtualPathVision.Vision3D;
using VirtualPathVision.Views.Controls;

namespace VirtualPathVision.Views;

public partial class Vision3DPanel : UserControl
{
    private DepthFrame? _depthFrame;
    private CameraIntrinsics _camera = new(300f, 300f, 96f, 72f);
    private float _depthScale = 1f;
    private PointCloud3D? _cloud;
    private PointCloud3D? _referenceCloud;
    private SurfaceModel? _surfaceModel;
    private PlaneFitResult? _lastPlaneFit;
    private float _lastPlaneThreshold = 2f;

    private static readonly Vector3[] ClusterPalette =
    {
        new(0.22f, 0.60f, 1.00f),
        new(1.00f, 0.58f, 0.25f),
        new(0.25f, 0.85f, 0.45f),
        new(0.90f, 0.32f, 0.42f),
        new(0.72f, 0.48f, 0.95f),
        new(0.95f, 0.85f, 0.25f),
        new(0.20f, 0.85f, 0.85f),
        new(0.95f, 0.50f, 0.80f)
    };

    public Vision3DPanel()
    {
        InitializeComponent();
        RefreshTexts();
        InfoTextBox.Text = string.Empty;
        PointCloudViewCtrl.ColorMode = PointColorMode.Height;
    }

    private static bool IsChinese =>
        TranslationService.Instance.CurrentLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public void RefreshTexts()
    {
        bool zh = IsChinese;
        TitleText.Text = zh ? "3D 视觉" : "3D Vision";
        SubtitleText.Text = zh
            ? "深度图转点云、局部提取、滤波、平面拟合、配准、三角化与 3D 表面匹配"
            : "Depth to point cloud, ROI crop, filtering, plane fitting, registration, triangulation and 3D surface matching";
        OutputTitleText.Text = zh ? "输出" : "Output";
        LoadDepthButton.Content = zh ? "加载深度图..." : "Load depth...";
        DemoSceneButton.Content = zh ? "示例场景" : "Demo scene";
        PointCloudViewCtrl.HintText = zh
            ? "左键拖动：旋转   滚轮：缩放   右键拖动：平移   双击：复位"
            : "Left drag: rotate   Wheel: zoom   Right drag: pan   Double click: reset";

        DataCardTitle.Text = zh ? "深度图与相机参数" : "Depth & Camera";
        ScaleLabel.Text = zh ? "深度比例" : "depth scale";
        ConvertDepthButton.Content = zh ? "深度图转点云" : "Convert depth to point cloud";

        RoiCardTitle.Text = zh ? "局部点云提取（ROI 包围盒）" : "Local point cloud extraction (ROI box)";
        RoiXMinLabel.Text = zh ? "X 最小" : "X min";
        RoiXMaxLabel.Text = zh ? "X 最大" : "X max";
        RoiYMinLabel.Text = zh ? "Y 最小" : "Y min";
        RoiYMaxLabel.Text = zh ? "Y 最大" : "Y max";
        RoiZMinLabel.Text = zh ? "Z 最小" : "Z min";
        RoiZMaxLabel.Text = zh ? "Z 最大" : "Z max";
        CropButton.Content = zh ? "提取 ROI 包围盒" : "Extract ROI box";

        FilterCardTitle.Text = zh ? "滤波、降采样与连通域" : "Filtering, downsampling & connected components";
        VoxelSizeLabel.Text = zh ? "体素尺寸" : "Voxel size";
        SorKLabel.Text = zh ? "SOR 邻域点数" : "SOR neighbors";
        SorSigmaLabel.Text = zh ? "SOR 标准差倍数" : "SOR sigma";
        EpsLabel.Text = zh ? "聚类半径 eps" : "Cluster eps";
        MinPointsLabel.Text = zh ? "最小点数" : "Min points";
        VoxelButton.Content = zh ? "体素降采样" : "Voxel downsample";
        SorButton.Content = zh ? "统计滤波去离群点" : "Remove outliers (statistical)";
        ClusterButton.Content = zh ? "欧氏聚类（连通分量）" : "Euclidean clustering (connected components)";
        MedianButton.Content = zh ? "深度图中值滤波" : "Median filter depth image";

        PlaneCardTitle.Text = zh ? "点云平面拟合" : "Plane fitting";
        PlaneThreshLabel.Text = zh ? "内点距离阈值" : "Inlier threshold";
        PlaneIterLabel.Text = zh ? "迭代次数" : "Iterations";
        PlaneFitButton.Content = zh ? "RANSAC 拟合平面" : "Fit plane (RANSAC)";
        PlaneRemoveButton.Content = zh ? "移除主平面" : "Remove dominant plane";

        RegCardTitle.Text = zh ? "点云配准（主成分粗配准 + ICP）" : "Registration (PCA coarse + ICP)";
        SaveRefButton.Content = zh ? "保存当前点云为参考" : "Save current cloud as reference";
        RegisterButton.Content = zh ? "当前点云配准到参考" : "Align current cloud to reference";

        MeshCardTitle.Text = zh ? "点云三角化" : "Triangulation";
        MaxEdgeLabel.Text = zh ? "最大边长（0 = 不限制）" : "Max edge (0 = off)";
        TriangulateButton.Content = zh ? "三角化（Delaunay）" : "Triangulate (Delaunay)";

        MatchCardTitle.Text = zh ? "3D 表面匹配" : "3D surface matching";
        MatchHintText.Text = zh
            ? "将当前点云创建为表面模型，再在场景点云中匹配；也可直接运行演示。"
            : "Create a surface model from the current cloud, then match it in a scene, or run the demo.";
        CreateModelButton.Content = zh ? "从当前点云创建表面模型" : "Create surface model from current cloud";
        MatchButton.Content = zh ? "在当前点云中匹配模型" : "Match model in current cloud";
        MatchDemoButton.Content = zh ? "运行表面匹配演示（模型 + 场景）" : "Run matching demo (model + scene)";
        UpdateSummary();
    }

    private static float ParseFloat(TextBox box, float fallback)
    {
        string s = (box.Text ?? string.Empty).Trim().Replace(',', '.');
        return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
    }

    private static int ParseInt(TextBox box, int fallback)
    {
        string s = (box.Text ?? string.Empty).Trim();
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
    }

    private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private void AppendInfo(string message)
    {
        if (InfoTextBox.Text.Length > 0) InfoTextBox.AppendText("\n");
        InfoTextBox.AppendText(message);
        InfoTextBox.ScrollToEnd();
        AppLogger.Instance.Info("3D: " + message);
    }

    private void UpdateSummary()
    {
        bool zh = IsChinese;
        if (_cloud == null)
        {
            SummaryText.Text = zh ? "尚未加载点云" : "No point cloud";
            return;
        }
        var bounds = _cloud.GetBounds();
        var size = bounds.Size;
        SummaryText.Text = zh
            ? $"点云点数 {_cloud.Count:N0}   尺寸 {F(size.X)} × {F(size.Y)} × {F(size.Z)} mm"
            : $"Points {_cloud.Count:N0}   Size {F(size.X)} × {F(size.Y)} × {F(size.Z)} mm";
    }

    private void FillRoiFromBounds()
    {
        if (_cloud == null || _cloud.Count == 0) return;
        var b = _cloud.GetBounds();
        RoiXMinBox.Text = F(b.Min.X); RoiXMaxBox.Text = F(b.Max.X);
        RoiYMinBox.Text = F(b.Min.Y); RoiYMaxBox.Text = F(b.Max.Y);
        RoiZMinBox.Text = F(b.Min.Z); RoiZMaxBox.Text = F(b.Max.Z);
    }

    private void SetCloud(PointCloud3D cloud, bool resetView)
    {
        _cloud = cloud;
        PointCloudViewCtrl.ColorMode = PointColorMode.Height;
        PointCloudViewCtrl.ShowMesh = false;
        PointCloudViewCtrl.Cloud = cloud;
        if (resetView) PointCloudViewCtrl.ResetView();
        UpdateSummary();
    }

    private bool EnsureCloud()
    {
        if (_cloud != null && _cloud.Count > 0) return true;
        AppendInfo(IsChinese ? "请先加载深度图或生成示例场景。" : "Load a depth image or generate the demo scene first.");
        return false;
    }

    private CameraIntrinsics ReadCamera()
    {
        _camera = new CameraIntrinsics(
            ParseFloat(FxBox, _camera.Fx),
            ParseFloat(FyBox, _camera.Fy),
            ParseFloat(CxBox, _camera.Cx),
            ParseFloat(CyBox, _camera.Cy));
        _depthScale = ParseFloat(ScaleBox, 1f);
        if (_depthScale <= 0f) _depthScale = 1f;
        return _camera;
    }

    private void ConvertDepthFrame(bool resetView)
    {
        if (_depthFrame == null)
        {
            AppendInfo(IsChinese ? "请先加载深度图或生成示例场景。" : "Load a depth image or generate the demo scene first.");
            return;
        }
        var camera = ReadCamera();
        var cloud = DepthProcessing.ToPointCloud(_depthFrame, camera, _depthScale);
        SetCloud(cloud, resetView);
        FillRoiFromBounds();
        AppendInfo(IsChinese
            ? $"深度图 {_depthFrame.Width}×{_depthFrame.Height} → 点云 {cloud.Count:N0} 点（fx={F(camera.Fx)}, fy={F(camera.Fy)}, 比例={F(_depthScale)}）"
            : $"Depth {_depthFrame.Width}×{_depthFrame.Height} → {cloud.Count:N0} points (fx={F(camera.Fx)}, fy={F(camera.Fy)}, scale={F(_depthScale)})");
    }

    private void DemoSceneButton_Click(object sender, RoutedEventArgs e)
    {
        var (frame, camera) = DemoData.CreateDemoScene();
        _depthFrame = frame;
        _camera = camera;
        _depthScale = 1f;
        FxBox.Text = F(camera.Fx);
        FyBox.Text = F(camera.Fy);
        CxBox.Text = F(camera.Cx);
        CyBox.Text = F(camera.Cy);
        ScaleBox.Text = "1";
        ConvertDepthFrame(true);
        AppendInfo(IsChinese
            ? $"已生成示例深度场景（地面平面 + 3 个工件），可继续尝试 ROI、聚类、平面拟合、三角化和表面匹配。"
            : "Demo depth scene generated (floor plane + three objects). Try ROI, clustering, plane fitting, triangulation and surface matching next.");
    }

    private void LoadDepthButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = IsChinese ? "加载深度图" : "Load depth image",
            Filter = "Depth images (*.png;*.tif;*.tiff;*.bmp)|*.png;*.tif;*.tiff;*.bmp|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var frame = LoadDepthImage(dialog.FileName);
            _depthFrame = frame;
            CxBox.Text = F(frame.Width * 0.5f);
            CyBox.Text = F(frame.Height * 0.5f);
            ConvertDepthFrame(true);
            AppendInfo(IsChinese ? $"已加载深度图：{Path.GetFileName(dialog.FileName)}" : $"Loaded depth image: {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "加载深度图失败：" : "Load depth image failed: ") + ex.Message);
            AppLogger.Instance.Error("3D depth load failed: " + ex.Message);
        }
    }

    private static DepthFrame LoadDepthImage(string path)
    {
        var decoder = BitmapDecoder.Create(new Uri(path, UriKind.Absolute),
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var source = decoder.Frames[0];
        int w = source.PixelWidth, h = source.PixelHeight;
        var data = new float[w * h];
        if (source.Format == PixelFormats.Gray16)
        {
            var pixels = new ushort[w * h];
            source.CopyPixels(pixels, w * 2, 0);
            for (int i = 0; i < pixels.Length; i++) data[i] = pixels[i];
        }
        else if (source.Format == PixelFormats.Gray8)
        {
            var pixels = new byte[w * h];
            source.CopyPixels(pixels, w, 0);
            for (int i = 0; i < pixels.Length; i++) data[i] = pixels[i];
        }
        else if (source.Format == PixelFormats.Gray32Float)
        {
            var pixels = new float[w * h];
            source.CopyPixels(pixels, w * 4, 0);
            Array.Copy(pixels, data, pixels.Length);
        }
        else
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[w * h * 4];
            converted.CopyPixels(pixels, w * 4, 0);
            for (int i = 0; i < w * h; i++)
                data[i] = 0.114f * pixels[i * 4] + 0.587f * pixels[i * 4 + 1] + 0.299f * pixels[i * 4 + 2];
        }
        return new DepthFrame(w, h, data);
    }

    private void ConvertDepthButton_Click(object sender, RoutedEventArgs e) => ConvertDepthFrame(false);

    private void CropButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        var min = new Vector3(ParseFloat(RoiXMinBox, -1000f), ParseFloat(RoiYMinBox, -1000f), ParseFloat(RoiZMinBox, -1000f));
        var max = new Vector3(ParseFloat(RoiXMaxBox, 1000f), ParseFloat(RoiYMaxBox, 1000f), ParseFloat(RoiZMaxBox, 1000f));
        int before = _cloud!.Count;
        var cropped = PointCloudSegmentation.CropBox(_cloud, min, max);
        SetCloud(cropped, false);
        AppendInfo(IsChinese
            ? $"ROI 提取：{cropped.Count:N0} / {before:N0} 点"
            : $"ROI crop: {cropped.Count:N0} / {before:N0} points kept");
    }

    private void VoxelButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        float voxel = Math.Clamp(ParseFloat(VoxelSizeBox, 4f), 0.01f, 1000f);
        int before = _cloud!.Count;
        var down = Downsampling.VoxelGrid(_cloud, voxel);
        SetCloud(down, false);
        AppendInfo(IsChinese
            ? $"体素降采样（尺寸 {F(voxel)}）：{before:N0} → {down.Count:N0} 点"
            : $"Voxel downsample (size {F(voxel)}): {before:N0} → {down.Count:N0} points");
    }

    private void SorButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        int k = Math.Clamp(ParseInt(SorKBox, 10), 2, 200);
        float sigma = Math.Clamp(ParseFloat(SorSigmaBox, 1f), 0.1f, 10f);
        int before = _cloud!.Count;
        var filtered = OutlierRemoval.Statistical(_cloud, k, sigma);
        SetCloud(filtered, false);
        AppendInfo(IsChinese
            ? $"统计滤波（k={k}, σ={F(sigma)}）：{before:N0} → {filtered.Count:N0} 点"
            : $"Statistical outlier removal (k={k}, sigma={F(sigma)}): {before:N0} → {filtered.Count:N0} points");
    }

    private void ClusterButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        float eps = Math.Clamp(ParseFloat(EpsBox, 5f), 0.01f, 1e6f);
        int minPts = Math.Clamp(ParseInt(MinPointsBox, 30), 1, 1_000_000);
        int before = _cloud!.Count;
        var clusters = Clustering.Euclidean(_cloud, eps, minPts);
        if (clusters.Count == 0)
        {
            AppendInfo(IsChinese
                ? $"连通域聚类（eps={F(eps)}, 最小点数={minPts}）：未得到有效簇"
                : $"Connected components (eps={F(eps)}, min points={minPts}): no cluster found");
            return;
        }
        var merged = new PointCloud3D();
        merged.Colors = new List<Vector3>();
        for (int c = 0; c < clusters.Count; c++)
        {
            var color = ClusterPalette[c % ClusterPalette.Length];
            foreach (var p in clusters[c].Points)
            {
                merged.Points.Add(p);
                merged.Colors.Add(color);
            }
        }
        SetCloud(merged, false);
        PointCloudViewCtrl.ColorMode = PointColorMode.CloudColors;
        var sizes = new List<string>();
        int top = Math.Min(5, clusters.Count);
        for (int i = 0; i < top; i++) sizes.Add(clusters[i].Count.ToString("N0", CultureInfo.InvariantCulture));
        AppendInfo(IsChinese
            ? $"连通域聚类（eps={F(eps)}, 最小点数={minPts}）：{clusters.Count} 个簇，输入 {before:N0} 点；前几个簇大小：{string.Join(", ", sizes)}"
            : $"Connected components (eps={F(eps)}, min points={minPts}): {clusters.Count} clusters from {before:N0} points; largest sizes: {string.Join(", ", sizes)}");
    }

    private void MedianButton_Click(object sender, RoutedEventArgs e)
    {
        if (_depthFrame == null)
        {
            AppendInfo(IsChinese ? "请先加载深度图或生成示例场景。" : "Load a depth image or generate the demo scene first.");
            return;
        }
        var camera = ReadCamera();
        _depthFrame = DepthProcessing.MedianFilter(_depthFrame, 1);
        var cloud = DepthProcessing.ToPointCloud(_depthFrame, camera, _depthScale);
        SetCloud(cloud, false);
        AppendInfo(IsChinese ? $"深度图中值滤波（3×3）→ {cloud.Count:N0} 点" : $"Median depth filter (3x3) → {cloud.Count:N0} points");
    }

    private void PlaneFitButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        float threshold = Math.Clamp(ParseFloat(PlaneThreshBox, 2f), 0.001f, 10000f);
        int iterations = Math.Clamp(ParseInt(PlaneIterBox, 800), 10, 200000);
        var fit = PlaneFitting.FitRansac(_cloud!, threshold, iterations, 3);
        _lastPlaneFit = fit;
        _lastPlaneThreshold = threshold;
        var n = fit.Plane.Normal;
        AppendInfo(IsChinese
            ? $"平面拟合：法向 ({F(n.X)}, {F(n.Y)}, {F(n.Z)})，d={F(fit.Plane.D)}，内点 {fit.InlierCount:N0}/{_cloud!.Count:N0}（{fit.InlierRatio:P1}），RMSE={F(fit.Rmse)}"
            : $"Plane fit: normal ({F(n.X)}, {F(n.Y)}, {F(n.Z)}), d={F(fit.Plane.D)}, inliers {fit.InlierCount:N0}/{_cloud!.Count:N0} ({fit.InlierRatio:P1}), RMSE={F(fit.Rmse)}");
    }

    private void PlaneRemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        float threshold = Math.Clamp(ParseFloat(PlaneThreshBox, 2f), 0.001f, 10000f);
        var fit = _lastPlaneFit;
        if (fit == null || MathF.Abs(_lastPlaneThreshold - threshold) > 1e-6f)
        {
            int iterations = Math.Clamp(ParseInt(PlaneIterBox, 800), 10, 200000);
            fit = PlaneFitting.FitRansac(_cloud!, threshold, iterations, 3);
            _lastPlaneFit = fit;
            _lastPlaneThreshold = threshold;
        }
        int before = _cloud!.Count;
        var (_, outliers) = PlaneFitting.Split(_cloud, fit.Plane, threshold);
        SetCloud(outliers, false);
        AppendInfo(IsChinese
            ? $"已移除主平面内点：{before:N0} → {outliers.Count:N0} 点"
            : $"Dominant plane removed: {before:N0} → {outliers.Count:N0} points");
    }

    private void SaveRefButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        _referenceCloud = _cloud!.Clone();
        AppendInfo(IsChinese
            ? $"参考点云已保存：{_referenceCloud.Count:N0} 点"
            : $"Reference cloud saved: {_referenceCloud.Count:N0} points");
    }

    private void RegisterButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        if (_referenceCloud == null)
        {
            AppendInfo(IsChinese ? "请先保存参考点云。" : "Save a reference cloud first.");
            return;
        }
        var size = _referenceCloud.GetBounds().Size;
        float diag = Math.Max(1f, size.Length());
        var coarse = PointCloudRegistration.AlignByPrincipalAxes(_cloud!, _referenceCloud,
            Math.Clamp(diag * 0.02f, 0.5f, 10f));
        var options = new IcpOptions
        {
            MaxIterations = 80,
            MaxCorrespondenceDistance = Math.Clamp(diag * 0.08f, 1f, 30f),
            ConvergenceDelta = 1e-4f
        };
        var result = PointCloudRegistration.Icp(_cloud!, _referenceCloud, options, coarse);
        var aligned = _cloud!.Transform(result.Transform);
        SetCloud(aligned, false);
        var p = new Vector3(result.Transform.M41, result.Transform.M42, result.Transform.M43);
        AppendInfo(IsChinese
            ? $"点云配准：重合率 {result.Fitness:P1}，内点 {result.Inliers:N0}，RMSE {F(result.Rmse)}，平移 ({F(p.X)}, {F(p.Y)}, {F(p.Z)})"
            : $"Registration: fitness {result.Fitness:P1}, inliers {result.Inliers:N0}, RMSE {F(result.Rmse)}, translation ({F(p.X)}, {F(p.Y)}, {F(p.Z)})");
    }

    private void TriangulateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        float maxEdge = ParseFloat(MaxEdgeBox, 0f);
        float maxEdgeArg = maxEdge > 0f ? maxEdge : float.PositiveInfinity;
        var original = _cloud!;
        var work = original;
        float voxel = 0f;
        if (work.Count > 1400)
        {
            float diag = Math.Max(1f, work.GetBounds().Size.Length());
            voxel = Math.Max(diag / 80f, 0.01f);
            for (int guard = 0; guard < 12 && work.Count > 1400; guard++)
            {
                work = Downsampling.VoxelGrid(original, voxel);
                if (work.Count > 1400) voxel *= 1.25f;
            }
        }
        var mesh = Triangulation.TriangulateDelaunay(work, maxEdgeArg);
        PointCloudViewCtrl.Mesh = mesh;
        PointCloudViewCtrl.ShowMesh = true;
        string note = work.Count != original.Count
            ? (IsChinese ? $"（计算前体素降采样 {original.Count:N0} → {work.Count:N0} 点，体素 {F(voxel)}）" : $" (auto voxel {F(voxel)} for Delaunay: {original.Count:N0} → {work.Count:N0} points)")
            : string.Empty;
        AppendInfo(IsChinese
            ? $"三角化：{mesh.TriangleCount:N0} 个三角形，表面积 {mesh.SurfaceArea():F2} mm²{note}"
            : $"Triangulation: {mesh.TriangleCount:N0} triangles, area {mesh.SurfaceArea():F2} mm²{note}");
    }

    private void CreateModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        try
        {
            _surfaceModel = SurfaceModel.Create(_cloud!, new SurfaceModelOptions());
            MatchStatusText.Text = IsChinese
                ? $"模型已创建：采样点 {_surfaceModel.SampledPointCount:N0}，关键点 {_surfaceModel.KeyPointCount:N0}"
                : $"Model ready: {_surfaceModel.SampledPointCount:N0} sampled points, {_surfaceModel.KeyPointCount:N0} key points";
            AppendInfo(MatchStatusText.Text);
        }
        catch (Exception ex)
        {
            _surfaceModel = null;
            MatchStatusText.Text = ex.Message;
            AppendInfo((IsChinese ? "创建表面模型失败：" : "Create surface model failed: ") + ex.Message);
            AppLogger.Instance.Error("3D surface model creation failed: " + ex.Message);
        }
    }

    private void MatchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_surfaceModel == null)
        {
            AppendInfo(IsChinese ? "请先创建表面模型。" : "Create a surface model first.");
            return;
        }
        if (!EnsureCloud()) return;
        PointCloudViewCtrl.ColorMode = PointColorMode.Height;
        var matches = SurfaceMatching.FindMatches(_surfaceModel, _cloud!);
        if (matches.Count == 0)
        {
            PointCloudViewCtrl.Overlay = null;
            MatchStatusText.Text = IsChinese ? "未找到匹配。" : "No match found.";
            AppendInfo(MatchStatusText.Text);
            return;
        }
        var best = matches[0];
        var overlayPoints = new List<Vector3>(_surfaceModel.SampledPoints.Length);
        foreach (var p in _surfaceModel.SampledPoints)
            overlayPoints.Add(Vector3.Transform(p, best.Pose));
        PointCloudViewCtrl.Overlay = new PointCloud3D(overlayPoints);
        MatchStatusText.Text = IsChinese
            ? $"匹配成功：得分 {best.Score:P1}（内点 {best.Inliers:N0}/{best.ModelPoints:N0}），RMSE {F(best.Rmse)} mm"
            : $"Match found: score {best.Score:P1} (inliers {best.Inliers:N0}/{best.ModelPoints:N0}), RMSE {F(best.Rmse)} mm";
        AppendInfo(MatchStatusText.Text);
    }

    private void MatchDemoButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var modelCloud = DemoData.CreateSteppedModel();
            var truePose = Rigid3D.FromEulerDegrees(15f, 30f, -10f, new Vector3(20f, -10f, 25f));
            var scene = modelCloud.Transform(truePose);
            var rng = new Random(11);
            for (int i = 0; i < scene.Count; i++)
            {
                var p = scene.Points[i];
                p += new Vector3((float)(rng.NextDouble() - 0.5), (float)(rng.NextDouble() - 0.5),
                    (float)(rng.NextDouble() - 0.5)) * 0.6f;
                scene.Points[i] = p;
            }
            for (int y = -50; y <= 50; y += 10)
                for (int x = -80; x <= 80; x += 10)
                    scene.Points.Add(new Vector3(x, y, 5f));

            _surfaceModel = SurfaceModel.Create(modelCloud, new SurfaceModelOptions());
            SetCloud(scene, true);
            FillRoiFromBounds();
            AppendInfo(IsChinese
                ? $"表面匹配演示：模型 {_surfaceModel.SampledPointCount:N0} 采样点，场景 {scene.Count:N0} 点（含噪声地面）。"
                : $"Surface matching demo: model {_surfaceModel.SampledPointCount:N0} sampled points, scene {scene.Count:N0} points with noisy floor.");
            var matches = SurfaceMatching.FindMatches(_surfaceModel, scene);
            if (matches.Count == 0)
            {
                MatchStatusText.Text = IsChinese ? "演示未找到匹配。" : "Demo: no match found.";
                AppendInfo(MatchStatusText.Text);
                return;
            }
            var best = matches[0];
            var overlayPoints = new List<Vector3>(_surfaceModel.SampledPoints.Length);
            foreach (var p in _surfaceModel.SampledPoints)
                overlayPoints.Add(Vector3.Transform(p, best.Pose));
            PointCloudViewCtrl.Overlay = new PointCloud3D(overlayPoints);
            var expectedCentroid = Vector3.Transform(modelCloud.GetCentroid(), truePose);
            var foundCentroid = Vector3.Transform(modelCloud.GetCentroid(), best.Pose);
            float centroidErr = Vector3.Distance(expectedCentroid, foundCentroid);
            float angleErr = Rigid3D.RotationAngleDegrees(Matrix4x4.Multiply(best.Pose, Rigid3D.Invert(truePose)));
            var t = new Vector3(best.Pose.M41, best.Pose.M42, best.Pose.M43);
            MatchStatusText.Text = IsChinese
                ? $"演示匹配成功：得分 {best.Score:P1}，RMSE {F(best.Rmse)} mm，位姿平移 ({F(t.X)}, {F(t.Y)}, {F(t.Z)})，与真值偏差 {F(centroidErr)} mm / {F(angleErr)}°"
                : $"Demo match: score {best.Score:P1}, RMSE {F(best.Rmse)} mm, translation ({F(t.X)}, {F(t.Y)}, {F(t.Z)}), error vs truth {F(centroidErr)} mm / {F(angleErr)} deg";
            AppendInfo(MatchStatusText.Text);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "匹配演示失败：" : "Matching demo failed: ") + ex.Message);
            AppLogger.Instance.Error("3D matching demo failed: " + ex.Message);
        }
    }
}
