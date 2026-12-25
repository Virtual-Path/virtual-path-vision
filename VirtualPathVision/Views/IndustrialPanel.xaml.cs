using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VirtualPathVision.Views;

/// <summary>
/// 工业通讯面板：Modbus TCP 与 OPC-UA 的连通性/读写、条码枪来源配置、工单报工。
/// </summary>
/// <remarks>
/// <para>纯视图层：所有按钮点击都只抛事件，由 MainWindow 转给
/// <c>ModbusTcpDriver</c> / <c>OpcUaDriver</c> / 扫码驱动 / 报工服务。
/// 驱动侧的状态通过 <c>Set*State</c> 与 <c>Update*Result</c> 回写。</para>
/// <para>面板在窄窗口下把 2×2 卡片重排成单列，改动 XAML 的 Grid 行/列编号时
/// 必须同步修改 <see cref="IndustrialPanel_SizeChanged"/>，两处是硬编码耦合的。</para>
/// </remarks>
public partial class IndustrialPanel : UserControl
{
    // ── Exposed Elements ─────────────────────────────────────────────
    // XAML 生成字段是 internal，主窗口跨文件访问只能走这些只读属性。

    // Modbus TCP
    public Ellipse ModbusStatusDotEl => ModbusStatusDot;
    public TextBlock ModbusStatusTextEl => ModbusStatusText;
    public TextBox ModbusIpTextBoxEl => ModbusIpTextBox;
    public TextBox ModbusPortTextBoxEl => ModbusPortTextBox;
    public TextBox ModbusUnitTextBoxEl => ModbusUnitTextBox;
    public Button ModbusConnectButtonEl => ModbusConnectButton;
    public Button ModbusDisconnectButtonEl => ModbusDisconnectButton;
    public TextBox ModbusAddrTextBoxEl => ModbusAddrTextBox;
    public TextBox ModbusValueTextBoxEl => ModbusValueTextBox;
    public Button ModbusReadButtonEl => ModbusReadButton;
    public Button ModbusWriteButtonEl => ModbusWriteButton;
    public TextBlock ModbusResultTextEl => ModbusResultText;
    public ComboBox ModbusFormatComboBoxEl => ModbusFormatComboBox;
    public ComboBox ModbusOrderComboBoxEl => ModbusOrderComboBox;

    // OPC-UA
    public Ellipse OpcUaStatusDotEl => OpcUaStatusDot;
    public TextBlock OpcUaStatusTextEl => OpcUaStatusText;
    public TextBox OpcUaEndpointTextBoxEl => OpcUaEndpointTextBox;
    public Button OpcUaConnectButtonEl => OpcUaConnectButton;
    public Button OpcUaDisconnectButtonEl => OpcUaDisconnectButton;
    public TextBox OpcUaNodeTextBoxEl => OpcUaNodeTextBox;
    public TextBox OpcUaValueTextBoxEl => OpcUaValueTextBox;
    public Button OpcUaReadButtonEl => OpcUaReadButton;
    public Button OpcUaWriteButtonEl => OpcUaWriteButton;
    public TextBlock OpcUaResultTextEl => OpcUaResultText;
    public TextBox OpcUaUsernameTextBoxEl => OpcUaUsernameTextBox;
    public PasswordBox OpcUaPasswordBoxEl => OpcUaPasswordBox;
    public ComboBox OpcUaSecurityPolicyComboBoxEl => OpcUaSecurityPolicyComboBox;
    public ComboBox OpcUaSecurityModeComboBoxEl => OpcUaSecurityModeComboBox;

    // Barcode Scanner
    public ComboBox ScanSourceComboBoxEl => ScanSourceComboBox;
    public Border SerialScanPanelEl => SerialScanPanel;
    public ComboBox SerialPortComboBoxEl => SerialPortComboBox;
    public ComboBox SerialBaudComboBoxEl => SerialBaudComboBox;
    public Button SerialToggleButtonEl => SerialToggleButton;
    public Border TcpScanPanelEl => TcpScanPanel;
    public TextBox TcpScanPortTextBoxEl => TcpScanPortTextBox;
    public Button TcpToggleButtonEl => TcpToggleButton;

