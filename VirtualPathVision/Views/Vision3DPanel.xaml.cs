using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VirtualPathVision.Vision3D;
using VirtualPathVision.Views.Controls;

namespace VirtualPathVision.Views;

public partial class Vision3DPanel : UserControl
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private DepthFrame? _depthFrame;
    private ColorFrame? _colorFrame;
    private CameraIntrinsics _camera = new(300f, 300f, 96f, 72f);
    private float _depthScale = 1f;
    private PointCloud3D? _cloud;
    private PointCloud3D? _referenceCloud;
    private readonly List<SurfaceModel> _surfaceModels = new();
    private SurfaceModel? _surfaceModel;
    private List<PointCloud3D> _lastClusters = new();
    private bool _suppressComboEvents;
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
        PointCloudViewCtrl.PointPicked += OnPointPicked;
        _suppressComboEvents = false;
    }

    private void OnPointPicked(Vector3 p)
    {
        AppendInfo(IsChinese
            ? $"拾取点：({F(p.X)}, {F(p.Y)}, {F(p.Z)})"
            : $"Picked point: ({F(p.X)}, {F(p.Y)}, {F(p.Z)})");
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
        RefreshExtraTexts(zh);
        UpdateSummary();
    }

    private void RefreshExtraTexts(bool zh)
    {
        K1Label.Text = "k1"; K2Label.Text = "k2"; P1Label.Text = "p1"; P2Label.Text = "p2";
        CoreUrlLabel.Text = zh ? "Virtual-Path-Core 服务地址" : "Virtual-Path-Core base URL";
        FetchCoreButton.Content = zh ? "从 Core 获取深度帧" : "Fetch Core depth";
        CoreLiveCheckBox.Content = zh ? "Core 实时刷新（约 1 帧/秒）" : "Live from Core (~1 fps)";
        LoadColorButton.Content = zh ? "加载彩色图..." : "Load colour image...";
        LoadPackageButton.Content = zh ? "加载 Vision 包..." : "Load Vision package...";
        ColorModeLabel.Text = zh ? "着色方式" : "Colour mode";
        _suppressComboEvents = true;
        int colorIndex = ColorModeCombo.SelectedIndex < 0 ? 0 : ColorModeCombo.SelectedIndex;
        ColorModeCombo.ItemsSource = new[]
        {
            zh ? "按高度" : "Height",
            zh ? "点云颜色" : "Point colour",
            zh ? "单色" : "Single"
        };
        ColorModeCombo.SelectedIndex = colorIndex;
        _suppressComboEvents = false;

        SphereCxLabel.Text = zh ? "球心 X" : "sphere cx";
        SphereCyLabel.Text = zh ? "球心 Y" : "sphere cy";
        SphereCzLabel.Text = zh ? "球心 Z" : "sphere cz";
        SphereRadiusLabel.Text = zh ? "半径" : "radius";
        CropSphereButton.Content = zh ? "提取球体 ROI" : "Extract sphere ROI";
        CropDepthRangeButton.Content = zh ? "按 Z 范围提取" : "Extract by Z range";
        PoseTxLabel.Text = "tx"; PoseTyLabel.Text = "ty"; PoseTzLabel.Text = "tz";
        PoseRxLabel.Text = zh ? "rx°" : "rx deg";
        PoseRyLabel.Text = zh ? "ry°" : "ry deg";
        PoseRzLabel.Text = zh ? "rz°" : "rz deg";
        CropPoseButton.Content = zh ? "按局部 ROI 位姿提取" : "Extract ROI in local pose";

        RadiusLabel.Text = zh ? "半径滤波半径" : "Radius";
        RadiusMinLabel.Text = zh ? "最少邻点数" : "Min neighbours";
        RadiusButton.Content = zh ? "半径滤波去离群点" : "Remove outliers (radius)";
        BilateralButton.Content = zh ? "深度图双边滤波" : "Bilateral filter depth image";
        ClusterSelectLabel.Text = zh ? "连通簇" : "Clusters";
        UseClusterButton.Content = zh ? "使用选中簇" : "Use cluster";
        UpdateClusterComboItems();
        MultiPlaneButton.Content = zh ? "多平面分割（最多 3 个）" : "Segment multiple planes (up to 3)";
        PlaneStatsButton.Content = zh ? "距离统计与平面坐标系" : "Distance statistics and plane pose";
        MultiViewDemoButton.Content = zh ? "运行多视角配准演示" : "Run multi-view registration demo";
        SmoothMeshButton.Content = zh ? "网格平滑（Laplacian）" : "Smooth current mesh (Laplacian)";
        ImplicitMeshButton.Content = zh ? "隐式曲面重建（Surface Nets）" : "Reconstruct implicit surface (Surface Nets)";
        FillHolesButton.Content = zh ? "填补网格边界孔洞" : "Fill mesh boundary holes";
        ExportMeshButton.Content = zh ? "导出网格（OBJ / STL）..." : "Export mesh (OBJ / STL)...";
        ExportCloudButton.Content = zh ? "导出点云（PLY）..." : "Export point cloud (PLY)...";
        ExportPcdButton.Content = zh ? "导出点云（PCD）..." : "Export point cloud (PCD)...";
        ImportCloudButton.Content = zh
            ? "导入点云 / 网格（PLY / PCD / OBJ / STL）..."
            : "Import point cloud / mesh (PLY / PCD / OBJ / STL)...";
        ExportCameraInfoButton.Content = zh
            ? "导出相机标定（OpenCV / ROS YAML）..."
            : "Export camera info (OpenCV / ROS YAML)...";

        SampleDistLabel.Text = zh ? "采样体素" : "sample dist";
        FeatureRadiusLabel.Text = zh ? "特征半径" : "feature radius";
        MatchInlierLabel.Text = zh ? "内点距离" : "inlier dist";
        MinScoreLabel.Text = zh ? "最低得分" : "min score";
        CreateModelButton.Content = zh ? "从当前点云创建表面模型" : "Create surface model from current cloud";
        MatchButton.Content = zh ? "在当前点云中匹配模型库" : "Match models in current cloud";
        MatchDemoButton.Content = zh ? "运行表面匹配演示（模型 + 场景）" : "Run matching demo (model + scene)";
        DeleteModelButton.Content = zh ? "移除" : "Remove";
        SaveModelButton.Content = zh ? "保存模型..." : "Save model...";
        LoadModelButton.Content = zh ? "加载模型..." : "Load model...";
        RefreshModelCombo();
    }

    private void UpdateClusterComboItems()
    {
        _suppressComboEvents = true;
        int index = ClusterSelectCombo.SelectedIndex;
        var items = new List<string>();
        for (int i = 0; i < _lastClusters.Count; i++)
            items.Add($"{i + 1}: {_lastClusters[i].Count:N0} {(IsChinese ? "点" : "pts")}");
        ClusterSelectCombo.ItemsSource = items;
        ClusterSelectCombo.SelectedIndex = items.Count == 0 ? -1 : Math.Clamp(index, 0, items.Count - 1);
        _suppressComboEvents = false;
    }

    private void RefreshModelCombo()
    {
        _suppressComboEvents = true;
        int index = ModelCombo.SelectedIndex;
        if (_surfaceModels.Count == 0)
        {
            ModelCombo.ItemsSource = new[] { IsChinese ? "尚未加载模型" : "No models loaded" };
            ModelCombo.SelectedIndex = 0;
            ModelCombo.IsEnabled = false;
            DeleteModelButton.IsEnabled = false;
            SaveModelButton.IsEnabled = false;
            ModelCombo.ToolTip = IsChinese
                ? "先运行匹配演示，或从当前点云创建/加载模型"
                : "Run the matching demo, or create/load a model first";
            _suppressComboEvents = false;
            return;
        }

        var items = new List<string>();
        for (int i = 0; i < _surfaceModels.Count; i++)
            items.Add($"Model {i + 1} ({_surfaceModels[i].SampledPointCount:N0} pts, {_surfaceModels[i].KeyPointCount:N0} keys)");
        ModelCombo.ItemsSource = items;
        ModelCombo.SelectedIndex = Math.Clamp(index < 0 ? 0 : index, 0, items.Count - 1);
        ModelCombo.IsEnabled = true;
        DeleteModelButton.IsEnabled = true;
        SaveModelButton.IsEnabled = true;
        ModelCombo.ToolTip = null;
        _suppressComboEvents = false;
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
        _lastPlaneFit = null; // 点云已改变，旧的平面拟合结果不可复用
        // 有点云颜色（深度+彩色图、彩色包、聚类着色）时自动显示真实颜色；
        // 无颜色点云（示例深度、普通导入）自动按高度着色。
        var mode = cloud.Colors != null && cloud.Colors.Count == cloud.Count
            ? PointColorMode.CloudColors
            : PointColorMode.Height;
        PointCloudViewCtrl.ColorMode = mode;
        _suppressComboEvents = true;
        ColorModeCombo.SelectedIndex = mode == PointColorMode.CloudColors ? 1 : 0;
        _suppressComboEvents = false;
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
            ParseFloat(CyBox, _camera.Cy),
            ParseFloat(K1Box, 0f),
            ParseFloat(K2Box, 0f),
            ParseFloat(P1Box, 0f),
            ParseFloat(P2Box, 0f));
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
        var color = _colorFrame != null ? new ColorFrame(_depthFrame.Width, _depthFrame.Height, ResampleColorToDepth(_colorFrame, _depthFrame.Width, _depthFrame.Height)) : null;
        var cloud = DepthProcessing.ToPointCloud(_depthFrame, camera, _depthScale, color);
        SetCloud(cloud, resetView);
        FillRoiFromBounds();
        AppendInfo(IsChinese
            ? $"深度图 {_depthFrame.Width}×{_depthFrame.Height} → 点云 {cloud.Count:N0} 点（fx={F(camera.Fx)}, fy={F(camera.Fy)}, 比例={F(_depthScale)}）"
            : $"Depth {_depthFrame.Width}×{_depthFrame.Height} → {cloud.Count:N0} points (fx={F(camera.Fx)}, fy={F(camera.Fy)}, scale={F(_depthScale)})");
    }

    private static byte[] ResampleColorToDepth(ColorFrame color, int width, int height)
    {
        var output = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            int cy = Math.Min(color.Height - 1, (int)((long)y * color.Height / height));
            for (int x = 0; x < width; x++)
            {
                int cx = Math.Min(color.Width - 1, (int)((long)x * color.Width / width));
                int src = (cy * color.Width + cx) * 3;
                int dst = (y * width + x) * 3;
                output[dst] = color.Rgb[src];
                output[dst + 1] = color.Rgb[src + 1];
                output[dst + 2] = color.Rgb[src + 2];
            }
        }
        return output;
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
        K1Box.Text = "0"; K2Box.Text = "0"; P1Box.Text = "0"; P2Box.Text = "0";
        ScaleBox.Text = "1";
        _colorFrame = null;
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
            _colorFrame = null;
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
        using var stream = File.OpenRead(path);
        return DecodeDepthImage(stream);
    }

    private static DepthFrame DecodeDepthImage(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream,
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

    private static DepthFrame DecodeDepthBytes(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return DecodeDepthImage(stream);
    }

    private static ColorFrame DecodeColorImage(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var source = decoder.Frames[0];
        int w = source.PixelWidth, h = source.PixelHeight;
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[w * h * 4];
        converted.CopyPixels(pixels, w * 4, 0);
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < w * h; i++)
        {
            rgb[i * 3] = pixels[i * 4 + 2];
            rgb[i * 3 + 1] = pixels[i * 4 + 1];
            rgb[i * 3 + 2] = pixels[i * 4];
        }
        return new ColorFrame(w, h, rgb);
    }

    private static ColorFrame DecodeColorBytes(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return DecodeColorImage(stream);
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
        _lastClusters = clusters;
        UpdateClusterComboItems();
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
        // SetCloud 会因 merged 带颜色自动选择 CloudColors 与对应下拉项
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
        ColorFrame? color = null;
        if (_colorFrame != null) color = new ColorFrame(_depthFrame.Width, _depthFrame.Height, ResampleColorToDepth(_colorFrame, _depthFrame.Width, _depthFrame.Height));
        var cloud = DepthProcessing.ToPointCloud(_depthFrame, camera, _depthScale, color);
        SetCloud(cloud, false);
        AppendInfo(IsChinese ? $"深度图中值滤波（3×3）→ {cloud.Count:N0} 点" : $"Median depth filter (3×3) → {cloud.Count:N0} points");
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

    private SurfaceModelOptions ReadSurfaceOptions() => new()
    {
        SamplingDistance = Math.Clamp(ParseFloat(SampleDistBox, 4f), 0.05f, 100f),
        FeatureRadius = Math.Clamp(ParseFloat(FeatureRadiusBox, 18f), 0.1f, 10000f),
        InlierDistance = Math.Clamp(ParseFloat(MatchInlierBox, 3f), 0.05f, 10000f),
        MinScore = Math.Clamp(ParseFloat(MinScoreBox, 0.25f), 0.01f, 1f)
    };

    private async void CreateModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        var button = sender as Button;
        if (button != null) button.IsEnabled = false;
        try
        {
            var cloud = _cloud!.Clone();
            var options = ReadSurfaceOptions();
            MatchStatusText.Text = IsChinese ? "正在创建表面模型..." : "Creating surface model...";
            var model = await Task.Run(() => SurfaceModel.Create(cloud, options));
            _surfaceModels.Add(model);
            _surfaceModel = model;
            RefreshModelCombo();
            _suppressComboEvents = true;
            ModelCombo.SelectedIndex = _surfaceModels.Count - 1;
            _suppressComboEvents = false;
            MatchStatusText.Text = IsChinese
                ? $"模型库共 {_surfaceModels.Count} 个模型，最新：采样点 {model.SampledPointCount:N0}，关键点 {model.KeyPointCount:N0}"
                : $"{_surfaceModels.Count} model(s); latest: {model.SampledPointCount:N0} samples, {model.KeyPointCount:N0} key points";
            AppendInfo(MatchStatusText.Text);
        }
        catch (Exception ex)
        {
            MatchStatusText.Text = ex.Message;
            AppendInfo((IsChinese ? "创建表面模型失败：" : "Create surface model failed: ") + ex.Message);
            AppLogger.Instance.Error("3D surface model creation failed: " + ex.Message);
        }
        finally
        {
            if (button != null) button.IsEnabled = true;
        }
    }

    private async void MatchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_surfaceModels.Count == 0 && _surfaceModel != null)
        {
            _surfaceModels.Add(_surfaceModel);
            RefreshModelCombo();
        }
        if (_surfaceModels.Count == 0)
        {
            AppendInfo(IsChinese ? "请先创建或加载表面模型。" : "Create or load a surface model first.");
            return;
        }
        if (!EnsureCloud()) return;
        var button = sender as Button;
        if (button != null) button.IsEnabled = false;
        try
        {
            PointCloudViewCtrl.ColorMode = PointColorMode.Height;
            _suppressComboEvents = true;
            ColorModeCombo.SelectedIndex = 0;
            _suppressComboEvents = false;
            var scene = _cloud!.Clone();
            var models = _surfaceModels.ToArray();
            MatchStatusText.Text = IsChinese ? "匹配中..." : "Matching...";
            var results = await Task.Run(() => SurfaceMatching.FindMatches(models, scene));
            if (results.Count == 0)
            {
                PointCloudViewCtrl.Overlay = null;
                MatchStatusText.Text = IsChinese ? "未找到匹配。" : "No match found.";
                AppendInfo(MatchStatusText.Text);
                return;
            }
            var best = results[0];
            var bestModel = models[best.ModelIndex];
            var match = best.Match;
            var overlayPoints = new List<Vector3>(bestModel.SampledPoints.Length);
            foreach (var p in bestModel.SampledPoints)
                overlayPoints.Add(Vector3.Transform(p, match.Pose));
            PointCloudViewCtrl.Overlay = new PointCloud3D(overlayPoints);
            MatchStatusText.Text = IsChinese
                ? $"匹配成功：模型 {best.ModelIndex + 1}，得分 {match.Score:P1}（内点 {match.Inliers:N0}/{match.ModelPoints:N0}），RMSE {F(match.Rmse)} mm"
                : $"Match found: model {best.ModelIndex + 1}, score {match.Score:P1} (inliers {match.Inliers:N0}/{match.ModelPoints:N0}), RMSE {F(match.Rmse)} mm";
            AppendInfo(MatchStatusText.Text);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "匹配失败：" : "Matching failed: ") + ex.Message);
        }
        finally
        {
            if (button != null) button.IsEnabled = true;
        }
    }

    private async void MatchDemoButton_Click(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        if (button != null) button.IsEnabled = false;
        try
        {
            var options = ReadSurfaceOptions();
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

            MatchStatusText.Text = IsChinese ? "正在创建模型并匹配..." : "Building model and matching...";
            var model = await Task.Run(() => SurfaceModel.Create(modelCloud, options));
            _surfaceModels.Clear();
            _surfaceModels.Add(model);
            _surfaceModel = model;
            RefreshModelCombo();
            SetCloud(scene, true);
            FillRoiFromBounds();
            AppendInfo(IsChinese
                ? $"表面匹配演示：模型 {model.SampledPointCount:N0} 采样点，场景 {scene.Count:N0} 点（含噪声地面）。"
                : $"Surface matching demo: model {model.SampledPointCount:N0} sampled points, scene {scene.Count:N0} points with noisy floor.");
            var matches = await Task.Run(() => SurfaceMatching.FindMatches(model, scene));
            if (matches.Count == 0)
            {
                MatchStatusText.Text = IsChinese ? "演示未找到匹配。" : "Demo: no match found.";
                AppendInfo(MatchStatusText.Text);
                return;
            }
            var best = matches[0];
            var overlayPoints = new List<Vector3>(model.SampledPoints.Length);
            foreach (var p in model.SampledPoints)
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
        finally
        {
            if (button != null) button.IsEnabled = true;
        }
    }

    private void ColorModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents || PointCloudViewCtrl == null) return;
        PointCloudViewCtrl.ColorMode = ColorModeCombo.SelectedIndex switch
        {
            1 => PointColorMode.CloudColors,
            2 => PointColorMode.Single,
            _ => PointColorMode.Height
        };
    }

    private void ModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        if (ModelCombo.SelectedIndex >= 0 && ModelCombo.SelectedIndex < _surfaceModels.Count)
            _surfaceModel = _surfaceModels[ModelCombo.SelectedIndex];
    }

    private async Task<bool> FetchCoreOnceAsync(bool verbose)
    {
        try
        {
            string baseUrl = (CoreUrlBox.Text ?? string.Empty).Trim().TrimEnd('/');
            if (baseUrl.Length == 0) baseUrl = "http://127.0.0.1:8080";
            if (verbose) AppendInfo(IsChinese ? $"正在从 {baseUrl} 读取深度帧..." : $"Fetching depth frame from {baseUrl}...");
            byte[] depthBytes = await Http.GetByteArrayAsync(baseUrl + "/cam1/depth");
            string intrinsicsJson = await Http.GetStringAsync(baseUrl + "/cam1/intrinsics");
            ColorFrame? color = null;
            try
            {
                byte[] rgbBytes = await Http.GetByteArrayAsync(baseUrl + "/cam1/rgb");
                color = DecodeColorBytes(rgbBytes);
            }
            catch
            {
                color = null;
            }
            var frame = DecodeDepthBytes(depthBytes);
            using var doc = JsonDocument.Parse(intrinsicsJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("fx", out var fx)) FxBox.Text = F(fx.GetSingle());
            if (root.TryGetProperty("fy", out var fy)) FyBox.Text = F(fy.GetSingle());
            if (root.TryGetProperty("cx", out var cx)) CxBox.Text = F(cx.GetSingle());
            if (root.TryGetProperty("cy", out var cy)) CyBox.Text = F(cy.GetSingle());
            K1Box.Text = "0"; K2Box.Text = "0"; P1Box.Text = "0"; P2Box.Text = "0";
            ScaleBox.Text = root.TryGetProperty("depthScale", out var ds) ? F(ds.GetSingle()) : "1";
            _depthFrame = frame;
            _colorFrame = color;
            ConvertDepthFrame(verbose);
            if (verbose) AppendInfo(IsChinese
                ? $"已从 Core 获取 {frame.Width}×{frame.Height} 深度图（毫米，16-bit）" + (color != null ? " 和 RGB 彩色图" : string.Empty)
                : $"Fetched {frame.Width}×{frame.Height} depth frame from Core (mm, 16-bit)" + (color != null ? " and RGB colour image" : string.Empty));
            return true;
        }
        catch (Exception ex)
        {
            if (verbose)
            {
                AppendInfo((IsChinese ? "读取 Core 深度帧失败：" : "Fetch Core depth failed: ") + ex.Message);
                AppLogger.Instance.Error("3D Core fetch failed: " + ex.Message);
            }
            return false;
        }
    }

    private async void FetchCoreButton_Click(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        if (button != null) button.IsEnabled = false;
        try
        {
            await FetchCoreOnceAsync(true);
        }
        finally
        {
            if (button != null) button.IsEnabled = true;
        }
    }

    private DispatcherTimer? _coreLiveTimer;
    private bool _coreFetchBusy;

    private void CoreLiveCheckBox_Checked(object sender, RoutedEventArgs e)
    {
        _coreLiveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _coreLiveTimer.Tick -= CoreLiveTick;
        _coreLiveTimer.Tick += CoreLiveTick;
        _coreLiveTimer.Start();
        if (CoreLiveCheckBox != null)
            CoreLiveCheckBox.Content = IsChinese ? "Core 实时刷新（运行中）" : "Live from Core (running)";
    }

    private void CoreLiveCheckBox_Unchecked(object sender, RoutedEventArgs e)
    {
        _coreLiveTimer?.Stop();
        if (CoreLiveCheckBox != null)
            CoreLiveCheckBox.Content = IsChinese ? "Core 实时刷新（约 1 帧/秒）" : "Live from Core (~1 fps)";
    }

    private async void CoreLiveTick(object? sender, EventArgs e)
    {
        if (_coreFetchBusy) return;
        _coreFetchBusy = true;
        try
        {
            await FetchCoreOnceAsync(false);
        }
        finally
        {
            _coreFetchBusy = false;
        }
    }


    private void LoadPackageButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = IsChinese ? "选择 Vision 数据包目录" : "Select Vision package folder"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            string dir = dialog.FolderName;
            string depthPath = Path.Combine(dir, "depth.png");
            if (!File.Exists(depthPath))
            {
                AppendInfo(IsChinese ? "所选目录缺少 depth.png。" : "Selected folder does not contain depth.png.");
                return;
            }
            var frame = DecodeDepthBytes(File.ReadAllBytes(depthPath));
            ColorFrame? color = null;
            string rgbPath = Path.Combine(dir, "rgb.png");
            if (File.Exists(rgbPath)) color = DecodeColorBytes(File.ReadAllBytes(rgbPath));
            string intrPath = Path.Combine(dir, "intrinsics.json");
            if (File.Exists(intrPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(intrPath));
                var root = doc.RootElement;
                if (root.TryGetProperty("fx", out var fx)) FxBox.Text = F(fx.GetSingle());
                if (root.TryGetProperty("fy", out var fy)) FyBox.Text = F(fy.GetSingle());
                if (root.TryGetProperty("cx", out var cx)) CxBox.Text = F(cx.GetSingle());
                if (root.TryGetProperty("cy", out var cy)) CyBox.Text = F(cy.GetSingle());
                ScaleBox.Text = root.TryGetProperty("depthScale", out var ds) ? F(ds.GetSingle()) : "1";
            }
            else
            {
                CxBox.Text = F(frame.Width * 0.5f);
                CyBox.Text = F(frame.Height * 0.5f);
            }
            K1Box.Text = "0"; K2Box.Text = "0"; P1Box.Text = "0"; P2Box.Text = "0";
            _depthFrame = frame;
            _colorFrame = color;
            ConvertDepthFrame(true);
            int instanceCount = 0;
            var names = new List<string>();
            string instancesPath = Path.Combine(dir, "instances.json");
            if (File.Exists(instancesPath))
            {
                using var idoc = JsonDocument.Parse(File.ReadAllText(instancesPath));
                if (idoc.RootElement.TryGetProperty("objects", out var objs) && objs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var obj in objs.EnumerateArray())
                    {
                        if (instanceCount++ >= 5) continue;
                        if (obj.TryGetProperty("name", out var n)) names.Add(n.GetString() ?? "");
                    }
                    instanceCount = objs.GetArrayLength();
                }
            }
            AppendInfo(IsChinese
                ? $"已加载 Vision 包：{Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar))}（{frame.Width}×{frame.Height}" + (color != null ? "，含彩色图" : "") + (instanceCount > 0 ? $"，标注 {instanceCount} 个对象：{string.Join(", ", names)}" : "") + "）"
                : $"Loaded Vision package: {Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar))} ({frame.Width}x{frame.Height}" + (color != null ? ", with RGB" : "") + (instanceCount > 0 ? $", {instanceCount} labelled objects: {string.Join(", ", names)}" : "") + ")");
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "加载 Vision 包失败：" : "Load Vision package failed: ") + ex.Message);
            AppLogger.Instance.Error("3D Vision package load failed: " + ex.Message);
        }
    }

    private void LoadColorButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = IsChinese ? "加载彩色图" : "Load colour image",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            using (var stream = File.OpenRead(dialog.FileName))
                _colorFrame = DecodeColorImage(stream);
            AppendInfo(IsChinese
                ? $"已加载彩色图：{Path.GetFileName(dialog.FileName)}（{_colorFrame.Width}×{_colorFrame.Height}）"
                : $"Loaded colour image: {Path.GetFileName(dialog.FileName)} ({_colorFrame.Width}×{_colorFrame.Height})");
            if (_depthFrame != null) ConvertDepthFrame(false);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "加载彩色图失败：" : "Load colour image failed: ") + ex.Message);
        }
    }

    private void CropSphereButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        var center = new Vector3(ParseFloat(SphereCxBox, 0f), ParseFloat(SphereCyBox, 0f), ParseFloat(SphereCzBox, 600f));
        float radius = Math.Clamp(ParseFloat(SphereRadiusBox, 80f), 0.01f, 1e6f);
        int before = _cloud!.Count;
        var cropped = PointCloudSegmentation.CropSphere(_cloud, center, radius);
        SetCloud(cropped, false);
        AppendInfo(IsChinese
            ? $"球体 ROI 提取：{cropped.Count:N0} / {before:N0} 点"
            : $"Sphere ROI crop: {cropped.Count:N0} / {before:N0} points");
    }

    private void CropDepthRangeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        float zMin = ParseFloat(RoiZMinBox, 0f);
        float zMax = ParseFloat(RoiZMaxBox, 2000f);
        int before = _cloud!.Count;
        var cropped = PointCloudSegmentation.CropDepthRange(_cloud, zMin, zMax);
        SetCloud(cropped, false);
        AppendInfo(IsChinese
            ? $"高度范围提取（Z {F(zMin)}..{F(zMax)}）：{cropped.Count:N0} / {before:N0} 点"
            : $"Z range crop ({F(zMin)}..{F(zMax)}): {cropped.Count:N0} / {before:N0} points");
    }

    private void CropPoseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        var pose = Rigid3D.FromEulerDegrees(
            ParseFloat(PoseRxBox, 0f), ParseFloat(PoseRyBox, 0f), ParseFloat(PoseRzBox, 0f),
            new Vector3(ParseFloat(PoseTxBox, 0f), ParseFloat(PoseTyBox, 0f), ParseFloat(PoseTzBox, 0f)));
        var min = new Vector3(ParseFloat(RoiXMinBox, -1000f), ParseFloat(RoiYMinBox, -1000f), ParseFloat(RoiZMinBox, -1000f));
        var max = new Vector3(ParseFloat(RoiXMaxBox, 1000f), ParseFloat(RoiYMaxBox, 1000f), ParseFloat(RoiZMaxBox, 1000f));
        int before = _cloud!.Count;
        var cropped = PointCloudSegmentation.CropBoxByPose(_cloud, pose, min, max);
        SetCloud(cropped, false);
        AppendInfo(IsChinese
            ? $"局部坐标系 ROI 提取：{cropped.Count:N0} / {before:N0} 点"
            : $"Local pose ROI crop: {cropped.Count:N0} / {before:N0} points");
    }

    private void RadiusButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        float radius = Math.Clamp(ParseFloat(RadiusBox, 3f), 0.001f, 10000f);
        int minNeighbours = Math.Clamp(ParseInt(RadiusMinBox, 3), 0, 1000);
        int before = _cloud!.Count;
        var filtered = OutlierRemoval.Radius(_cloud, radius, minNeighbours);
        SetCloud(filtered, false);
        AppendInfo(IsChinese
            ? $"半径滤波（r={F(radius)}, 最少邻点={minNeighbours}）：{before:N0} → {filtered.Count:N0} 点"
            : $"Radius outlier removal (r={F(radius)}, min neighbours={minNeighbours}): {before:N0} → {filtered.Count:N0} points");
    }

    private void BilateralButton_Click(object sender, RoutedEventArgs e)
    {
        if (_depthFrame == null)
        {
            AppendInfo(IsChinese ? "请先加载深度图或生成示例场景。" : "Load a depth image or generate the demo scene first.");
            return;
        }
        var camera = ReadCamera();
        _depthFrame = DepthProcessing.BilateralFilter(_depthFrame, 2, 2f, 25f);
        ColorFrame? color = null;
        if (_colorFrame != null) color = new ColorFrame(_depthFrame.Width, _depthFrame.Height, ResampleColorToDepth(_colorFrame, _depthFrame.Width, _depthFrame.Height));
        var cloud = DepthProcessing.ToPointCloud(_depthFrame, camera, _depthScale, color);
        SetCloud(cloud, false);
        AppendInfo(IsChinese ? $"深度图双边滤波 → {cloud.Count:N0} 点" : $"Bilateral depth filter → {cloud.Count:N0} points");
    }

    private void UseClusterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastClusters.Count == 0 || ClusterSelectCombo.SelectedIndex < 0 || ClusterSelectCombo.SelectedIndex >= _lastClusters.Count)
        {
            AppendInfo(IsChinese ? "请先运行连通域聚类。" : "Run connected components first.");
            return;
        }
        var selected = _lastClusters[ClusterSelectCombo.SelectedIndex];
        SetCloud(selected, false);
        AppendInfo(IsChinese
            ? $"已选用第 {ClusterSelectCombo.SelectedIndex + 1} 个簇：{selected.Count:N0} 点"
            : $"Using cluster {ClusterSelectCombo.SelectedIndex + 1}: {selected.Count:N0} points");
    }

    private void MultiPlaneButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        float threshold = Math.Clamp(ParseFloat(PlaneThreshBox, 2f), 0.001f, 10000f);
        int iterations = Math.Clamp(ParseInt(PlaneIterBox, 800), 10, 200000);
        int minInliers = Math.Max(3, _cloud!.Count / 50);
        var planes = PlaneFitting.SegmentPlanes(_cloud, threshold, 3, minInliers, iterations);
        if (planes.Count == 0)
        {
            AppendInfo(IsChinese ? "多平面分割：未找到平面" : "Multi-plane segmentation: no plane found");
            return;
        }
        var lines = new List<string>();
        for (int i = 0; i < planes.Count; i++)
        {
            var pl = planes[i];
            var n = pl.Plane.Normal;
            lines.Add($"#{i + 1} n=({F(n.X)},{F(n.Y)},{F(n.Z)}) d={F(pl.Plane.D)} inliers={pl.InlierCount:N0} ({pl.InlierRatio:P1}) rmse={F(pl.Rmse)}");
        }
        AppendInfo((IsChinese ? "多平面分割：\n" : "Multi-plane segmentation:\n") + string.Join("\n", lines));
    }

    private void PlaneStatsButton_Click(object sender, RoutedEventArgs e)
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
        var stats = PlaneFitting.DistanceStatistics(_cloud!, fit.Plane);
        var pose = PlaneFitting.CreatePlanePose(fit.Plane, _cloud!.GetCentroid(), out var origin);
        _lastPlaneFit = fit;
        _lastPlaneThreshold = threshold;
        AppendInfo(IsChinese
            ? $"点到平面距离统计：min={F(stats.Min)}, max={F(stats.Max)}, 平均|d|={F(stats.MeanAbs)}, RMS={F(stats.Rms)}, 最大|d|={F(stats.MaxAbs)}\n平面坐标系原点=({F(origin.X)}, {F(origin.Y)}, {F(origin.Z)}), Z轴=({F(fit.Plane.Normal.X)}, {F(fit.Plane.Normal.Y)}, {F(fit.Plane.Normal.Z)}), 姿态平移=({F(pose.M41)}, {F(pose.M42)}, {F(pose.M43)})"
            : $"Point-to-plane distance: min={F(stats.Min)}, max={F(stats.Max)}, meanAbs={F(stats.MeanAbs)}, RMS={F(stats.Rms)}, maxAbs={F(stats.MaxAbs)}\nPlane frame origin=({F(origin.X)}, {F(origin.Y)}, {F(origin.Z)}), Z axis=({F(fit.Plane.Normal.X)}, {F(fit.Plane.Normal.Y)}, {F(fit.Plane.Normal.Z)}), pose translation=({F(pose.M41)}, {F(pose.M42)}, {F(pose.M43)})");
    }

    private async void MultiViewDemoButton_Click(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        if (button != null) button.IsEnabled = false;
        try
        {
            var model = Downsampling.VoxelGrid(DemoData.CreateSteppedModel(), 4f);
            var poseB = Rigid3D.FromEulerDegrees(6f, 35f, -5f, new Vector3(12f, 6f, -8f));
            var poseC = Rigid3D.FromEulerDegrees(-8f, -28f, 10f, new Vector3(-10f, 8f, 5f));
            var viewB = model.Transform(poseB);
            var viewC = model.Transform(poseC);
            if (MatchStatusText != null) MatchStatusText.Text = IsChinese ? "多视角配准中..." : "Registering multiple views...";
            var result = await Task.Run(() => PointCloudRegistration.RegisterMultiView(new[] { model, viewB, viewC },
                new IcpOptions { MaxIterations = 80, MaxCorrespondenceDistance = 12f, ConvergenceDelta = 1e-4f }));
            SetCloud(result.FusedCloud, true);
            FillRoiFromBounds();
            var centroid = model.GetCentroid();
            // Poses[i] 把第 i 个视角的点云变换回参考帧；验证真实视角位姿 → 配准变换后回到参考质心
            float errB = Vector3.Distance(
                Vector3.Transform(Vector3.Transform(centroid, poseB), result.Poses[1]),
                Vector3.Transform(centroid, result.Poses[0]));
            float errC = Vector3.Distance(
                Vector3.Transform(Vector3.Transform(centroid, poseC), result.Poses[2]),
                Vector3.Transform(centroid, result.Poses[0]));
            var fits = new List<string>();
            foreach (var p in result.PairResults) fits.Add($"{p.Fitness:P1}/{F(p.Rmse)}");
            AppendInfo(IsChinese
                ? $"多视角配准演示：3 个视角融合为 {result.FusedCloud.Count:N0} 点；成对重合率/RMSE：{string.Join(", ", fits)}；位姿误差 {F(errB)} mm / {F(errC)} mm"
                : $"Multi-view registration demo: 3 views fused into {result.FusedCloud.Count:N0} points; pair fitness/RMSE: {string.Join(", ", fits)}; pose errors {F(errB)} mm / {F(errC)} mm");
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "多视角配准演示失败：" : "Multi-view demo failed: ") + ex.Message);
        }
        finally
        {
            if (button != null) button.IsEnabled = true;
        }
    }

    private async void ImplicitMeshButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        var button = sender as Button;
        if (button != null) button.IsEnabled = false;
        try
        {
            var cloud = _cloud!.Clone();
            MatchStatusText.Text = IsChinese ? "隐式曲面重建中..." : "Reconstructing implicit surface...";
            var mesh = await Task.Run(() => ImplicitReconstruction.TriangulateImplicit(cloud, 28, 10));
            PointCloudViewCtrl.Mesh = mesh;
            PointCloudViewCtrl.ShowMesh = true;
            AppendInfo(IsChinese
                ? $"隐式曲面重建（Surface Nets）：{mesh.TriangleCount:N0} 个三角形，{mesh.Vertices.Count:N0} 个顶点，表面积 {mesh.SurfaceArea():F2} mm²"
                : $"Implicit surface (Surface Nets): {mesh.TriangleCount:N0} triangles, {mesh.Vertices.Count:N0} vertices, area {mesh.SurfaceArea():F2} mm²");
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "隐式曲面重建失败：" : "Implicit reconstruction failed: ") + ex.Message);
        }
        finally
        {
            if (button != null) button.IsEnabled = true;
        }
    }

    private void SmoothMeshButton_Click(object sender, RoutedEventArgs e)
    {
        if (PointCloudViewCtrl.Mesh == null) { AppendInfo(IsChinese ? "请先三角化生成网格。" : "Triangulate a cloud first."); return; }
        var smoothed = MeshProcessing.LaplacianSmooth(PointCloudViewCtrl.Mesh, 2, 0.5f);
        PointCloudViewCtrl.Mesh = smoothed;
        PointCloudViewCtrl.ShowMesh = true;
        AppendInfo(IsChinese
            ? $"网格 Laplacian 平滑完成（2 次迭代）：{smoothed.TriangleCount:N0} 三角形，表面积 {smoothed.SurfaceArea():F2} mm²"
            : $"Laplacian mesh smoothing done (2 iterations): {smoothed.TriangleCount:N0} triangles, area {smoothed.SurfaceArea():F2} mm²");
    }

    private void FillHolesButton_Click(object sender, RoutedEventArgs e)
    {
        if (PointCloudViewCtrl.Mesh == null) { AppendInfo(IsChinese ? "请先三角化生成网格。" : "Triangulate a cloud first."); return; }
        int before = PointCloudViewCtrl.Mesh!.TriangleCount;
        var filled = MeshProcessing.FillBoundaryHoles(PointCloudViewCtrl.Mesh);
        PointCloudViewCtrl.Mesh = filled;
        PointCloudViewCtrl.ShowMesh = true;
        AppendInfo(IsChinese
            ? $"网格孔洞填补：{before:N0} → {filled.TriangleCount:N0} 个三角形"
            : $"Mesh hole filling: {before:N0} → {filled.TriangleCount:N0} triangles");
    }

    private void ExportMeshButton_Click(object sender, RoutedEventArgs e)
    {
        if (PointCloudViewCtrl.Mesh == null) { AppendInfo(IsChinese ? "请先三角化生成网格。" : "Triangulate a cloud first."); return; }
        var dialog = new SaveFileDialog
        {
            Title = IsChinese ? "导出网格" : "Export mesh",
            Filter = "Wave POSIX OBJ (*.obj)|*.obj|Binary STL (*.stl)|*.stl"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (dialog.FileName.EndsWith(".stl", StringComparison.OrdinalIgnoreCase))
                MeshIo.SaveStlBinary(PointCloudViewCtrl.Mesh, dialog.FileName);
            else
                MeshIo.SaveObj(PointCloudViewCtrl.Mesh, dialog.FileName);
            AppendInfo((IsChinese ? "已导出网格：" : "Exported mesh: ") + dialog.FileName);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "导出网格失败：" : "Export mesh failed: ") + ex.Message);
        }
    }

    private void ExportCloudButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        var dialog = new SaveFileDialog
        {
            Title = IsChinese ? "导出点云" : "Export point cloud",
            Filter = "PLY point cloud (*.ply)|*.ply"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            PointCloudIo.SavePly(_cloud!, dialog.FileName);
            AppendInfo((IsChinese ? "已导出点云：" : "Exported point cloud: ") + dialog.FileName);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "导出点云失败：" : "Export point cloud failed: ") + ex.Message);
        }
    }

    private void ExportPcdButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureCloud()) return;
        var dialog = new SaveFileDialog
        {
            Title = IsChinese ? "导出 PCD 点云" : "Export PCD point cloud",
            Filter = "PCD point cloud (*.pcd)|*.pcd"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            PointCloudIo.SavePcd(_cloud!, dialog.FileName);
            AppendInfo((IsChinese ? "已导出 PCD：" : "Exported PCD: ") + dialog.FileName);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "导出 PCD 失败：" : "Export PCD failed: ") + ex.Message);
        }
    }

    private void ImportCloudButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = IsChinese ? "导入点云或网格" : "Import point cloud or mesh",
            Filter = "Point clouds & meshes (*.ply;*.pcd;*.obj;*.stl)|*.ply;*.pcd;*.obj;*.stl|" +
                     "PLY (*.ply)|*.ply|PCD (*.pcd)|*.pcd|OBJ (*.obj)|*.obj|STL (*.stl)|*.stl"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            string ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            TriangleMesh? mesh = null;
            PointCloud3D cloud;
            if (ext == ".obj" || ext == ".stl")
            {
                mesh = MeshIo.Load(dialog.FileName);
                cloud = MeshIo.ToPointCloud(mesh);
                SetCloud(cloud, resetView: true);
                PointCloudViewCtrl.Mesh = mesh;
                PointCloudViewCtrl.ShowMesh = true;
            }
            else
            {
                cloud = PointCloudIo.Load(dialog.FileName);
                SetCloud(cloud, resetView: true);
            }
            FillRoiFromBounds();
            AppendInfo(IsChinese
                ? $"已导入 {Path.GetFileName(dialog.FileName)}：{cloud.Count:N0} 点" +
                  (mesh != null ? $"，{mesh.TriangleCount:N0} 三角面" : "")
                : $"Imported {Path.GetFileName(dialog.FileName)}: {cloud.Count:N0} points" +
                  (mesh != null ? $", {mesh.TriangleCount:N0} triangles" : ""));
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "导入失败：" : "Import failed: ") + ex.Message);
        }
    }

    private void ExportCameraInfoButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = IsChinese ? "导出相机标定" : "Export camera calibration",
            Filter = "OpenCV YAML (*.yaml)|*.yaml|ROS camera_info YAML (*.yaml)|*.yaml"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var camera = ReadCamera();
            int width = _depthFrame?.Width ?? 1280;
            int height = _depthFrame?.Height ?? 720;
            if (dialog.FilterIndex == 2)
                CameraCalibrationIo.SaveRosCameraInfoYaml(dialog.FileName, camera, width, height);
            else
                CameraCalibrationIo.SaveOpenCvYaml(dialog.FileName, camera, width, height);
            AppendInfo((IsChinese ? "已导出相机标定：" : "Exported camera calibration: ") + dialog.FileName);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "导出相机标定失败：" : "Export camera calibration failed: ") + ex.Message);
        }
    }

    private void SaveModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_surfaceModels.Count == 0) { AppendInfo(IsChinese ? "模型库为空。" : "Model library is empty."); return; }
        int index = Math.Clamp(ModelCombo.SelectedIndex, 0, _surfaceModels.Count - 1);
        var dialog = new SaveFileDialog
        {
            Title = IsChinese ? "保存表面模型" : "Save surface model",
            Filter = "VirtualPath surface model (*.sm3d)|*.sm3d"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            _surfaceModels[index].SaveToFile(dialog.FileName);
            AppendInfo((IsChinese ? "已保存表面模型：" : "Saved surface model: ") + dialog.FileName);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "保存模型失败：" : "Save model failed: ") + ex.Message);
        }
    }

    private void LoadModelButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
                       Title = IsChinese ? "加载表面模型" : "Load surface model",
            Filter = "VirtualPath surface model (*.sm3d)|*.sm3d|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var model = SurfaceModel.LoadFromFile(dialog.FileName);
            _surfaceModels.Add(model);
            _surfaceModel = model;
            RefreshModelCombo();
            _suppressComboEvents = true; ModelCombo.SelectedIndex = _surfaceModels.Count - 1; _suppressComboEvents = false;
            MatchStatusText.Text = IsChinese
                ? $"模型库 {_surfaceModels.Count} 个模型：已加载 {Path.GetFileName(dialog.FileName)}"
                : $"Model library: {_surfaceModels.Count} model(s), loaded {Path.GetFileName(dialog.FileName)}";
            AppendInfo(MatchStatusText.Text);
        }
        catch (Exception ex)
        {
            AppendInfo((IsChinese ? "加载模型失败：" : "Load model failed: ") + ex.Message);
        }
    }

    private void DeleteModelButton_Click(object sender, RoutedEventArgs e)
    {
        int index = ModelCombo.SelectedIndex;
        if (index < 0 || index >= _surfaceModels.Count) return;
        _surfaceModels.RemoveAt(index);
        _surfaceModel = _surfaceModels.Count > 0 ? _surfaceModels[0] : null;
        RefreshModelCombo();
        AppendInfo(IsChinese ? $"已移除模型，剩余 {_surfaceModels.Count} 个。" : $"Model removed, {_surfaceModels.Count} left.");
    }
}
