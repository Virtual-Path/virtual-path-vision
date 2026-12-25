using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VirtualPathVision.MultiCamera;

namespace VirtualPathVision.Views;

/// <summary>Display row bound by <see cref="MultiCameraPanel"/>'s camera list template.</summary>
internal sealed class CameraRow
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string StationLine { get; init; } = "";
    public string SourceText { get; init; } = "";
    public string StatusText { get; init; } = "";
    public Brush StatusBrush { get; init; } = Brushes.Gray;
    public string FpsText { get; init; } = "";
    public string LastFrameText { get; init; } = "";
    public string ErrorText { get; init; } = "";
    public Visibility ErrorVisibility { get; init; }
}

/// <summary>
/// Multi-camera panel (<c>多相机</c>): persisted camera registry (add / edit / remove: id, name,
/// station / line, endpoint URL or device index, enabled), Start / Stop of the
/// <see cref="MultiCameraManager"/> sessions and live per-camera status (Online / Offline /
/// Reconnecting / Error, FPS, last frame time, error message) refreshed from the registry while
/// the panel is visible. Registry/manager logic lives in <see cref="MultiCameraPanelController"/>.
/// </summary>
public partial class MultiCameraPanel : UserControl
{
    private readonly MultiCameraPanelController _controller = new();
    private readonly DispatcherTimer _refreshTimer;
    private string? _selectedId;
    private bool _suppressSelection;
    private string _editorStatus = "";
    private bool _editorStatusIsError;