    // PLC Recipe / Alarm
    public ComboBox PlcProtocolComboBoxEl => PlcProtocolComboBox;
    public Ellipse PlcStatusDotEl => PlcStatusDot;
    public TextBlock PlcStatusTextEl => PlcStatusText;
    public TextBox PlcIpTextBoxEl => PlcIpTextBox;
    public TextBox PlcPortTextBoxEl => PlcPortTextBox;
    public TextBox PlcRackTextBoxEl => PlcRackTextBox;
    public TextBox PlcSlotTextBoxEl => PlcSlotTextBox;
    public ComboBox PlcCpuComboBoxEl => PlcCpuComboBox;
    public TextBox PlcRecipeIdTextBoxEl => PlcRecipeIdTextBox;
    public TextBox PlcRecipeVersionTextBoxEl => PlcRecipeVersionTextBox;
    public TextBox PlcParamsTextBoxEl => PlcParamsTextBox;
    public Button PlcConnectButtonEl => PlcConnectButton;
    public Button PlcDisconnectButtonEl => PlcDisconnectButton;
    public Button PlcDownloadButtonEl => PlcDownloadButton;
    public Button PlcReadBackButtonEl => PlcReadBackButton;
    public Button PlcReadAlarmsButtonEl => PlcReadAlarmsButton;
    public Button PlcHeartbeatButtonEl => PlcHeartbeatButton;
    public TextBlock PlcResultTextEl => PlcResultText;
    public TextBlock PlcAlarmTextEl => PlcAlarmText;
    public TextBlock PlcHeartbeatTextEl => PlcHeartbeatText;
    public CheckBox PlcSimulateNgCheckBoxEl => PlcSimulateNgCheckBox;
    public Button PlcSeedAlarmButtonEl => PlcSeedAlarmButton;
    public Button PlcResultBindingButtonEl => PlcResultBindingButton;

    // Work Report
    public TextBox WorkOrderTextBoxEl => WorkOrderTextBox;
    public CheckBox CameraReportCheckBoxEl => CameraReportCheckBox;
    public TextBox PlcRegisterTextBoxEl => PlcRegisterTextBox;
    public CheckBox ModbusLinkCheckBoxEl => ModbusLinkCheckBox;
    public TextBlock TodayCountTextBlockEl => TodayCountTextBlock;
    public TextBlock LastBarcodeTextBlockEl => LastBarcodeTextBlock;
    public ListBox ReportListBoxEl => ReportListBox;
    public Button ExportCsvButtonEl => ExportCsvButton;
    public Button ClearReportButtonEl => ClearReportButton;

    // ── Events ───────────────────────────────────────────────────────

    public event EventHandler? ModbusConnectRequested;
    public event EventHandler? ModbusDisconnectRequested;
    public event EventHandler? ModbusReadRequested;
    public event EventHandler? ModbusWriteRequested;

    public event EventHandler? OpcUaConnectRequested;
    public event EventHandler? OpcUaDisconnectRequested;
    public event EventHandler? OpcUaReadRequested;
    public event EventHandler? OpcUaWriteRequested;

    public event EventHandler? SerialToggleRequested;
    public event EventHandler? TcpToggleRequested;

    public event EventHandler? ExportCsvRequested;
    public event EventHandler? ClearReportRequested;

    public event Action<int>? ScanSourceChanged;

    public event EventHandler? PlcConnectRequested;
    public event EventHandler? PlcDisconnectRequested;
    public event EventHandler? PlcDownloadRequested;
    public event EventHandler? PlcReadBackRequested;
    public event EventHandler? PlcReadAlarmsRequested;
    public event EventHandler? PlcHeartbeatRequested;
    public event EventHandler? PlcSeedAlarmRequested;
    public event EventHandler? PlcResultBindingRequested;

    // ── Constructor ──────────────────────────────────────────────────

