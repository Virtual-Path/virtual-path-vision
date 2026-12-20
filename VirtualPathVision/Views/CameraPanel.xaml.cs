using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VirtualPathVision.Components;

namespace VirtualPathVision.Views;

/// <summary>
/// 摄像头面板：信号源选择、网络/回放配置、连接按钮与双视图预览。
/// </summary>
/// <remarks>
/// <para>本类是纯视图层，不含任何采集逻辑：按钮点击只把意图以事件抛给
/// <see cref="MainWindow"/>，由它驱动 <see cref="VideoCaptureComponent"/>。
/// 反过来，采集状态通过 <see cref="SetConnected"/> 与
/// <see cref="UpdateReplayProgress"/> 推回界面。</para>
/// <para><b>为什么控件要暴露成属性</b>：XAML 生成的字段是 internal，
/// 主窗口在另一个文件里访问不到；这些 <c>*El</c> 只读属性是唯一入口。</para>
/// </remarks>
public partial class CameraPanel : UserControl
{
    /// <summary>
    /// 最近一次的连接状态。状态徽标文案由 XAML 里的英文默认值起步，
    /// 语言切换时需要按这个状态重绘，否则中文界面仍显示 "Disconnected"。
    /// </summary>
    private ConnectionState _connectionState = ConnectionState.Disconnected;
    private bool _settingsExpanded;

    // ── Exposed Elements ─────────────────────────────────────────────
    // 只读转发到 XAML 生成字段，供 MainWindow 读写；不在这里加工数据。
    public Ellipse ConnectionDotEl => ConnectionDot;
    public TextBlock ConnectionStatusTextEl => ConnectionStatusText;
    public ComboBox SourceTypeComboBoxEl => SourceTypeComboBox;
    public Border NetworkConfigPanelEl => NetworkConfigPanel;
    public ComboBox NetworkSchemeComboBoxEl => NetworkSchemeComboBox;
    public Border LocalCameraPanelEl => LocalCameraPanel;
    public ComboBox CameraIndexComboBoxEl => CameraIndexComboBox;
    public Button SettingsToggleButtonEl => SettingsToggleButton;
    public StackPanel SettingsDetailPanelEl => SettingsDetailPanel;
    public bool IsSettingsExpanded => _settingsExpanded;

    /// <summary>Selected local camera index (0-based).</summary>
    public int CameraIndex => CameraIndexComboBox.SelectedIndex < 0 ? 0 : CameraIndexComboBox.SelectedIndex;
    public TextBox IPTextBoxEl => IPTextBox;
    public TextBox PortTextBoxEl => PortTextBox;
    public TextBox PathTextBoxEl => PathTextBox;

    // ── Replay config ────────────────────────────────────────────────
    public Border ReplayConfigPanelEl => ReplayConfigPanel;
    public TextBox ReplayPathTextBoxEl => ReplayPathTextBox;
    public TextBox ReplayFpsTextBoxEl => ReplayFpsTextBox;
    public CheckBox ReplayLoopCheckBoxEl => ReplayLoopCheckBox;
    public TextBlock ReplayProgressLabelEl => ReplayProgressLabel;
    public ProgressBar ReplayProgressBarEl => ReplayProgressBar;
    public Button BrowseReplayButtonEl => BrowseReplayButton;

    /// <summary>回放配置变更（选择文件、改 FPS 或循环开关）时触发。</summary>
    public event EventHandler? ReplayConfigChanged;

    /// <summary>点击 Browse 时触发，由主窗口负责弹出文件选择器。</summary>
    public event EventHandler? BrowseReplayRequested;
    public Button ConnectButtonEl => ConnectButton;
    public Button DisconnectButtonEl => DisconnectButton;
    public Button LoadImageButtonEl => LoadImageButton;
    public Button StartCameraButtonEl => StartCameraButton;
    public Button StopCameraButtonEl => StopCameraButton;
    public Button SaveScreenshotButtonEl => SaveScreenshotButton;
    public Button RecordButtonEl => RecordButton;
    public Image OriginalImageEl => OriginalImage;
    public Image EdgeImageEl => EdgeImage;
    public StackPanel EmptyOverlayLeftEl => EmptyOverlayLeft;
    public StackPanel EmptyOverlayRightEl => EmptyOverlayRight;
    public TextBlock FpsTextBlockEl => FpsTextBlock;
    public TextBlock ProcessTimeTextBlockEl => ProcessTimeTextBlock;
    public TextBlock SourceInfoTextEl => SourceInfoText;

