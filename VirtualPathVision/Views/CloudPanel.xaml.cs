using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VirtualPathVision.Cloud;

namespace VirtualPathVision.Views;

public partial class CloudPanel : UserControl
{
    // ── Exposed Elements ─────────────────────────────────────────────

    // S3 / multi-cloud object storage
    public Ellipse S3StatusDotEl => S3StatusDot;
    public TextBlock S3StatusTextEl => S3StatusText;
    public TextBox S3BucketTextBoxEl => S3BucketTextBox;
    public TextBox AwsRegionTextBoxEl => AwsRegionTextBox;
    public ComboBox StorageProviderComboBoxEl => StorageProviderComboBox;
    public TextBox StorageEndpointTextBoxEl => StorageEndpointTextBox;
    public TextBox StorageAccessKeyTextBoxEl => StorageAccessKeyTextBox;
    public PasswordBox StorageSecretKeyBoxEl => StorageSecretKeyBox;
    public CheckBox StoragePathStyleCheckBoxEl => StoragePathStyleCheckBox;
    public Button CloudUploadScreenshotButtonEl => CloudUploadScreenshotButton;
    public TextBlock S3UploadStatusTextEl => S3UploadStatusText;
    public TextBlock S3UploadListTextEl => S3UploadListText;

    // Notify
    public ComboBox NotifyProviderComboBoxEl => NotifyProviderComboBox;
    public TextBox NotifyWebhookTextBoxEl => NotifyWebhookTextBox;
    public PasswordBox NotifySecretBoxEl => NotifySecretBox;
    public PasswordBox NotifyTokenBoxEl => NotifyTokenBox;
    public Button NotifySendButtonEl => NotifySendButton;
    public TextBlock NotifyStatusTextEl => NotifyStatusText;

    // Cloud inference
    public ComboBox InferenceProtocolComboBoxEl => InferenceProtocolComboBox;
    public TextBox InferenceEndpointTextBoxEl => InferenceEndpointTextBox;
    public TextBox InferenceModelTextBoxEl => InferenceModelTextBox;
    public TextBox InferenceInputSizeTextBoxEl => InferenceInputSizeTextBox;
    public TextBox InferenceLabelsTextBoxEl => InferenceLabelsTextBox;
    public PasswordBox InferenceTokenBoxEl => InferenceTokenBox;
    public Button InferenceRunButtonEl => InferenceRunButton;
    public TextBlock InferenceStatusTextEl => InferenceStatusText;
    public TextBlock InferenceResultTextEl => InferenceResultText;

    public string SelectedStorageProviderId =>
        (StorageProviderComboBox.SelectedItem as CloudStorageProviderPreset)?.Id ?? CloudStorageCatalog.AwsS3;

    public string SelectedNotifyProviderId =>
        (NotifyProviderComboBox.SelectedItem as CloudNotifyProviderPreset)?.Id ?? CloudNotifyCatalog.Generic;

    public string SelectedInferenceProtocol =>
        InferenceProtocolComboBox.SelectedIndex == 1
            ? CloudVisionInferenceClient.ProtocolGenericJson
            : CloudVisionInferenceClient.ProtocolKserveV2;

    // IoT
    public Ellipse IoTStatusDotEl => IoTStatusDot;
    public TextBlock IoTStatusTextEl => IoTStatusText;
    public TextBox IoTEndpointTextBoxEl => IoTEndpointTextBox;
    public TextBox IoTTopicTextBoxEl => IoTTopicTextBox;
    public Button CloudAlertButtonEl => CloudAlertButton;
    public Button CloudPublishStatsButtonEl => CloudPublishStatsButton;
    public TextBlock IoTConnectionStatusTextEl => IoTConnectionStatusText;