    public IndustrialPanel()
    {
        InitializeComponent();

        ModbusConnectButton.Click += (_, _) => ModbusConnectRequested?.Invoke(this, EventArgs.Empty);
        ModbusDisconnectButton.Click += (_, _) => ModbusDisconnectRequested?.Invoke(this, EventArgs.Empty);
        ModbusReadButton.Click += (_, _) => ModbusReadRequested?.Invoke(this, EventArgs.Empty);
        ModbusWriteButton.Click += (_, _) => ModbusWriteRequested?.Invoke(this, EventArgs.Empty);

        OpcUaConnectButton.Click += (_, _) => OpcUaConnectRequested?.Invoke(this, EventArgs.Empty);
        OpcUaDisconnectButton.Click += (_, _) => OpcUaDisconnectRequested?.Invoke(this, EventArgs.Empty);
        OpcUaReadButton.Click += (_, _) => OpcUaReadRequested?.Invoke(this, EventArgs.Empty);
        OpcUaWriteButton.Click += (_, _) => OpcUaWriteRequested?.Invoke(this, EventArgs.Empty);

        SerialToggleButton.Click += (_, _) => SerialToggleRequested?.Invoke(this, EventArgs.Empty);
        TcpToggleButton.Click += (_, _) => TcpToggleRequested?.Invoke(this, EventArgs.Empty);

        ExportCsvButton.Click += (_, _) => ExportCsvRequested?.Invoke(this, EventArgs.Empty);
        ClearReportButton.Click += (_, _) => ClearReportRequested?.Invoke(this, EventArgs.Empty);

        PlcConnectButton.Click += (_, _) => PlcConnectRequested?.Invoke(this, EventArgs.Empty);
        PlcDisconnectButton.Click += (_, _) => PlcDisconnectRequested?.Invoke(this, EventArgs.Empty);
        PlcDownloadButton.Click += (_, _) => PlcDownloadRequested?.Invoke(this, EventArgs.Empty);
        PlcReadBackButton.Click += (_, _) => PlcReadBackRequested?.Invoke(this, EventArgs.Empty);
        PlcReadAlarmsButton.Click += (_, _) => PlcReadAlarmsRequested?.Invoke(this, EventArgs.Empty);
        PlcHeartbeatButton.Click += (_, _) => PlcHeartbeatRequested?.Invoke(this, EventArgs.Empty);
        PlcSeedAlarmButton.Click += (_, _) => PlcSeedAlarmRequested?.Invoke(this, EventArgs.Empty);
        PlcResultBindingButton.Click += (_, _) => PlcResultBindingRequested?.Invoke(this, EventArgs.Empty);
        PlcProtocolComboBox.SelectionChanged += PlcProtocolComboBox_SelectionChanged;

        ScanSourceComboBox.SelectionChanged += ScanSourceComboBox_SelectionChanged;

        SizeChanged += IndustrialPanel_SizeChanged;
    }