    // ── Events ───────────────────────────────────────────────────────
    public event EventHandler? ConnectRequested;
    public event EventHandler? DisconnectRequested;
    public event EventHandler? LoadImageRequested;
    public event EventHandler? StartCameraRequested;
    public event EventHandler? StopCameraRequested;
    public event EventHandler? ScreenshotRequested;
    public event EventHandler? RecordRequested;

    public CameraPanel()
    {
        InitializeComponent();
        SetSettingsExpanded(false);
    }

    // ── Public Helpers ───────────────────────────────────────────────

    /// <summary>
    /// 按当前语言重刷全部静态文案。语言切换后由 MainWindow 统一调用。
    /// </summary>
    /// <remarks>
    /// 最后一行用 <see cref="_connectionState"/> 而不是硬编码文本重绘状态徽标，
    /// 否则切换语言会把「已连接」翻回英文的 Disconnected。
    /// </remarks>
    public void RefreshTexts()
    {
        var t = TranslationService.Instance;
        ConnectButton.Content = t.Connect;
        DisconnectButton.Content = t.Disconnect;
        LoadImageButton.Content = t.LoadImage;
        StartCameraButton.Content = t.StartCamera;
        StopCameraButton.Content = t.StopCamera;
        SaveScreenshotButton.Content = t.SaveScreenshot;
        RecordButton.Content = t.StartRecording;
        DualViewLabelText.Text = t.DualView;
        DualViewToggle.ToolTip = t.DualViewHint;
        SectionTitleText.Text = t.SectionCamera;
        SourceLabel.Text = t.FieldSource;
        CameraIpLabel.Text = t.FieldIP;
        PathTextBox.ToolTip = TranslationService.Instance.CurrentLanguage
            .StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "流路径（如 /cam1），或完整 URL（rtsp://...、http://...）"
            : "Stream path (/cam1) or a complete URL (rtsp://..., http://...)";
        bool isZh = TranslationService.Instance.CurrentLanguage
            .StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        CameraDeviceLabel.Text = isZh ? "摄像头序号：" : "Camera index:";
        CameraIndexComboBox.ToolTip = isZh
            ? "选择本地 UVC/USB 摄像头设备序号（0 为第一个设备）"
            : "Select the local UVC/USB camera device index (0 = first device)";
        CameraDeviceHintText.Text = isZh
            ? "0 表示第一个 UVC / USB 摄像头"
            : "0 = first UVC / USB camera";
        SettingsToggleLabelText.Text = isZh ? "设置" : "Settings";
        UpdateSettingsToggleVisual();

        // 回放面板的字段名目前只有中英文两种语言，先按当前 UI 语言固定字面量，
        // 避免在 resx 里再堆一批只服务单一控件的键。
        bool zh = isZh;
        if (zh)
        {
            ReplayFileLabel.Text = "视频：";
            ReplayFpsLabel.Text = "帧率：";
            ReplayLoopLabel.Text = "循环：";
            BrowseReplayButton.Content = "浏览…";
        }
        else
        {
            ReplayFileLabel.Text = "Video:";
            ReplayFpsLabel.Text = "FPS:";
            ReplayLoopLabel.Text = "Loop:";
            BrowseReplayButton.Content = "Browse...";
        }
        NoSignalOriginalText.Text = t.StatusNoSignal;
        NoSignalEdgeText.Text = t.StatusNoSignal;
        ConnectionStatusText.Text = t.GetConnectionStatusText(_connectionState);
    }

    /// <summary>按当前连接状态刷新指示灯、状态徽标与按钮可用性</summary>
    public void SetConnected(ConnectionState state)
    {
        _connectionState = state;
        bool connected = state == ConnectionState.Connected;

        if (ConnectionDot == null || ConnectionStatusText == null || ConnectButton == null || DisconnectButton == null || StartCameraButton == null) return;
        ConnectionStatusText.Text = TranslationService.Instance.GetConnectionStatusText(state);
        ConnectionDot.Fill = connected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("DangerBrush");

        ConnectButton.IsEnabled = !connected;
        DisconnectButton.IsEnabled = connected;
        StartCameraButton.IsEnabled = connected;

        // 连接成功后自动收起设置，最大化预览区域；需要调整时点“设置”重新展开。
        if (connected && _settingsExpanded)
            SetSettingsExpanded(false);
    }

