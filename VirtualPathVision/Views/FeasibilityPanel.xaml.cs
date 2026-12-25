using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VirtualPathVision.Feasibility;

namespace VirtualPathVision.Views;

/// <summary>
/// Quality feasibility panel (<c>质量可行性</c>): request form for <see cref="FeasibilityRequest"/>,
/// Run / Cancel with busy state, report summary (feasible badge, rates, defect-type breakdown,
/// notes, evidence files with Open buttons) and "Save report JSON".
/// All request building / execution logic lives in <see cref="FeasibilityPanelController"/>; this
/// file is view-only glue.
/// </summary>
public partial class FeasibilityPanel : UserControl
{
    private sealed class BreakdownRow
    {
        public string DefectType { get; init; } = "";
        public int Total { get; init; }
        public int Detected { get; init; }
        public string Rate { get; init; } = "";
    }

    private sealed class EvidenceRow
    {
        public string Path { get; init; } = "";
        public string DisplayName { get; init; } = "";
    }

    private enum StatusKind
    {
        Idle,
        Running,
        Done,
        Cancelled,
        Error,
        Saved,
        FileMissing
    }

    private FeasibilityRunService? _service;
    private FeasibilityPanelController? _controller;
    private FeasibilityReport? _lastReport;
    private StatusKind _statusKind = StatusKind.Idle;
    private string _statusDetail = "";

    public FeasibilityPanel()
    {
        InitializeComponent();
        SourceComboBox.SelectedIndex = 0;
        ApplyDefaults();
        UpdateSourceVisibility();
        RefreshTexts();
    }

    /// <summary>
    /// Shares a feasibility run service (for example <c>IntegrationHub.Feasibility</c> so panel runs
    /// also show up under <c>GET /api/v1/feasibility</c>). Safe to call before or after any run.
    /// </summary>
    public void AttachService(FeasibilityRunService service)
    {
        _service = service;
        _controller = null;
    }

    private FeasibilityPanelController EnsureController()
    {
        return _controller ??= new FeasibilityPanelController(
            _service ?? new FeasibilityRunService(new FeasibilityValidator(new FeasibilityOptions())));
    }

    /// <summary>Cancels an in-flight validation run when the main window closes.</summary>
    public void Shutdown()
    {
        try { _controller?.Cancel(); } catch { /* window is closing */ }
    }

    private void ApplyDefaults()
    {
        CameraUrlTextBox.Text = "http://127.0.0.1:8080";
        LiveLabelsTextBox.Text = "";
        DatasetDirTextBox.Text = "";
        ProfileTextBox.Text = "";
        DefectTypesTextBox.Text = "scratch, spot, stain";
        MinSizeTextBox.Text = "0.4";
        MaxSizeTextBox.Text = "2.0";
        SampleCountTextBox.Text = "30";
        SeedTextBox.Text = "42";
        MinDetectionRateTextBox.Text = "0.9";
        MaxFprTextBox.Text = "0.05";
        ScenarioIdTextBox.Text = "";
        ProductIdTextBox.Text = "";
    }

    private void CollectForm(FeasibilityPanelController controller)
    {
        controller.SourceMode = SourceComboBox.SelectedIndex == 1
            ? FeasibilityPanelController.SourceCameraBridge
            : SourceComboBox.SelectedIndex == 2
                ? FeasibilityPanelController.SourceDataset
                : FeasibilityPanelController.SourceSynthetic;
        controller.CameraBaseUrl = CameraUrlTextBox.Text;
        controller.LiveLabels = LiveLabelsTextBox.Text;
        controller.DatasetDir = DatasetDirTextBox.Text;
        controller.AlgorithmProfile = ProfileTextBox.Text;
        controller.DefectTypes = DefectTypesTextBox.Text;
        controller.MinSizeMm = MinSizeTextBox.Text;
        controller.MaxSizeMm = MaxSizeTextBox.Text;
        controller.SampleCount = SampleCountTextBox.Text;
        controller.Seed = SeedTextBox.Text;
        controller.MinDetectionRate = MinDetectionRateTextBox.Text;
        controller.MaxFalsePositiveRate = MaxFprTextBox.Text;
        controller.ScenarioId = ScenarioIdTextBox.Text;
        controller.ProductId = ProductIdTextBox.Text;
    }

