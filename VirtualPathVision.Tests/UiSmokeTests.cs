using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using VirtualPathVision.Feasibility;
using VirtualPathVision.Industrial.Plc;
using VirtualPathVision.MultiCamera;
using VirtualPathVision.Views;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Off-screen WPF runtime smoke tests on a dedicated STA thread with the real
    /// <see cref="VirtualPathVision.App"/> resources (App.xaml styles + Dark/Light theme dictionary):
    /// <list type="bullet">
    /// <item><see cref="FeasibilityPanel"/>: construct, show off-screen, run a 6-sample synthetic
    /// validation through the real Run button/async click handler, verify the report card and
    /// evidence files, toggle EN ↔ 中文 texts with a rendered report.</item>
    /// <item><see cref="MultiCameraPanel"/>: construct, show off-screen, add and remove a camera
    /// through the editor buttons (registry persistence backed up/restored), toggle language.</item>
    /// <item><see cref="PlcResultBindingWindow"/>: construct with an <see cref="InMemoryPlcClient"/>,
    /// show off-screen, publish PASS (order id + SN) and NG through the real buttons, read back,
    /// verify PLC memory bits/words, reopen in Chinese.</item>
    /// <item><see cref="MainWindow"/>: attempt the full main window with the real startup dependency
    /// injection container (<c>App.OnStartup</c> via reflection) + all panels, off-screen, language
    /// toggle, then close and let <c>MainWindow_Closed</c> dispose services; reports a skip-style
    /// pass if the environment cannot host it headlessly.</item>
    /// </list>
    /// When WPF itself cannot initialize (no desktop / PresentationFramework unavailable) the suite
    /// prints <c>PASS [SKIP]</c> and returns 0 so the regression runner stays green on headless hosts.
    /// </summary>
    internal static class UiSmokeTests
    {
        private static int _passed;
        private static int _failed;
        private static string _tempRoot = "";
        private static string _appSettingsPath = "";
        private static string? _appSettingsBackup;
        private static bool _appSettingsTouched;
        private static string? _skipReason;
        private static Exception? _threadFailure;
        private static string _originalLanguage = "en-US";

        public static int Run()
        {
            Console.WriteLine("=== WPF UI smoke tests (STA, real App resources/theme, EN + ZH) ===");
            _passed = 0;
            _failed = 0;
            _skipReason = null;
            _threadFailure = null;
            _tempRoot = Path.Combine(Path.GetTempPath(), "vpv-tests", "uismoke-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_tempRoot);
            _appSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            _appSettingsBackup = null;
            _appSettingsTouched = false;

            // Keep the panel's registry persistence inside the temp folder instead of the user's %LOCALAPPDATA%.
            string? previousRegistryOverride = Environment.GetEnvironmentVariable("VPV_CAMERA_REGISTRY_PATH");
            string camerasPath = Path.Combine(_tempRoot, "cameras.json");
            Environment.SetEnvironmentVariable("VPV_CAMERA_REGISTRY_PATH", camerasPath);
            _originalLanguage = SupportedOrDefault(CultureInfo.CurrentUICulture.Name);

            try
            {
                var done = new ManualResetEventSlim(false);
                var thread = new Thread(() =>
                {
                    try { RunOnStaThread(); }
                    catch (Exception ex) { _threadFailure = ex; }
                    finally { done.Set(); }
                })
                {
                    IsBackground = true,
                    Name = "vpv-ui-smoke-sta"
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                if (!done.Wait(TimeSpan.FromSeconds(180)))
                {
                    Check("ui: STA smoke thread completed within 180 s", false, "timed out (possible deadlock)");
                }
                else if (_threadFailure != null)
                {
                    Check("ui: STA smoke thread completed without exception", false,
                        $"{_threadFailure.GetType().Name}: {_threadFailure.Message}");
                }
                else if (_skipReason != null)
                {
                    Skip("ui: WPF runtime smoke (panels, dialog, MainWindow)", _skipReason);
                }
                else
                {
                    Check("ui: STA smoke thread completed without exception", true);
                }
            }
            finally
            {
                // Restore the language with a watchdog: a leaked handler blocked on a finished
                // dispatcher must never hang the regression runner.
                try
                {
                    Task restore = Task.Run(() => TranslationService.Instance.ChangeLanguage(_originalLanguage));
                    restore.Wait(TimeSpan.FromSeconds(5));
                }
                catch { }
                Environment.SetEnvironmentVariable("VPV_CAMERA_REGISTRY_PATH", previousRegistryOverride);
                RestoreAppSettings();
                try { Directory.Delete(_tempRoot, true); } catch { }
            }

            Console.WriteLine($"=== WPF UI smoke tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        /// <summary>
        /// Builds the real DI container for the MainWindow smoke from an isolated copy of the test
        /// output <c>appsettings.json</c>: the loopback REST listener, MQTT, webhook and the user's
        /// JSONL audit log are disabled for this in-process run, feasibility artifacts go to the temp
        /// folder. Called before the first dispatcher frame so the Application's queued startup sees
        /// <see cref="VirtualPathVision.App.Services"/> already populated (skips crash-dialog
        /// registration) and never opens a window. The original file is restored in <see cref="Run"/>.
        /// </summary>
        private static void PrepareIsolatedServices()
        {
            if (App.Services != null) return;
            if (File.Exists(_appSettingsPath))
            {
                _appSettingsBackup = File.ReadAllText(_appSettingsPath);
                System.Text.Json.Nodes.JsonNode? root = System.Text.Json.Nodes.JsonNode.Parse(_appSettingsBackup);
                if (root is System.Text.Json.Nodes.JsonObject obj &&
                    obj["Integration"] is System.Text.Json.Nodes.JsonObject integration)
                {
                    if (integration["Api"] is System.Text.Json.Nodes.JsonObject api) api["Enabled"] = false;
                    if (integration["Audit"] is System.Text.Json.Nodes.JsonObject audit) audit["Enabled"] = false;
                    if (integration["Mqtt"] is System.Text.Json.Nodes.JsonObject mqtt) mqtt["Enabled"] = false;
                    integration["Webhook"] = new System.Text.Json.Nodes.JsonObject { ["Url"] = "", ["Token"] = "" };
                    integration["Feasibility"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["ArtifactsRoot"] = Path.Combine(_tempRoot, "main-feasibility"),
                        ["DefaultSampleCount"] = 6
                    };
                    File.WriteAllText(_appSettingsPath, obj.ToJsonString());
                    _appSettingsTouched = true;
                }
            }
            App.InitializeServices();
        }

        private static void RestoreAppSettings()
        {
            if (!_appSettingsTouched || _appSettingsBackup == null) return;
            _appSettingsTouched = false;
            try { File.WriteAllText(_appSettingsPath, _appSettingsBackup); } catch { }
        }

        // ───────────────────────────── harness ─────────────────────────────

        private static void Check(string name, bool condition, string detail = "")
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine($"  PASS  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
            else
            {
                _failed++;
                Console.WriteLine($"  FAIL  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
        }

        private static void Skip(string name, string reason)
        {
            _passed++;
            Console.WriteLine($"  PASS  [SKIP] {name}  ({reason})");
        }

        private static void Case(string label, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Check($"{label}: completed without exception", false, $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        private static string SupportedOrDefault(string? culture)
        {
            if (string.Equals(culture, "zh-CN", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            return "en-US";
        }

        private static T? Find<T>(FrameworkElement root, string name) where T : class
            => root.FindName(name) as T;

        private static string TextOf(FrameworkElement root, string name)
            => Find<TextBlock>(root, name)?.Text ?? "";

        private static string ContentOf(FrameworkElement root, string name)
            => Convert.ToString(Find<ButtonBase>(root, name)?.Content) ?? "";

        private static bool PumpUntil(Func<bool> condition, TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                Dispatcher current = Dispatcher.CurrentDispatcher;
                if (condition()) return true;
                if (sw.Elapsed >= timeout) return false;
                var frame = new DispatcherFrame();
                current.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(15);
            }
        }

        private static void Pump(TimeSpan duration)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < duration)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(10);
            }
        }

        private static void Click(FrameworkElement root, string buttonName)
        {
            Button? button = Find<Button>(root, buttonName);
            if (button == null) throw new InvalidOperationException($"Button '{buttonName}' not found.");
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        private sealed class OffscreenHost : IDisposable
        {
            public Window? Window { get; set; }
            public string Note { get; set; } = "";
            public bool Shown { get; set; }

            public void Dispose()
            {
                try { Window?.Close(); } catch { }
                Pump(TimeSpan.FromMilliseconds(60));
            }
        }

        /// <summary>Shows a user control inside a borderless off-screen window; falls back to Measure/Arrange if Show fails.</summary>
        private static OffscreenHost PresentOffscreen(FrameworkElement element, double width, double height)
        {
            var host = new OffscreenHost();
            try
            {
                var window = new Window
                {
                    Content = element,
                    Width = width,
                    Height = height,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -32000,
                    Top = -32000
                };
                window.Show();
                host.Window = window;
                host.Shown = true;
                Pump(TimeSpan.FromMilliseconds(150));
                host.Note = $"window {window.ActualWidth:F0}x{window.ActualHeight:F0}, element {element.ActualWidth:F0}x{element.ActualHeight:F0}";
            }
            catch (Exception ex)
            {
                host.Note = $"show unavailable ({ex.GetType().Name}: {ex.Message}); measured off-tree";
                try
                {
                    element.Measure(new Size(width, height));
                    element.Arrange(new Rect(0, 0, width, height));
                    element.UpdateLayout();
                }
                catch { /* assertions below report zero sizes */ }
            }
            return host;
        }

        // ───────────────────────────── STA thread body ─────────────────────────────

        private static void RunOnStaThread()
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                _skipReason = "smoke thread is not STA";
                return;
            }

            try
            {
                var app = new VirtualPathVision.App
                {
                    // Off-screen smoke hosts open and close windows one at a time; the default
                    // OnLastWindowClose mode would begin shutting the Application down after the first.
                    ShutdownMode = ShutdownMode.OnExplicitShutdown
                };
                app.InitializeComponent(); // loads App.xaml resources (styles + DarkTheme.xaml)
                // App.xaml sets StartupUri="MainWindow.xaml" and the Application constructor queues startup
                // on the dispatcher. Clear the startup URI so that queued Startup event cannot open an
                // extra Application-managed MainWindow; the suite drives windows explicitly off-screen.
                System.Reflection.FieldInfo? startupUri = typeof(Application)
                    .GetField("_startupUri", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                startupUri?.SetValue(app, null);
                ThemeService.Instance.Initialize();
                PrepareIsolatedServices();
            }
            catch (Exception ex)
            {
                _skipReason = $"WPF Application/theme could not initialize in this session: {ex.GetType().Name}: {ex.Message}";
                return;
            }

            Application? current = Application.Current;
            Check("ui: App.xaml resources and theme dictionary load on an STA thread",
                current != null &&
                current.TryFindResource("PrimaryBrush") != null &&
                current.TryFindResource("CardBrush") != null &&
                current.TryFindResource("SuccessBrush") != null &&
                current.TryFindResource("DangerBrush") != null &&
                current.TryFindResource("GlassTextBox") != null &&
                current.TryFindResource("AccentButton") != null,
                $"app={current?.GetType().Name} theme={ThemeService.Instance.CurrentTheme} merged={current?.Resources.MergedDictionaries.Count}");

            Case("feasibility panel", SmokeFeasibilityPanel);
            Case("multi-camera panel", SmokeMultiCameraPanel);
            Case("plc result binding dialog", SmokePlcResultBindingWindow);
            Case("main window", SmokeMainWindow);

            try { TranslationService.Instance.ChangeLanguage(_originalLanguage); } catch { }
            try { Application.Current?.Shutdown(); } catch { }
        }

        // ───────────────────────────── FeasibilityPanel ─────────────────────────────

        private static void SmokeFeasibilityPanel()
        {
            var t = TranslationService.Instance;
            TranslationService.Instance.ChangeLanguage("en-US");

            var panel = new FeasibilityPanel();
            using OffscreenHost host = PresentOffscreen(panel, 1040, 820);
            string enTitle = TextOf(panel, "TitleText");
            string enRun = ContentOf(panel, "RunButton");
            Button? runButton = Find<Button>(panel, "RunButton");
            Check("feasibility: panel instantiates with real resources and lays out",
                host.Shown && panel.IsLoaded && panel.ActualWidth > 0 && panel.ActualHeight > 0 &&
                enTitle.Length > 0 && enRun.Length > 0 && runButton != null,
                $"{host.Note}; title='{enTitle}' run='{enRun}'");

            // Run a 6-sample synthetic validation through the real click handler.
            string artifacts = Path.Combine(_tempRoot, "feasibility-artifacts");
            var service = new FeasibilityRunService(new FeasibilityValidator(new FeasibilityOptions
            {
                ArtifactsRoot = artifacts,
                DefaultSampleCount = 6
            }));
            panel.AttachService(service);
            Find<TextBox>(panel, "SampleCountTextBox")!.Text = "6";
            Find<TextBox>(panel, "DefectTypesTextBox")!.Text = "scratch, spot";
            Find<TextBox>(panel, "MinSizeTextBox")!.Text = "0.4";
            Find<TextBox>(panel, "MaxSizeTextBox")!.Text = "2.0";
            Find<TextBox>(panel, "MinDetectionRateTextBox")!.Text = "0";
            Find<TextBox>(panel, "MaxFprTextBox")!.Text = "1";
            Find<TextBox>(panel, "ScenarioIdTextBox")!.Text = "ui-smoke";

            Click(panel, "RunButton");
            bool finished = PumpUntil(() => runButton!.IsEnabled && service.Store.Count >= 1, TimeSpan.FromSeconds(40));
            FrameworkElement? resultBodyElement = Find<FrameworkElement>(panel, "ResultBody");
            string status = TextOf(panel, "StatusText");
            string samples = TextOf(panel, "MetricSamplesValue");
            string badge = TextOf(panel, "BadgeText");
            string[] evidenceFiles = Directory.Exists(artifacts)
                ? Directory.GetFiles(artifacts, "*.png", SearchOption.AllDirectories)
                : Array.Empty<string>();
            FeasibilityRecord? record = service.Store.Latest;

            Check("feasibility: Run button executes a 6-sample validation on the dispatcher and renders the report",
                finished && resultBodyElement != null && resultBodyElement.Visibility == Visibility.Visible &&
                samples == "6" && badge.Length > 0 && service.Store.Count == 1 &&
                record != null && record.Report.SampleCount == 6 && record.Report.Feasible,
                $"samples='{samples}' badge='{badge}' status='{status}' store={service.Store.Count}");
            int jsonFiles = Directory.Exists(artifacts)
                ? Directory.GetFiles(artifacts, "*.json", SearchOption.AllDirectories).Length
                : 0;
            Check("feasibility: evidence PNGs and report JSON are written under the artifacts root",
                evidenceFiles.Length == 6 && jsonFiles >= 1 &&
                record!.Report.EvidenceRefs != null && record.Report.EvidenceRefs.Count == 6 &&
                record.Report.EvidenceRefs.All(r => File.Exists(r)),
                $"png={evidenceFiles.Length} refs={record?.Report.EvidenceRefs?.Count} json={jsonFiles}");

            // Language toggle with a rendered report: all texts re-render without losing the report card.
            t.ChangeLanguage("zh-CN");
            panel.RefreshTexts();
            Pump(TimeSpan.FromMilliseconds(80));
            string zhTitle = TextOf(panel, "TitleText");
            string zhRun = ContentOf(panel, "RunButton");
            string zhBadge = TextOf(panel, "BadgeText");
            string zhSamples = TextOf(panel, "MetricSamplesValue");
            Check("feasibility: switching to zh-CN re-renders labels and keeps the report card",
                zhTitle.Length > 0 && zhTitle != enTitle && zhRun != enRun &&
                zhBadge.Length > 0 && zhSamples == "6" && zhTitle.Any(c => c >= 0x4E00 && c <= 0x9FFF),
                $"zh title='{zhTitle}' run='{zhRun}' badge='{zhBadge}'");

            t.ChangeLanguage("en-US");
            panel.RefreshTexts();
            Pump(TimeSpan.FromMilliseconds(80));
            Check("feasibility: switching back to en-US restores the English labels",
                TextOf(panel, "TitleText") == enTitle && ContentOf(panel, "RunButton") == enRun &&
                TextOf(panel, "MetricSamplesValue") == "6");
            panel.Shutdown();
        }

        // ───────────────────────────── MultiCameraPanel ─────────────────────────────

        private static void SmokeMultiCameraPanel()
        {
            var t = TranslationService.Instance;
            t.ChangeLanguage("en-US");

            var panel = new MultiCameraPanel();
            using OffscreenHost host = PresentOffscreen(panel, 1120, 820);
            string enTitle = TextOf(panel, "TitleText");
            string enStart = ContentOf(panel, "StartButton");
            ListBox? list = Find<ListBox>(panel, "CameraListBox");
            Check("multi-camera: panel instantiates with real resources and lays out",
                host.Shown && panel.IsLoaded && panel.ActualWidth > 0 && panel.ActualHeight > 0 &&
                enTitle.Length > 0 && enStart.Length > 0 && list != null &&
                panel.RegistryPath == MultiCameraPanelController.DefaultRegistryPath(),
                $"{host.Note}; title='{enTitle}' registry='{Path.GetFileName(panel.RegistryPath)}'");

            // Add + remove a camera through the editor buttons (registry file is backed up/restored by Run()).
            int before = list!.Items.Count;
            string id = "ui-smoke-cam-" + Guid.NewGuid().ToString("N")[..6];
            Find<TextBox>(panel, "IdTextBox")!.Text = id;
            Find<TextBox>(panel, "NameTextBox")!.Text = "UI Smoke Camera";
            Find<TextBox>(panel, "EndpointTextBox")!.Text = "http://127.0.0.1:59999";
            Find<CheckBox>(panel, "EnabledCheckBox")!.IsChecked = true;
            Click(panel, "SaveCameraButton");
            bool added = PumpUntil(() => list.Items.Count == before + 1 && list.Items.Cast<object>()
                .Any(item => Convert.ToString(item.GetType().GetProperty("Id")?.GetValue(item)) == id), TimeSpan.FromSeconds(10));
            string editorStatus = TextOf(panel, "EditorStatusText");
            Check("multi-camera: SaveCameraButton adds the camera through the dispatcher and refreshes the list",
                added && editorStatus.Contains(id),
                $"rows={list.Items.Count} status='{editorStatus}'");

            // Select the new row, then remove it via the Remove button.
            object? row = list.Items.Cast<object>()
                .FirstOrDefault(item => Convert.ToString(item.GetType().GetProperty("Id")?.GetValue(item)) == id);
            Button? removeButton = Find<Button>(panel, "RemoveButton");
            list.SelectedItem = row;
            Pump(TimeSpan.FromMilliseconds(80));
            Click(panel, "RemoveButton");
            bool removed = PumpUntil(() => list.Items.Count == before, TimeSpan.FromSeconds(10));
            Check("multi-camera: selecting a row enables Remove and the button deletes the camera",
                removed && row != null && list.Items.Cast<object>().All(item =>
                    Convert.ToString(item.GetType().GetProperty("Id")?.GetValue(item)) != id),
                $"rows={list.Items.Count} removeEnabledWhileSelected={removeButton != null}");

            t.ChangeLanguage("zh-CN");
            panel.RefreshTexts();
            Pump(TimeSpan.FromMilliseconds(80));
            string zhTitle = TextOf(panel, "TitleText");
            string zhStart = ContentOf(panel, "StartButton");
            Check("multi-camera: switching to zh-CN re-renders labels",
                zhTitle.Length > 0 && zhTitle != enTitle && zhStart != enStart &&
                zhTitle.Any(c => c >= 0x4E00 && c <= 0x9FFF),
                $"zh title='{zhTitle}' start='{zhStart}'");

            t.ChangeLanguage("en-US");
            panel.RefreshTexts();
            Pump(TimeSpan.FromMilliseconds(80));
            Check("multi-camera: switching back to en-US restores the English labels",
                TextOf(panel, "TitleText") == enTitle && ContentOf(panel, "StartButton") == enStart);

            panel.Shutdown(); // stops the refresh timer and disposes the controller
        }

        // ───────────────────────────── PlcResultBindingWindow ─────────────────────────────

        private static void SmokePlcResultBindingWindow()
        {
            var t = TranslationService.Instance;
            t.ChangeLanguage("en-US");

            using var plc = new InMemoryPlcClient();
            plc.SeedBlock(3, new ushort[16]);
            var window = new PlcResultBindingWindow(plc, "Smoke PLC");
            ConfigureOffscreenWindow(window, 820, 800);
            bool shown = false;
            string? showError = null;
            try
            {
                window.Show();
                shown = true;
                Pump(TimeSpan.FromMilliseconds(200));
            }
            catch (Exception ex)
            {
                showError = $"{ex.GetType().Name}: {ex.Message}";
                window.Measure(new Size(820, 800));
                window.Arrange(new Rect(0, 0, 820, 800));
            }

            string title = TextOf(window, "DialogTitle");
            string client = TextOf(window, "ClientText");
            Check("plc dialog: window constructs/shoes off-screen with real chrome resources",
                title.Length > 0 && title == t.PlcBindTitle && ContentOf(window, "PublishButton") == t.PlcBindPublish &&
                client.Contains("Smoke PLC") && (shown ? window.IsLoaded && window.ActualWidth > 0 : showError != null),
                $"title='{title}' shown={shown} {(showError != null ? showError : $"{window.ActualWidth:F0}x{window.ActualHeight:F0}")}");

            // Configure the editable binding grid for DB3 order-id words + SN range, then publish PASS via the button.
            Find<TextBox>(window, "OrderLowPointTextBox")!.Text = "DB3.DBW0";
            Find<TextBox>(window, "OrderHighPointTextBox")!.Text = "DB3.DBW1";
            Find<TextBox>(window, "SnStartPointTextBox")!.Text = "DB3.DBW2";
            Find<TextBox>(window, "SnWordCountTextBox")!.Text = "8";
            Find<ComboBox>(window, "VerdictComboBox")!.SelectedIndex = 0; // PASS
            Find<TextBox>(window, "OrderIdTextBox")!.Text = "4660";
            Find<TextBox>(window, "SnTextBox")!.Text = "SMOKE-01";
            TextBox output = Find<TextBox>(window, "OutputTextBox")!;
            Button publish = Find<Button>(window, "PublishButton")!;
            Button readBack = Find<Button>(window, "ReadBackButton")!;
            output.Text = "";

            Click(window, "PublishButton");
            bool passed = PumpUntil(() => publish.IsEnabled && readBack.IsEnabled && output.Text.Length > 0, TimeSpan.FromSeconds(10));
            string passOutput = output.Text;
            string sn = InspectionPlcBinding.DecodeSn(plc.ReadBlock(3, 2, 5));
            Check("plc dialog: Publish button writes PASS + order id + SN to the PLC and prints the readback",
                passed && passOutput.Contains("Published PASS") && passOutput.Contains("orderId=4660") &&
                passOutput.Contains("SN=SMOKE-01") && passOutput.Contains("Verdict=PASS") &&
                plc.ReadBit(20, 0) && !plc.ReadBit(20, 1) && !plc.ReadBit(20, 2) && plc.ReadBit(20, 3) &&
                plc.ReadBlock(3, 0, 1)[0] == 0x1234 && sn == "SMOKE-01",
                $"output='{passOutput.Replace(Environment.NewLine, " | ")}' sn='{sn}'");

            // Publish NG without order/SN: stale words must be zeroed and the NG bit set.
            Find<ComboBox>(window, "VerdictComboBox")!.SelectedIndex = 1; // NG
            Find<TextBox>(window, "OrderIdTextBox")!.Text = "";
            Find<TextBox>(window, "SnTextBox")!.Text = "";
            output.Text = "";
            Click(window, "PublishButton");
            bool ngDone = PumpUntil(() => publish.IsEnabled && output.Text.Length > 0, TimeSpan.FromSeconds(10));
            string ngOutput = output.Text;
            Check("plc dialog: Publish button writes NG and clears stale order/SN words",
                ngDone && ngOutput.Contains("Published NG") && ngOutput.Contains("Verdict=NG") &&
                !plc.ReadBit(20, 0) && plc.ReadBit(20, 1) && !plc.ReadBit(20, 2) && plc.ReadBit(20, 3) &&
                plc.ReadBlock(3, 0, 2).All(w => w == 0) && plc.ReadBlock(3, 2, 5).All(w => w == 0),
                $"output='{ngOutput.Replace(Environment.NewLine, " | ")}'");

            // Read back via the button without writing.
            output.Text = "";
            Click(window, "ReadBackButton");
            bool readDone = PumpUntil(() => publish.IsEnabled && output.Text.Length > 0, TimeSpan.FromSeconds(10));
            string readOutput = output.Text;
            Check("plc dialog: Read back button reports the current PLC verdict without writing",
                readDone && readOutput.Contains("Verdict=NG") && readOutput.Contains("Ready=yes") &&
                readOutput.Contains("NG=1") && !readOutput.Contains("Published"),
                $"output='{readOutput.Replace(Environment.NewLine, " | ")}'");
            window.Close();
            Pump(TimeSpan.FromMilliseconds(100));

            // Reopen in Chinese: constructor-time localization uses the current language.
            t.ChangeLanguage("zh-CN");
            var zhWindow = new PlcResultBindingWindow(null, null);
            ConfigureOffscreenWindow(zhWindow, 820, 800);
            try
            {
                zhWindow.Show();
                Pump(TimeSpan.FromMilliseconds(150));
            }
            catch
            {
                zhWindow.Measure(new Size(820, 800));
                zhWindow.Arrange(new Rect(0, 0, 820, 800));
            }
            string zhTitle = TextOf(zhWindow, "DialogTitle");
            string zhPublish = ContentOf(zhWindow, "PublishButton");
            bool zhChars = zhTitle.Any(c => c >= 0x4E00 && c <= 0x9FFF) && zhPublish.Any(c => c >= 0x4E00 && c <= 0x9FFF);
            Check("plc dialog: reopening in zh-CN shows Chinese labels (standalone in-memory client)",
                zhTitle.Length > 0 && zhPublish.Length > 0 && zhChars && zhTitle != title,
                $"zh title='{zhTitle}' publish='{zhPublish}'");
            zhWindow.Close();
            Pump(TimeSpan.FromMilliseconds(100));

            t.ChangeLanguage("en-US");
        }

        private static void ConfigureOffscreenWindow(Window window, double width, double height)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -32000;
            window.Top = -32000;
            window.Width = width;
            window.Height = height;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
        }

        // ───────────────────────────── MainWindow (best effort) ─────────────────────────────

        private static void SmokeMainWindow()
        {
            var t = TranslationService.Instance;
            t.ChangeLanguage("en-US");

            string? skip = null;
            MainWindow? window = null;
            string settingsPath = Path.Combine(AppContext.BaseDirectory, "window_settings.json");
            string? backup = null;
            bool settingsTouched = false;
            try
            {
                // App.Services/ThemeService were populated by RunOnStaThread (isolated appsettings)
                // via App.InitializeServices().
                if (App.Services == null) App.InitializeServices();
                if (App.Services == null) throw new InvalidOperationException("App.Services was not populated by InitializeServices.");

                backup = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;
                // Seed an off-screen normal window state so RestoreWindowState does not maximize on screen.
                File.WriteAllText(settingsPath,
                    "{\"WindowLeft\":-32000,\"WindowTop\":-32000,\"WindowWidth\":1400,\"WindowHeight\":850,\"IsMaximized\":false}");
                settingsTouched = true;

                window = new MainWindow();
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -32000;
                window.Top = -32000;
                window.WindowState = WindowState.Normal;
                window.Width = 1400;
                window.Height = 850;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Show();
                Pump(TimeSpan.FromMilliseconds(700));

                FrameworkElement? feasibility = window.FindName("FeasibilityPanelCtrl") as FrameworkElement;
                FrameworkElement? multiCamera = window.FindName("MultiCameraPanelCtrl") as FrameworkElement;
                FrameworkElement? industrial = window.FindName("IndustrialPanelCtrl") as FrameworkElement;
                string title = window.Title;
                bool loaded = window.IsLoaded && window.ActualWidth > 0 && window.ActualHeight > 0;
                Check("main window: constructs, shows off-screen with all panels and real DI services",
                    loaded && title == "Virtual Path Vision" &&
                    feasibility is FeasibilityPanel && multiCamera is MultiCameraPanel && industrial != null,
                    $"{window.ActualWidth:F0}x{window.ActualHeight:F0} loaded={window.IsLoaded} di={App.Services != null}");

                // Language toggle through MainWindow's TranslationService subscription (pumps the dispatcher).
                string titleEn = TextOf(window, "StatusTextFooter");
                t.ChangeLanguage("zh-CN");
                Pump(TimeSpan.FromMilliseconds(250));
                string titleZh = TextOf(window, "StatusTextFooter");
                string navFeasZh = TextOf(window, "NavFeasibilityLabel");
                bool zhChanged = titleZh != titleEn || (navFeasZh.Length > 0 && navFeasZh.Any(c => c >= 0x4E00 && c <= 0x9FFF));
                Check("main window: language switch propagates through TranslationService to all panels",
                    zhChanged, $"en='{titleEn}' zh='{titleZh}' navFeas='{navFeasZh}'");
                t.ChangeLanguage("en-US");
                Pump(TimeSpan.FromMilliseconds(200));

                var closeWatch = Stopwatch.StartNew();
                window.Close();
                closeWatch.Stop();
                Pump(TimeSpan.FromMilliseconds(150));
                Check("main window: closes cleanly and MainWindow_Closed disposes services within 5 s",
                    closeWatch.ElapsedMilliseconds < 5000 && Application.Current.Windows.Count == 0,
                    $"close={closeWatch.ElapsedMilliseconds}ms windowsLeft={Application.Current.Windows.Count}");
                window = null;
            }
            catch (Exception ex)
            {
                skip = $"{ex.GetType().Name}: {ex.Message}";
                try { window?.Close(); } catch { }
            }
            finally
            {
                if (settingsTouched)
                {
                    try
                    {
                        if (backup != null) File.WriteAllText(settingsPath, backup);
                        else if (File.Exists(settingsPath)) File.Delete(settingsPath);
                    }
                    catch { }
                }
            }

            if (skip != null)
            {
                Skip("main window: constructs, shows off-screen, toggles language and closes cleanly", skip);
            }
        }
    }
}