    /// <summary>展开/收起信号源设置（摄像头序号、网络地址、回放选项）。</summary>
    public void SetSettingsExpanded(bool expanded)
    {
        _settingsExpanded = expanded;
        if (SettingsDetailPanel != null)
            SettingsDetailPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        UpdateSettingsToggleVisual();
    }

    private void UpdateSettingsToggleVisual()
    {
        if (SettingsToggleIcon == null || SettingsToggleButton == null) return;
        bool zh = TranslationService.Instance.CurrentLanguage
            .StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        SettingsToggleIcon.Text = _settingsExpanded ? "\uE70E" : "\uE70D";
        SettingsToggleButton.ToolTip = _settingsExpanded
            ? (zh ? "收起信号源设置" : "Collapse source settings")
            : (zh ? "展开信号源设置（摄像头序号 / 网络流 / 回放）"
                  : "Expand source settings (camera index / network stream / replay)");
    }

    // ── Event Handlers ───────────────────────────────────────────────
    /// <summary>
    /// 双视图开关：默认仅显示单屏，用户开启后才显示第二个预览面板。
    /// </summary>
    private void DualViewToggle_Click(object sender, RoutedEventArgs e)
    {
        // 与下方两处保持一致的 null 检查风格。InitializeComponent 生成的字段不会为 null，
        // 但 DualViewToggle 此前完全没有保护，异常会逃逸到全局异常处理器。
        bool enabled = DualViewToggle != null && DualViewToggle.IsChecked == true;
        if (SecondViewBorder != null)
            SecondViewBorder.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (SecondViewColumn != null)
            SecondViewColumn.Width = enabled ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    private void SourceTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NetworkConfigPanel == null) return;

        // 索引与 VideoSourceType 枚举顺序一一对应：
        // 0=LocalCamera 1=NetworkStream 2=FileReplay
        bool network = SourceTypeComboBox.SelectedIndex == 1;
        bool replay = SourceTypeComboBox.SelectedIndex == 2;

        NetworkConfigPanel.Visibility = network ? Visibility.Visible : Visibility.Collapsed;
        if (LocalCameraPanel != null)
            LocalCameraPanel.Visibility = (!network && !replay) ? Visibility.Visible : Visibility.Collapsed;
        if (ReplayConfigPanel != null)
            ReplayConfigPanel.Visibility = replay ? Visibility.Visible : Visibility.Collapsed;

        // 网络流/文件回放需要填写地址或选择文件：自动展开设置面板。
        if (SettingsDetailPanel != null && (network || replay))
            SetSettingsExpanded(true);
    }

    private void SettingsToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SetSettingsExpanded(!_settingsExpanded);
    }

    private void BrowseReplayButton_Click(object sender, RoutedEventArgs e)
    {
        BrowseReplayRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ReplayConfig_Changed(object sender, RoutedEventArgs e)
    {
        ReplayConfigChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 把回放进度写回界面。位置与总帧数取自采集组件，
    /// 在 UI 线程的定时刷新里调用。
    /// </summary>
    public void UpdateReplayProgress(long position, long totalFrames)
    {
        if (ReplayProgressLabel == null || ReplayProgressBar == null) return;

        if (totalFrames > 0)
        {
            ReplayProgressLabel.Text = $"{position} / {totalFrames}";
            ReplayProgressBar.Value = Math.Clamp((double)position / totalFrames * 100.0, 0, 100);
        }
        else
        {
            ReplayProgressLabel.Text = $"{position} / ?";
            ReplayProgressBar.Value = 0;
        }
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        ConnectRequested?.Invoke(this, EventArgs.Empty);
    }

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        DisconnectRequested?.Invoke(this, EventArgs.Empty);
    }

    private void LoadImageButton_Click(object sender, RoutedEventArgs e)
    {
        LoadImageRequested?.Invoke(this, EventArgs.Empty);
    }

    private void StartCameraButton_Click(object sender, RoutedEventArgs e)
    {
        StartCameraRequested?.Invoke(this, EventArgs.Empty);
    }

    private void StopCameraButton_Click(object sender, RoutedEventArgs e)
    {
        StopCameraRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SaveScreenshotButton_Click(object sender, RoutedEventArgs e)
    {
        ScreenshotRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        RecordRequested?.Invoke(this, EventArgs.Empty);
    }
}