    // ───────────────────────────── localization ─────────────────────────────

    public void RefreshTexts()
    {
        var t = TranslationService.Instance;

        TitleText.Text = t.FeasTitle;
        SubtitleText.Text = t.FeasSubtitle;
        RequestTitleText.Text = t.FeasRequestTitle;
        SourceLabel.Text = t.FeasSourceLabel;
        SourceSyntheticItem.Content = t.FeasSourceSynthetic;
        SourceCameraItem.Content = t.FeasSourceCameraBridge;
        SourceDatasetItem.Content = t.FeasSourceDataset;
        CameraUrlLabel.Text = t.FeasCameraUrlLabel;
        LiveLabelsLabel.Text = t.FeasLiveLabelsLabel;
        LiveLabelsHint.Text = t.FeasLiveLabelsHint;
        DatasetDirLabel.Text = t.FeasDatasetDirLabel;
        BrowseButton.Content = t.FeasBrowse;
        ProfileLabel.Text = t.FeasProfileLabel;
        DefectTypesLabel.Text = t.FeasDefectTypesLabel;
        MinSizeLabel.Text = t.FeasMinSizeLabel;
        MaxSizeLabel.Text = t.FeasMaxSizeLabel;
        SampleCountLabel.Text = t.FeasSampleCountLabel;
        SeedLabel.Text = t.FeasSeedLabel;
        MinDetectionRateLabel.Text = t.FeasMinDetectionRateLabel;
        MaxFprLabel.Text = t.FeasMaxFprLabel;
        ScenarioIdLabel.Text = t.FeasScenarioIdLabel;
        ProductIdLabel.Text = t.FeasProductIdLabel;
        RunButton.Content = t.FeasRun;
        CancelButton.Content = t.FeasCancel;
        SaveReportButton.Content = t.FeasSaveReport;

        ResultTitleText.Text = t.FeasResultTitle;
        EmptyHintText.Text = t.FeasEmptyResultHint;
        MetricSamplesLabel.Text = t.FeasMetricSamples;
        MetricDetectionLabel.Text = t.FeasMetricDetectionRate;
        MetricFprLabel.Text = t.FeasMetricFpr;
        MetricMinSizeLabel.Text = t.FeasMetricMinSize;
        MetricProfileLabel.Text = t.FeasMetricProfile;
        MetricCameraLabel.Text = t.FeasMetricCamera;
        MetricGeneratedLabel.Text = t.FeasMetricGeneratedAt;
        BreakdownTitleText.Text = t.FeasBreakdownTitle;
        ColTypeText.Text = t.FeasColType;
        ColTotalText.Text = t.FeasColTotal;
        ColDetectedText.Text = t.FeasColDetected;
        ColRateText.Text = t.FeasColRate;
        BreakdownEmptyText.Text = t.FeasNoBreakdown;
        NotesTitleText.Text = t.FeasNotesTitle;
        EvidenceTitleText.Text = t.FeasEvidenceTitle;
        EvidenceEmptyText.Text = t.FeasEvidenceEmpty;

        if (_lastReport != null)
            RenderReport(_lastReport);
        else
            RenderBadge(null);
        RenderStatus();
    }

    // ───────────────────────────── form events ─────────────────────────────

