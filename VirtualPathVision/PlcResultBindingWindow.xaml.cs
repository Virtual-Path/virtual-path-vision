using System;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VirtualPathVision.Industrial.Plc;

namespace VirtualPathVision;

/// <summary>
/// Modal dialog for the PLC result binding panel: editable binding grid (PASS / NG / RECHECK and
/// optional READY latch, order-id words, SN word range), "Publish result" and "Read back"
/// buttons backed by <see cref="PlcResultBindingController"/> (which drives
/// <see cref="PlcResultPublisher"/> / <see cref="InspectionPlcBinding"/> against the connected PLC
/// client, or a private in-memory PLC simulator when no client is connected).
/// </summary>
public partial class PlcResultBindingWindow : Window
{
    private readonly PlcResultBindingController _controller;
    private readonly string? _clientLabel;
    private bool _busy;

    public PlcResultBindingWindow(IPlcClient? plcClient = null, string? clientLabel = null)
    {
        InitializeComponent();
        _controller = new PlcResultBindingController(plcClient);
        _clientLabel = string.IsNullOrWhiteSpace(clientLabel) ? null : clientLabel;
        Closed += (_, _) => _controller.Dispose();

        LoadFields();
        RefreshTexts();
    }

    private void LoadFields()
    {
        PassPointTextBox.Text = _controller.PassPoint;
        NgPointTextBox.Text = _controller.NgPoint;
        RecheckPointTextBox.Text = _controller.RecheckPoint;
        ReadyPointTextBox.Text = _controller.ReadyPoint;
        OrderLowPointTextBox.Text = _controller.OrderIdLowPoint;
        OrderHighPointTextBox.Text = _controller.OrderIdHighPoint;
        SnStartPointTextBox.Text = _controller.SnStartPoint;
        SnWordCountTextBox.Text = _controller.SnWordCount;
    }

    private void CollectFields()
    {
        _controller.PassPoint = PassPointTextBox.Text;
        _controller.NgPoint = NgPointTextBox.Text;
        _controller.RecheckPoint = RecheckPointTextBox.Text;
        _controller.ReadyPoint = ReadyPointTextBox.Text;
        _controller.OrderIdLowPoint = OrderLowPointTextBox.Text;
        _controller.OrderIdHighPoint = OrderHighPointTextBox.Text;
        _controller.SnStartPoint = SnStartPointTextBox.Text;
        _controller.SnWordCount = SnWordCountTextBox.Text;
    }

    private void RefreshTexts()
    {
        var t = TranslationService.Instance;

        DialogTitle.Text = t.PlcBindTitle;
        SubtitleText.Text = t.PlcBindSubtitle;
        ColSignalText.Text = t.PlcBindColSignal;
        ColPointText.Text = t.PlcBindColPoint;
        ColTypeText.Text = t.PlcBindColType;
        ColValueText.Text = t.PlcBindColValue;

        PassTypeText.Text = t.PlcBindTypeBit;
        NgTypeText.Text = t.PlcBindTypeBit;
        RecheckTypeText.Text = t.PlcBindTypeBit;
        ReadyTypeText.Text = t.PlcBindTypeBit;
        OrderLowTypeText.Text = t.PlcBindTypeWord;
        OrderHighTypeText.Text = t.PlcBindTypeWord;
        SnStartTypeText.Text = t.PlcBindTypeWord;

        PassValueText.Text = t.PlcBindValueActive;
        NgValueText.Text = t.PlcBindValueActive;
        RecheckValueText.Text = t.PlcBindValueActive;
        ReadyValueText.Text = t.PlcBindValueActive;
        SignalReadyText.Text = t.PlcBindSignalReady;
        SignalOrderLowText.Text = t.PlcBindSignalOrderLow;
        SignalOrderHighText.Text = t.PlcBindSignalOrderHigh;
        SignalSnText.Text = t.PlcBindSignalSn;
        SignalSnCountText.Text = t.PlcBindSignalSnCount;
        OrderLowValueText.Text = t.PlcBindValueLow;
        OrderHighValueText.Text = t.PlcBindValueHigh;
        SnStartValueText.Text = t.PlcBindValueSn;

        HintPointsText.Text = t.PlcBindHintPoints;
        PublishTitleText.Text = t.PlcBindPublishTitle;
        VerdictLabel.Text = t.PlcBindVerdict;
        OrderIdLabel.Text = t.PlcBindOrderId;
        SnLabel.Text = t.PlcBindSn;
        PublishButton.Content = t.PlcBindPublish;
        ReadBackButton.Content = t.PlcBindReadBack;
        CloseButton.Content = t.PlcBindClose;
        OutputTitleText.Text = t.PlcBindOutputTitle;

        string client = _clientLabel ?? (_controller.IsStandalone ? t.PlcBindLocalClient : _controller.ClientDescription);
        ClientText.Text = t.PlcBindClientPrefix + client;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        PublishButton.IsEnabled = !busy;
        ReadBackButton.IsEnabled = !busy;
    }

    private void SetOutput(string text, bool error)
    {
        OutputTextBox.Text = text;
        OutputTextBox.Foreground = (Brush)FindResource(error ? "DangerBrush" : "TextSecondaryBrush");
    }

    /// <summary>Keeps async click-handler continuations on this window's dispatcher.</summary>
    private void EnsureDispatcherContext()
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
    }

    private async void PublishButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureDispatcherContext();
        if (_busy) return;
        CollectFields();

        InspectionVerdict verdict = VerdictComboBox.SelectedIndex == 1
            ? InspectionVerdict.Ng
            : VerdictComboBox.SelectedIndex == 2
                ? InspectionVerdict.Recheck
                : InspectionVerdict.Pass;

        long? orderId = null;
        string orderText = OrderIdTextBox.Text.Trim();
        if (orderText.Length > 0)
        {
            if (!long.TryParse(orderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) || parsed < 0)
            {
                SetOutput(TranslationService.Instance.PlcBindOrderId + ": " + orderText, true);
                return;
            }
            orderId = parsed;
        }

        string? sn = string.IsNullOrWhiteSpace(SnTextBox.Text) ? null : SnTextBox.Text.Trim();

        SetBusy(true);
        try
        {
            PlcPublishedResult result = await _controller.PublishAsync(verdict, orderId, sn);
            SetOutput(PlcResultBindingController.Describe(result), false);
        }
        catch (Exception ex)
        {
            SetOutput(ex.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ReadBackButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureDispatcherContext();
        if (_busy) return;
        CollectFields();
        SetBusy(true);
        try
        {
            PlcResultReadback readback = await _controller.ReadBackAsync();
            SetOutput(PlcResultBindingController.Describe(readback), false);
        }
        catch (Exception ex)
        {
            SetOutput(ex.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