    public MultiCameraPanel()
    {
        InitializeComponent();
        RegistryPathText.Text = _controller.RegistryPath;
        RegistryPathText.ToolTip = _controller.RegistryPath;
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (IsVisible) RefreshSnapshots();
        };
        _refreshTimer.Start();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) RefreshSnapshots();
        };
        RefreshTexts();
    }

    /// <summary>Absolute path of the persisted camera registry JSON.</summary>
    public string RegistryPath => _controller.RegistryPath;

    /// <summary>Stops the refresh timer and shuts the camera sessions down (called when the window closes).</summary>
    public void Shutdown()
    {
        _refreshTimer.Stop();
        _controller.Dispose();
    }

    // ───────────────────────────── localization ─────────────────────────────

    public void RefreshTexts()
    {
        var t = TranslationService.Instance;
        TitleText.Text = t.CamTitle;
        SubtitleText.Text = t.CamSubtitle;
        RegistryPathLabel.Text = t.CamRegistryPathLabel;
        ListTitleText.Text = t.CamListTitle;
        StartButton.Content = t.CamStartAll;
        StopButton.Content = t.CamStopAll;
        ReloadButton.Content = t.CamReload;
        SaveButton.Content = t.CamSave;
        EmptyText.Text = t.CamEmpty;
        EditorTitleText.Text = t.CamEditorTitle;
        FieldIdLabel.Text = t.CamFieldId;
        FieldNameLabel.Text = t.CamFieldName;
        FieldStationLabel.Text = t.CamFieldStation;
        FieldLineLabel.Text = t.CamFieldLine;
        FieldEndpointLabel.Text = t.CamFieldEndpoint;
        FieldDeviceIndexLabel.Text = t.CamFieldDeviceIndex;
        EnabledCheckBox.Content = t.CamFieldEnabled;
        SaveCameraButton.Content = t.CamSaveCamera;
        NewButton.Content = t.CamNew;
        RemoveButton.Content = t.CamRemove;
        EditorHintText.Text = t.CamHintEditor;
        RenderEditorStatus();
        RefreshSnapshots();
    }

    // ───────────────────────────── snapshots → rows ─────────────────────────────

    private void RefreshSnapshots()
    {
        var t = TranslationService.Instance;
        IReadOnlyList<CameraDeviceSnapshot> snapshots = _controller.ListSnapshots();
        var rows = new List<CameraRow>(snapshots.Count);
        foreach (CameraDeviceSnapshot s in snapshots)
        {
            Brush statusBrush = (Brush)FindResource(s.Status switch
            {
                CameraOnlineStatus.Online => "SuccessBrush",
                CameraOnlineStatus.Reconnecting => "WarningBrush",
                CameraOnlineStatus.Error => "DangerBrush",
                _ => "TextMutedBrush"
            });
            string statusText = s.Status switch
            {
                CameraOnlineStatus.Online => t.CamStatusOnline,
                CameraOnlineStatus.Reconnecting => t.CamStatusReconnecting,
                CameraOnlineStatus.Error => t.CamStatusError,
                _ => t.CamStatusOffline
            };

            string stationLine = string.Join(" · ", new[] { s.Station, s.Line }.Where(x => !string.IsNullOrWhiteSpace(x)));
            string source = !string.IsNullOrWhiteSpace(s.EndpointUrl)
                ? s.EndpointUrl!
                : s.DeviceIndex.HasValue
                    ? $"device #{s.DeviceIndex.Value}"
                    : "—";
            if (!s.Enabled) source += "  (off)";
            string error = s.ErrorMessage ?? "";

            rows.Add(new CameraRow
            {
                Id = s.Id,
                Name = string.IsNullOrWhiteSpace(s.Name) ? s.Id : s.Name,
                StationLine = stationLine,
                SourceText = source,
                StatusText = statusText,
                StatusBrush = statusBrush,
                FpsText = s.Status == CameraOnlineStatus.Online ? $"{s.Fps:0.0} FPS" : "",
                LastFrameText = s.LastFrameUtc.HasValue ? s.LastFrameUtc.Value.ToLocalTime().ToString("HH:mm:ss.fff") : "—",
                ErrorText = error,
                ErrorVisibility = error.Length > 0 ? Visibility.Visible : Visibility.Collapsed
            });
        }

        _suppressSelection = true;
        try
        {
            CameraListBox.ItemsSource = rows;
            if (_selectedId != null)
            {
                CameraRow? match = rows.FirstOrDefault(r => string.Equals(r.Id, _selectedId, StringComparison.OrdinalIgnoreCase));
                CameraListBox.SelectedItem = match;
                if (match == null)
                {
                    _selectedId = null;
                    RemoveButton.IsEnabled = false;
                }
            }
        }
        finally
        {
            _suppressSelection = false;
        }

        StateText.Text = $"{(_controller.IsRunning ? t.CamStateRunning : t.CamStateStopped)} · {t.CamSessions}: {_controller.Manager.ActiveCameraCount}";
        StartButton.IsEnabled = !_controller.IsRunning;
        StopButton.IsEnabled = _controller.IsRunning;
        ReloadButton.IsEnabled = !_controller.IsRunning;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string? registryError = _controller.LastError;
        bool hasError = !string.IsNullOrEmpty(registryError);
        RegistryErrorBorder.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
        RegistryErrorText.Text = registryError ?? "";
    }

    private void SetEditorStatus(string text, bool error)
    {
        _editorStatus = text ?? "";
        _editorStatusIsError = error;
        RenderEditorStatus();
    }

    private void RenderEditorStatus()
    {
        EditorStatusText.Text = _editorStatus;
        EditorStatusText.Foreground = (Brush)FindResource(_editorStatusIsError ? "DangerBrush" : "TextMutedBrush");
    }

    private void ClearEditor()
    {
        _suppressSelection = true;
        try { CameraListBox.SelectedItem = null; } finally { _suppressSelection = false; }
        _selectedId = null;
        IdTextBox.Text = "";
        NameTextBox.Text = "";
        StationTextBox.Text = "";
        LineTextBox.Text = "";
        EndpointTextBox.Text = "";
        DeviceIndexTextBox.Text = "";
        EnabledCheckBox.IsChecked = true;
        RemoveButton.IsEnabled = false;
    }

    private void LoadIntoEditor(CameraRegistration reg)
    {
        IdTextBox.Text = reg.Id;
        NameTextBox.Text = reg.Name;
        StationTextBox.Text = reg.Station ?? "";
        LineTextBox.Text = reg.Line ?? "";
        EndpointTextBox.Text = reg.EndpointUrl ?? "";
        DeviceIndexTextBox.Text = reg.DeviceIndex.HasValue
            ? reg.DeviceIndex.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "";
        EnabledCheckBox.IsChecked = reg.Enabled;
        RemoveButton.IsEnabled = true;
    }

    // ───────────────────────────── event handlers ─────────────────────────────

    private void CameraListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (CameraListBox.SelectedItem is not CameraRow row) return;
        CameraDeviceSnapshot? snapshot = _controller.Registry.Get(row.Id);
        if (snapshot == null) return;
        _selectedId = snapshot.Id;
        LoadIntoEditor(snapshot.Registration);
        SetEditorStatus("", false);
    }

    private void NewButton_Click(object sender, RoutedEventArgs e)
    {
        ClearEditor();
        EndpointTextBox.Text = "http://127.0.0.1:8080";
        SetEditorStatus("", false);
        IdTextBox.Focus();
    }

    /// <summary>Keeps async click-handler continuations on this control's dispatcher.</summary>
    private void EnsureDispatcherContext()
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
    }

    private async void SaveCameraButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureDispatcherContext();
        if (!MultiCameraPanelController.TryBuildRegistration(
                IdTextBox.Text, NameTextBox.Text, StationTextBox.Text, LineTextBox.Text,
                EndpointTextBox.Text, DeviceIndexTextBox.Text, EnabledCheckBox.IsChecked == true,
                out CameraRegistration? registration, out string? error) || registration == null)
        {
            SetEditorStatus(error ?? "Invalid camera registration.", true);
            return;
        }

        try
        {
            CameraDeviceSnapshot snapshot = await _controller.SaveCameraAsync(registration);
            _selectedId = snapshot.Id;
            SetEditorStatus($"✓ {snapshot.Id}", false);
            RefreshSnapshots();
        }
        catch (Exception ex)
        {
            SetEditorStatus(ex.Message, true);
        }
    }

    private async void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureDispatcherContext();
        if (string.IsNullOrEmpty(_selectedId)) return;
        string id = _selectedId;
        try
        {
            if (await _controller.RemoveCameraAsync(id))
            {
                ClearEditor();
                SetEditorStatus($"− {id}", false);
            }
            RefreshSnapshots();
        }
        catch (Exception ex)
        {
            SetEditorStatus(ex.Message, true);
        }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureDispatcherContext();
        try
        {
            await _controller.StartAsync();
            SetEditorStatus("", false);
        }
        catch (Exception ex)
        {
            SetEditorStatus(ex.Message, true);
        }
        RefreshSnapshots();
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureDispatcherContext();
        try
        {
            await _controller.StopAsync();
            SetEditorStatus("", false);
        }
        catch (Exception ex)
        {
            SetEditorStatus(ex.Message, true);
        }
        RefreshSnapshots();
    }

    private void ReloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.Load())
        {
            ClearEditor();
            SetEditorStatus("", false);
        }
        RefreshSnapshots();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _controller.Save();
        RefreshSnapshots();
    }
}