    /// <summary>自适应：窄窗口时 2×2 卡片改为单列堆叠。</summary>
    private void PlcProtocolComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PlcIpLabel is null) return;

        UpdatePlcFieldLabels();
        if (PlcProtocolComboBox.SelectedIndex == 2)
        {
            PlcIpTextBox.Text = "COM1";
            PlcPortTextBox.Text = "9600";
            PlcRackTextBox.Text = "1";
            PlcSlotTextBox.Text = "None";
        }
        else
        {
            PlcIpTextBox.Text = "127.0.0.1";
            PlcPortTextBox.Text = "102";
            PlcRackTextBox.Text = "0";
            PlcSlotTextBox.Text = "0";
        }
    }

    private void UpdatePlcFieldLabels()
    {
        var t = TranslationService.Instance;
        bool rtu = PlcProtocolComboBox.SelectedIndex == 2;
        PlcIpLabel.Text = rtu ? t.PlcComPort : t.PlcIp;
        PlcPortLabel.Text = rtu ? t.PlcBaud : t.PlcPort;
        PlcRackLabel.Text = rtu ? t.PlcUnitId : t.PlcRack;
        PlcSlotLabel.Text = rtu ? t.PlcParity : t.PlcSlot;
        bool zh = TranslationService.Instance.CurrentLanguage
            .StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        PlcCpuLabel.Text = zh ? "CPU 型号" : "CPU type";
        PlcCpuPanel.Visibility = PlcProtocolComboBox.SelectedIndex == 1
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void IndustrialPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 980;
        if (narrow)
        {
            IndCol2.Width = new GridLength(0);
            IndGutterCol.Width = new GridLength(0);
            IndGutterRow3.Height = new GridLength(12);
            IndRow4.Height = GridLength.Auto;
            IndGutterRow5.Height = new GridLength(12);
            IndRow6.Height = GridLength.Auto;

            Grid.SetColumn(OpcCard, 0); Grid.SetRow(OpcCard, 2);
            Grid.SetColumn(BarcodeCard, 0); Grid.SetRow(BarcodeCard, 4);
            Grid.SetColumn(ReportCard, 0); Grid.SetRow(ReportCard, 6);
        }
        else
        {
            IndCol2.Width = new GridLength(1, GridUnitType.Star);
            IndGutterCol.Width = new GridLength(12);
            IndGutterRow3.Height = new GridLength(0);
            IndRow4.Height = new GridLength(0);
            IndGutterRow5.Height = new GridLength(0);
            IndRow6.Height = new GridLength(0);

            Grid.SetColumn(OpcCard, 2); Grid.SetRow(OpcCard, 0);
            Grid.SetColumn(BarcodeCard, 0); Grid.SetRow(BarcodeCard, 2);
            Grid.SetColumn(ReportCard, 2); Grid.SetRow(ReportCard, 2);
        }
    }

    // ── Public Methods ───────────────────────────────────────────────

    /// <summary>按当前语言重刷分节标题、字段标签与按钮文案。</summary>
    public void RefreshTexts()
    {
        var t = TranslationService.Instance;
        LineCard.RefreshTexts();
        ModbusConnectButton.Content = t.Connect;
        ModbusDisconnectButton.Content = t.Disconnect;
        ModbusReadButton.Content = t.Read;
        ModbusWriteButton.Content = t.Write;
        OpcUaConnectButton.Content = t.Connect;
        OpcUaDisconnectButton.Content = t.Disconnect;
        OpcUaReadButton.Content = t.Read;
        OpcUaWriteButton.Content = t.Write;
        SerialToggleButton.Content = t.Start;
        TcpToggleButton.Content = t.Start;
        ExportCsvButton.Content = t.ExportCsv;
        ClearReportButton.Content = t.ClearLog;
        PlcConnectButton.Content = t.Connect;
        PlcDisconnectButton.Content = t.Disconnect;
        PlcDownloadButton.Content = t.PlcDownload;
        PlcReadBackButton.Content = t.PlcReadBack;
        PlcReadAlarmsButton.Content = t.PlcReadAlarms;
        PlcHeartbeatButton.Content = t.PlcHeartbeat;
        PlcSimulateNgCheckBox.Content = t.PlcSimulateNg;
        PlcSeedAlarmButton.Content = t.PlcSeedAlarm;
        PlcResultBindingButton.Content = t.PlcBindButton;
        SectionPlcTitle.Text = t.PlcSectionTitle;
        PlcProtocolLabel.Text = t.PlcProtocol;
        PlcSimulatorItem.Content = t.PlcSimulator;
        PlcS7Item.Content = t.PlcS7;
        PlcRtuItem.Content = t.PlcRtu;
        PlcRecipeIdLabel.Text = t.PlcRecipeId;
        PlcVersionLabel.Text = t.PlcVersion;
        PlcParametersLabel.Text = t.PlcParameters;
        UpdatePlcFieldLabels();

        SectionModbusTitle.Text = t.SectionModbusTCP;
        SectionOPCUATitle.Text = t.SectionOPCUA;
        SectionBarcodeTitle.Text = t.SectionBarcodeScanner;
        SectionReportTitle.Text = t.SectionWorkReport;

        // 字段标签
        ModbusIpLabel.Text = t.FieldIPAddress;
        ModbusPortLabel.Text = t.FieldPort;
        ModbusUnitLabel.Text = t.FieldUnitID;
        ModbusAddrLabel.Text = t.FieldRegisterAddress;
        ModbusValueLabel.Text = t.Value;
        OpcUaEndpointLabel.Text = t.EndpointUrl;
        OpcUaNodeLabel.Text = t.FieldNodeID;
        OpcUaValueLabel.Text = t.Value;

        bool zh = TranslationService.Instance.CurrentLanguage
            .StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        ModbusFormatLabel.Text = zh ? "寄存器格式" : "Register format";
        ModbusOrderLabel.Text = zh ? "32 位字节序" : "32-bit byte order";
        OpcUaUsernameLabel.Text = zh ? "用户名" : "Username";
        OpcUaPasswordLabel.Text = zh ? "密码" : "Password";
        OpcUaSecurityPolicyLabel.Text = zh ? "安全策略" : "Security policy";
        OpcUaSecurityModeLabel.Text = zh ? "安全模式" : "Security mode";
        ScanSourceLabel.Text = t.FieldScanSource;
        SerialConfigLabel.Text = t.SerialConfig;
        SerialPortLabel.Text = t.FieldPort;
        BaudRateLabel.Text = t.FieldBaudRate;
        TcpConfigLabel.Text = t.TCPConfig;
        TcpPortLabel.Text = t.FieldPort;
        WorkOrderLabel.Text = t.FieldWorkOrder;
        PlcRegisterLabel.Text = t.FieldPLCRegister;
        TodayCountLabel.Text = t.FieldTodayCount;
        LastBarcodeLabel.Text = t.FieldLastBarcode;
    }

    /// <summary>刷新 Modbus 指示灯、状态文本与连接/断开按钮的可用性。</summary>
    public void SetModbusState(bool connected, string statusText)
    {
        ModbusStatusDot.Fill = connected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("TextMutedBrush");

        ModbusStatusText.Text = statusText;
        ModbusConnectButton.IsEnabled = !connected;
        ModbusDisconnectButton.IsEnabled = connected;
    }

    /// <summary>刷新 OPC-UA 指示灯、状态文本与连接/断开按钮的可用性。</summary>
    public void SetOpcUaState(bool connected, string statusText)
    {
        OpcUaStatusDot.Fill = connected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("TextMutedBrush");

        OpcUaStatusText.Text = statusText;
        OpcUaConnectButton.IsEnabled = !connected;
        OpcUaDisconnectButton.IsEnabled = connected;
    }

    /// <summary>写回最近一次 Modbus 读/写的结果文本。</summary>
    public void UpdateModbusResult(string text)
    {
        ModbusResultText.Text = text;
        if (!string.IsNullOrEmpty(text))
            ModbusResultText.Foreground = (Brush)FindResource("TextSecondaryBrush");
    }

    /// <summary>写回最近一次 OPC-UA 读/写的结果文本。</summary>
    public void UpdateOpcUaResult(string text)
    {
        OpcUaResultText.Text = text;
        if (!string.IsNullOrEmpty(text))
            OpcUaResultText.Foreground = (Brush)FindResource("TextSecondaryBrush");
    }

    /// <summary>Updates the PLC connection indicator and command buttons.</summary>
    public void SetPlcState(bool connected, string statusText)
    {
        PlcStatusDot.Fill = connected
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("TextMutedBrush");
        PlcStatusText.Text = statusText;
        PlcConnectButton.IsEnabled = !connected;
        PlcDisconnectButton.IsEnabled = connected;
        PlcDownloadButton.IsEnabled = connected;
        PlcReadBackButton.IsEnabled = connected;
        PlcReadAlarmsButton.IsEnabled = connected;
        PlcHeartbeatButton.IsEnabled = connected;
        PlcSeedAlarmButton.IsEnabled = connected;
    }

    public void UpdatePlcResult(string text) => PlcResultText.Text = text;

    public void UpdatePlcAlarms(string text) => PlcAlarmText.Text = text;

    public void UpdatePlcHeartbeat(string text) => PlcHeartbeatText.Text = text;

    public void UpdateReportStats(int todayCount, string lastBarcode)
    {
        var t = TranslationService.Instance;
        TodayCountTextBlock.Text = todayCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // 旧实现硬编码英文占位符 "--"，从不随语言切换
        LastBarcodeTextBlock.Text = string.IsNullOrEmpty(lastBarcode)
            ? (t.NoBarcodeYet ?? "--")
            : lastBarcode;
    }

    public void SetSerialPortNames(string[] ports)
    {
        SerialPortComboBox.Items.Clear();
        foreach (var port in ports)
        {
            SerialPortComboBox.Items.Add(new ComboBoxItem
            {
                Content = port,
                Style = (Style)FindResource("GlassComboBoxItem")
            });
        }
        if (SerialPortComboBox.Items.Count > 0)
            SerialPortComboBox.SelectedIndex = 0;
    }

    public void SetSerialBaudRates(string[] rates)
    {
        SerialBaudComboBox.Items.Clear();
        foreach (var rate in rates)
        {
            SerialBaudComboBox.Items.Add(new ComboBoxItem
            {
                Content = rate,
                Style = (Style)FindResource("GlassComboBoxItem")
            });
        }
        if (SerialBaudComboBox.Items.Count > 0)
            SerialBaudComboBox.SelectedIndex = 0;
    }

    // ── Event Handlers ───────────────────────────────────────────────

    private void ScanSourceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SerialScanPanel == null || TcpScanPanel == null) return;
        int index = ScanSourceComboBox.SelectedIndex;

        SerialScanPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        TcpScanPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;

        ScanSourceChanged?.Invoke(index);
    }
}