    // Lambda
    public Ellipse LambdaStatusDotEl => LambdaStatusDot;
    public TextBlock LambdaStatusTextEl => LambdaStatusText;
    public TextBox LambdaFuncTextBoxEl => LambdaFuncTextBox;
    public Button LambdaInvokeButtonEl => LambdaInvokeButton;
    public TextBlock LambdaResultTextEl => LambdaResultText;

    // Overall
    public Button CloudInitButtonEl => CloudInitButton;
    public TextBlock CloudOverallStatusEl => CloudOverallStatus;

    // ── Events ───────────────────────────────────────────────────────

    public event EventHandler? InitRequested;
    public event EventHandler? UploadScreenshotRequested;
    public event EventHandler? SendAlertRequested;
    public event EventHandler? PublishStatsRequested;
    public event EventHandler? LambdaInvokeRequested;
    public event EventHandler? SendNotifyRequested;
    public event EventHandler? RunInferenceRequested;

    // ── Upload history buffer ────────────────────────────────────────

    private readonly System.Collections.Generic.List<string> _uploadHistory = new();

    // ── Constructor ──────────────────────────────────────────────────

    private bool _suppressProviderEvents;

    public CloudPanel()
    {
        InitializeComponent();

        _suppressProviderEvents = true;
        StorageProviderComboBox.ItemsSource = CloudStorageCatalog.All;
        StorageProviderComboBox.DisplayMemberPath = "DisplayName";
        StorageProviderComboBox.SelectedIndex = 0;
        NotifyProviderComboBox.ItemsSource = CloudNotifyCatalog.All;
        NotifyProviderComboBox.DisplayMemberPath = "DisplayName";
        NotifyProviderComboBox.SelectedIndex = CloudNotifyCatalog.All.Count - 1;
        _suppressProviderEvents = false;

        CloudInitButton.Click += CloudInitButton_Click;
        CloudUploadScreenshotButton.Click += CloudUploadScreenshotButton_Click;
        CloudAlertButton.Click += CloudAlertButton_Click;
        CloudPublishStatsButton.Click += CloudPublishStatsButton_Click;
        LambdaInvokeButton.Click += LambdaInvokeButton_Click;
        NotifySendButton.Click += (_, _) => SendNotifyRequested?.Invoke(this, EventArgs.Empty);
        InferenceRunButton.Click += (_, _) => RunInferenceRequested?.Invoke(this, EventArgs.Empty);
        StorageProviderComboBox.SelectionChanged += StorageProviderComboBox_SelectionChanged;

        SizeChanged += CloudPanel_SizeChanged;
    }