    private void SourceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CameraSourcePanel == null || DatasetSourcePanel == null) return;
        UpdateSourceVisibility();
    }

    private void UpdateSourceVisibility()
    {
        if (CameraSourcePanel == null || DatasetSourcePanel == null) return;
        CameraSourcePanel.Visibility = SourceComboBox.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        DatasetSourcePanel.Visibility = SourceComboBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog { Title = TranslationService.Instance.FeasDatasetDirLabel };
            if (Directory.Exists(DatasetDirTextBox.Text))
                dialog.InitialDirectory = DatasetDirTextBox.Text;
            if (dialog.ShowDialog() == true)
                DatasetDirTextBox.Text = dialog.FolderName;
        }
        catch (Exception ex)
        {
            SetStatus(StatusKind.Error, ex.Message);
        }
    }

    /// <summary>
    /// Makes the continuation after an await resume on this control's dispatcher even when the
    /// handler was invoked directly (automation/tests) instead of through the WPF message loop.
    /// </summary>
    private void EnsureDispatcherContext()
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
    }

    private async void RunButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureDispatcherContext();
        FeasibilityPanelController controller = EnsureController();
        if (controller.IsBusy) return;

        CollectForm(controller);
        SetBusy(true);
        SetStatus(StatusKind.Running);
        try
        {
            FeasibilityRecord? record = await controller.RunAsync();
            if (record != null)
            {
                _lastReport = record.Report;
                RenderReport(record.Report);
                var t = TranslationService.Instance;
                SetStatus(StatusKind.Done,
                    $"{record.Report.SampleCount} · {t.FeasMetricDetectionRate} {FeasibilityPanelController.FormatRate(record.Report.DetectionRate)} · " +
                    $"{t.FeasMetricFpr} {FeasibilityPanelController.FormatRate(record.Report.FalsePositiveRate)}");
            }
            else if (controller.LastRunCancelled)
            {
                SetStatus(StatusKind.Cancelled);
            }
            else
            {
                SetStatus(StatusKind.Error, controller.LastError ?? "");
            }
        }
        catch (Exception ex)
        {
            SetStatus(StatusKind.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _controller?.Cancel();
    }

    private void SaveReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastReport == null) return;
        var t = TranslationService.Instance;
        var dialog = new SaveFileDialog
        {
            Title = t.FeasSaveDialogTitle,
            Filter = "JSON (*.json)|*.json|All files (*.*)|*.*",
            DefaultExt = ".json",
            FileName = $"feasibility-report-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        Window? owner = Window.GetWindow(this);
        bool? accepted = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (accepted != true) return;
        try
        {
            string saved = FeasibilityPanelController.SaveReport(_lastReport, dialog.FileName);
            SetStatus(StatusKind.Saved, saved);
        }
        catch (Exception ex)
        {
            SetStatus(StatusKind.Error, ex.Message);
        }
    }

    private void OpenEvidence_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path } || string.IsNullOrWhiteSpace(path)) return;
        if (!File.Exists(path))
        {
            SetStatus(StatusKind.FileMissing, path);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            SetStatus(StatusKind.Done, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            SetStatus(StatusKind.Error, ex.Message);
        }
    }

    // ───────────────────────────── rendering ─────────────────────────────

    private void SetBusy(bool busy)
    {
        RunButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
        SaveReportButton.IsEnabled = !busy && _lastReport != null;
        SourceComboBox.IsEnabled = !busy;
        CameraUrlTextBox.IsEnabled = !busy;
        DatasetDirTextBox.IsEnabled = !busy;
        BrowseButton.IsEnabled = !busy;
    }

    private void SetStatus(StatusKind kind, string detail = "")
    {
        _statusKind = kind;
        _statusDetail = detail ?? "";
        RenderStatus();
    }

    private void RenderStatus()
    {
        var t = TranslationService.Instance;
        string prefix = _statusKind switch
        {
            StatusKind.Running => t.FeasStatusRunning,
            StatusKind.Done => t.FeasStatusDone,
            StatusKind.Cancelled => t.FeasStatusCancelled,
            StatusKind.Error => t.FeasStatusError,
            StatusKind.Saved => t.FeasStatusDone,
            StatusKind.FileMissing => t.FeasStatusError,
            _ => t.FeasStatusIdle
        };
        StatusText.Text = string.IsNullOrEmpty(_statusDetail) ? prefix : $"{prefix}: {_statusDetail}";
        bool error = _statusKind is StatusKind.Error or StatusKind.FileMissing;
        StatusText.Foreground = (Brush)FindResource(error ? "DangerBrush" : "TextMutedBrush");
    }

    private void RenderReport(FeasibilityReport report)
    {
        RenderBadge(report);

        MetricSamplesValue.Text = report.SampleCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        MetricDetectionValue.Text = FeasibilityPanelController.FormatRate(report.DetectionRate);
        MetricFprValue.Text = FeasibilityPanelController.FormatRate(report.FalsePositiveRate);
        MetricMinSizeValue.Text = FeasibilityPanelController.FormatMm(report.MinDefectSizeMm);
        MetricProfileValue.Text = string.IsNullOrEmpty(report.AlgorithmProfile) ? "—" : report.AlgorithmProfile;
        MetricProfileValue.ToolTip = report.AlgorithmProfile;

        string camera = "—";
        if (report.CameraSpec != null)
        {
            var parts = new List<string>();
            if (report.CameraSpec.Resolution is { Length: 2 } res)
                parts.Add($"{res[0]}×{res[1]}");
            if (!string.IsNullOrWhiteSpace(report.CameraSpec.Model))
                parts.Add(report.CameraSpec.Model!);
            if (report.CameraSpec.FocalLengthMm.HasValue)
                parts.Add($"f={report.CameraSpec.FocalLengthMm.Value:0.#} mm");
            if (report.CameraSpec.WorkingDistanceMm.HasValue)
                parts.Add($"d={report.CameraSpec.WorkingDistanceMm.Value:0} mm");
            if (parts.Count > 0) camera = string.Join(" · ", parts);
        }
        MetricCameraValue.Text = camera;
        MetricCameraValue.ToolTip = camera;
        MetricGeneratedValue.Text = string.IsNullOrEmpty(report.GeneratedAt) ? "—" : report.GeneratedAt;

        var breakdownRows = new List<BreakdownRow>();
        foreach (DefectTypeBreakdown row in report.DefectTypeBreakdown ?? new List<DefectTypeBreakdown>())
        {
            breakdownRows.Add(new BreakdownRow
            {
                DefectType = row.DefectType,
                Total = row.Total,
                Detected = row.Detected,
                Rate = row.Total > 0 ? FeasibilityPanelController.FormatRate((double)row.Detected / row.Total) : "—"
            });
        }
        BreakdownList.ItemsSource = breakdownRows;
        BreakdownEmptyText.Visibility = breakdownRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        NotesTextBox.Text = report.Notes ?? "";

        var evidenceRows = new List<EvidenceRow>();
        foreach (string raw in report.EvidenceRefs ?? new List<string>())
        {
            string fullPath;
            try
            {
                fullPath = Path.IsPathRooted(raw) ? raw : Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, raw));
            }
            catch
            {
                fullPath = raw;
            }
            evidenceRows.Add(new EvidenceRow { Path = fullPath, DisplayName = Path.GetFileName(fullPath) });
        }
        EvidenceList.ItemsSource = evidenceRows;
        EvidenceEmptyText.Visibility = evidenceRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        EmptyHintText.Visibility = Visibility.Collapsed;
        ResultBody.Visibility = Visibility.Visible;
    }

    private void RenderBadge(FeasibilityReport? report)
    {
        var t = TranslationService.Instance;
        if (report == null)
        {
            BadgeText.Text = t.FeasBadgeEmpty;
            BadgeText.Foreground = (Brush)FindResource("TextMutedBrush");
            BadgeBorder.Background = (Brush)FindResource("InsetBrush");
            BadgeBorder.BorderBrush = (Brush)FindResource("GlassBorderBrush");
            return;
        }

        bool feasible = report.Feasible;
        BadgeText.Text = feasible ? t.FeasBadgeFeasible : t.FeasBadgeInfeasible;
        BadgeText.Foreground = (Brush)FindResource(feasible ? "SuccessBrush" : "DangerBrush");
        BadgeBorder.Background = (Brush)FindResource(feasible ? "SuccessDimBrush" : "DangerDimBrush");
        BadgeBorder.BorderBrush = (Brush)FindResource(feasible ? "SuccessBrush" : "DangerBrush");
    }
}