    private void StorageProviderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressProviderEvents || StorageEndpointTextBox == null) return;
        ApplyStorageProviderPreset();
    }

    private void ApplyStorageProviderPreset()
    {
        if (StorageProviderComboBox.SelectedItem is not CloudStorageProviderPreset preset) return;
        AwsRegionTextBox.Text = preset.DefaultRegion;
        StorageEndpointTextBox.Text = CloudStorageCatalog.ResolveEndpoint(preset, preset.DefaultRegion);
        StoragePathStyleCheckBox.IsChecked = preset.ForcePathStyle;
        StorageEndpointTextBox.ToolTip = preset.Notes;
    }

    /// <summary>Select a storage provider preset by id without overwriting later field values from config.</summary>
    public void SelectStorageProvider(string? providerId)
    {
        var list = CloudStorageCatalog.All;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Id, providerId, StringComparison.OrdinalIgnoreCase))
            {
                if (StorageProviderComboBox.SelectedIndex == i)
                {
                    _suppressProviderEvents = true;
                    StorageProviderComboBox.SelectedIndex = -1;
                    StorageProviderComboBox.SelectedIndex = i;
                    _suppressProviderEvents = false;
                }
                else
                {
                    _suppressProviderEvents = true;
                    StorageProviderComboBox.SelectedIndex = i;
                    _suppressProviderEvents = false;
                    ApplyStorageProviderPreset();
                }
                return;
            }
        }
    }

    public void SelectNotifyProvider(string? providerId)
    {
        var list = CloudNotifyCatalog.All;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Id, providerId, StringComparison.OrdinalIgnoreCase))
            {
                NotifyProviderComboBox.SelectedIndex = i;
                return;
            }
        }
    }

    public void SelectInferenceProtocol(string? protocol)
    {
        InferenceProtocolComboBox.SelectedIndex =
            string.Equals(protocol, CloudVisionInferenceClient.ProtocolGenericJson, StringComparison.OrdinalIgnoreCase)
                ? 1 : 0;
    }

    public void SetNotifyStatus(string text, bool isError = false)
    {
        NotifyStatusText.Text = text ?? "";
        NotifyStatusText.Foreground = (Brush)FindResource(isError ? "DangerBrush" : "TextMutedBrush");
    }

    public void SetInferenceStatus(string text, bool isError = false)
    {
        InferenceResultText.Text = text ?? "";
        InferenceResultText.Foreground = (Brush)FindResource(isError ? "DangerBrush" : "AccentBrush");
    }

    /// <summary>自适应：窄窗口时全部卡片纵向堆叠。</summary>
    private void CloudPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 1080;
        if (narrow)
        {
            CloudCol2.Width = new GridLength(0);
            CloudCol4.Width = new GridLength(0);
            CloudGutterCol1.Width = new GridLength(0);
            CloudGutterCol3.Width = new GridLength(0);
            SetCardLayout(S3Card, row: 0, span: 1, margin: new Thickness(0, 0, 0, 12));
            SetCardLayout(IoTCard, row: 1, span: 1, margin: new Thickness(0, 0, 0, 12));
            SetCardLayout(LambdaCard, row: 2, span: 1, margin: new Thickness(0, 0, 0, 12));
            SetCardLayout(NotifyCard, row: 3, span: 1, margin: new Thickness(0, 0, 0, 12));
            SetCardLayout(InferenceCard, row: 4, span: 1, margin: new Thickness(0, 0, 0, 12));
            SetCardLayout(InitCard, row: 5, span: 1, margin: new Thickness(0));
        }
        else
        {
            CloudCol2.Width = new GridLength(1, GridUnitType.Star);
            CloudCol4.Width = new GridLength(1, GridUnitType.Star);
            CloudGutterCol1.Width = new GridLength(12);
            CloudGutterCol3.Width = new GridLength(12);
            SetCardLayout(S3Card, row: 0, span: 1, margin: new Thickness(0), column: 0);
            SetCardLayout(IoTCard, row: 0, span: 1, margin: new Thickness(0), column: 2);
            SetCardLayout(LambdaCard, row: 0, span: 1, margin: new Thickness(0), column: 4);
            SetCardLayout(NotifyCard, row: 1, span: 5, margin: new Thickness(0, 12, 0, 0), column: 0);
            SetCardLayout(InferenceCard, row: 2, span: 5, margin: new Thickness(0, 12, 0, 0), column: 0);
            SetCardLayout(InitCard, row: 3, span: 5, margin: new Thickness(0, 12, 0, 0), column: 0);
        }
    }

    private static void SetCardLayout(FrameworkElement card, int row, int span, Thickness margin, int column = 0)
    {
        Grid.SetColumn(card, column);
        Grid.SetColumnSpan(card, span);
        Grid.SetRow(card, row);
        card.Margin = margin;
    }

    // ── Public Methods ───────────────────────────────────────────────

    // ── 状态（语言切换时用于恢复） ────────────────────────────────────
    private bool _s3Connected;
    private bool _iotConnected;
    private bool _lambdaConnected;
    private bool _uploadsEmpty = true;

    public void RefreshTexts()
    {
        var t = TranslationService.Instance;

        // 按钮
        CloudUploadScreenshotButton.Content = t.BtnUploadScreenshot;
        CloudAlertButton.Content = t.BtnSendAlert;
        CloudPublishStatsButton.Content = t.BtnPublishStats;
        LambdaInvokeButton.Content = t.BtnInvoke;
        CloudInitButton.Content = t.BtnInitializeAll;

        // 分节标题
        SectionS3Title.Text = t.SectionAWSS3;
        SectionIoTTitle.Text = t.SectionAWSIoT;
        SectionLambdaTitle.Text = t.SectionAWSLambda;

        // 字段标签
        BucketLabel.Text = t.FieldBucket;
        RegionLabel.Text = t.FieldRegion;
        RecentUploadsLabel.Text = t.RecentUploads;
        EndpointLabel.Text = t.FieldEndpoint;
        TopicPrefixLabel.Text = t.FieldTopicPrefix;
        FunctionLabel.Text = t.FieldFunction;
        LastResultLabel.Text = t.LastResult;

        // 状态：无论是否已连接都要重绘。
        // 旧实现只在「未连接」时刷新，已连接时保留上一次写入的文本，
        // 于是切换语言后状态标签仍是旧语言（中文界面显示「已连接」）。
        S3StatusText.Text = _s3Connected ? t.StatusConnected : t.StatusNotConfigured;
        IoTStatusText.Text = _iotConnected ? t.StatusConnected : t.StatusNotConfigured;
        LambdaStatusText.Text = _lambdaConnected ? t.StatusReady : t.StatusNotConfigured;

        // 新增多云端字段（按当前语言刷新，品牌名保持原文）
        bool zhAll = TranslationService.Instance.CurrentLanguage
            .StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        StorageProviderLabel.Text = zhAll ? "对象存储提供商:" : "Storage provider:";
        StorageEndpointLabel.Text = zhAll ? "Endpoint（AWS S3 可留空）:" : "Endpoint (optional for AWS S3):";
        StorageAccessKeyLabel.Text = zhAll ? "Access Key（可选）:" : "Access key (optional):";
        StorageSecretKeyLabel.Text = zhAll ? "Secret Key（可选）:" : "Secret key (optional):";
        StoragePathStyleCheckBox.Content = zhAll ? "Path-Style 请求" : "Path-style requests";
        StorageEndpointTextBox.ToolTip = zhAll
            ? "S3 兼容服务填 Endpoint；Azure 填容器 SAS URL；AWS S3 可留空由 SDK 按区域解析"
            : "S3-compatible services need an endpoint; Azure needs a container SAS URL; AWS S3 can stay empty";
        SectionNotifyTitle.Text = zhAll ? "云告警推送" : "Cloud Alert Push";
        NotifyProviderLabel.Text = zhAll ? "提供商" : "Provider";
        NotifyWebhookLabel.Text = zhAll ? "Webhook 地址" : "Webhook URL";
        NotifySecretLabel.Text = zhAll ? "加签密钥（可选）" : "Signing secret (optional)";
        NotifyTokenLabel.Text = zhAll ? "Bearer Token（可选）" : "Bearer token (optional)";
        NotifySendButton.Content = zhAll ? "发送告警" : "Send Alert";
        NotifyHintText.Text = zhAll
            ? "支持钉钉、企业微信、飞书/Lark、Slack、Microsoft Teams 与通用 Webhook；告警发送当前模式与计数摘要，密钥不落盘、不写日志。"
            : "Supports DingTalk, WeCom, Feishu/Lark, Slack, Microsoft Teams and generic webhooks. Sends the current mode/counter summary; secrets are never persisted or logged.";
        SectionInferenceTitle.Text = zhAll ? "云视觉推理" : "Cloud Vision Inference";
        InferenceProtocolLabel.Text = zhAll ? "协议" : "Protocol";
        InferenceEndpointLabel.Text = zhAll ? "Endpoint 地址" : "Endpoint URL";
        InferenceModelLabel.Text = zhAll ? "模型" : "Model";
        InferenceInputSizeLabel.Text = zhAll ? "输入尺寸 px" : "Input px";
        InferenceLabelsLabel.Text = zhAll ? "类别标签（逗号分隔）" : "Labels (comma-separated)";
        InferenceTokenLabel.Text = zhAll ? "API Token（可选）" : "API token (optional)";
        InferenceRunButton.Content = zhAll ? "运行云推理" : "Run Cloud Inference";
        InferenceProtocolKserveItem.Content = zhAll ? "KServe v2 / Triton" : "KServe v2 / Triton";
        InferenceProtocolGenericItem.Content = zhAll ? "通用 JSON（base64 图片）" : "Generic JSON (base64 image)";
        InferenceHintText.Text = zhAll
            ? "KServe v2 适用于 Triton / KServe / OVMS 等标准端点（自动 NCHW 预处理并取 top-1）；通用 JSON 发送 {model,image_base64,image_mime}。"
            : "KServe v2 targets Triton / KServe / OVMS endpoints (NCHW preprocessing + top-1); Generic JSON posts {model,image_base64,image_mime}.";

        bool anyConnected = _s3Connected || _iotConnected || _lambdaConnected;
        CloudOverallStatus.Text = anyConnected ? t.StatusConnected : t.StatusServicesNotInit;
        CloudOverallStatus.Foreground = anyConnected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("TextMutedBrush");

        if (_uploadsEmpty) S3UploadListText.Text = t.NoUploads;
    }

    public void SetS3Status(bool connected, string text)
    {
        _s3Connected = connected;
        S3StatusDot.Fill = connected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("TextMutedBrush");

        S3StatusText.Text = text;
        CloudUploadScreenshotButton.IsEnabled = connected;
    }

    public void SetIoTStatus(bool connected, string text)
    {
        _iotConnected = connected;
        IoTStatusDot.Fill = connected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("TextMutedBrush");

        IoTStatusText.Text = text;
        CloudAlertButton.IsEnabled = connected;
        CloudPublishStatsButton.IsEnabled = connected;
    }

    public void SetLambdaStatus(bool connected, string text)
    {
        _lambdaConnected = connected;
        LambdaStatusDot.Fill = connected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("TextMutedBrush");

        LambdaStatusText.Text = text;
        LambdaInvokeButton.IsEnabled = connected;
    }

    public void SetCloudOverallStatus(string text)
    {
        CloudOverallStatus.Text = text;

        // 用 _s3Connected/_iotConnected/_lambdaConnected 字段判断，
        // 不要拿指示点的 Fill 去和 FindResource 的结果做引用比较：
        // 主题切换会替换资源字典里的画刷实例，引用比较必然失配，
        // 导致服务明明已连接却显示成未连接。
        bool anyConnected = _s3Connected || _iotConnected || _lambdaConnected;

        CloudOverallStatus.Foreground = anyConnected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("TextMutedBrush");
    }

    public void AddUploadRecord(string key)
    {
        _uploadsEmpty = false;
        _uploadHistory.Insert(0, key);
        if (_uploadHistory.Count > 20)
            _uploadHistory.RemoveRange(20, _uploadHistory.Count - 20);

        S3UploadListText.Text = string.Join("\n", _uploadHistory);
        S3UploadListText.Foreground = (Brush)FindResource("TextSecondaryBrush");
    }

    // ── Event Handlers ───────────────────────────────────────────────

    private void CloudInitButton_Click(object sender, RoutedEventArgs e)
    {
        InitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloudUploadScreenshotButton_Click(object sender, RoutedEventArgs e)
    {
        UploadScreenshotRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloudAlertButton_Click(object sender, RoutedEventArgs e)
    {
        SendAlertRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloudPublishStatsButton_Click(object sender, RoutedEventArgs e)
    {
        PublishStatsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void LambdaInvokeButton_Click(object sender, RoutedEventArgs e)
    {
        LambdaInvokeRequested?.Invoke(this, EventArgs.Empty);
    }
}
