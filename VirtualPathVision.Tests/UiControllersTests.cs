using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using VirtualPathVision.CameraBridge;
using VirtualPathVision.Feasibility;
using VirtualPathVision.Industrial;
using VirtualPathVision.Industrial.Plc;
using VirtualPathVision.Inspection;
using VirtualPathVision.MultiCamera;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Headless tests for the WPF panels' extracted view-model logic:
    /// <see cref="FeasibilityPanelController"/> (form → request → run/cancel/save),
    /// <see cref="PlcResultBindingController"/> (binding grid parsing, publish/read-back against the
    /// in-memory PLC) and <see cref="MultiCameraPanelController"/> (editor validation, registry
    /// persistence/resilience and running sessions against fake CameraBridge servers).
    /// </summary>
    internal static class UiControllersTests
    {
        private static int _passed;
        private static int _failed;
        private static string _tempRoot = "";

        public static int Run()
        {
            Console.WriteLine("=== UI controller tests ===");
            _passed = 0;
            _failed = 0;
            _tempRoot = Path.Combine(Path.GetTempPath(), "vpv-tests", "ui-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_tempRoot);
            try
            {
                Case("feasibility form → request", FeasibilityForm_BuildsRequests);
                Case("feasibility run (fake detector)", FeasibilityRun_SyntheticWithFakeDetector);
                Case("feasibility invalid form / domain error", FeasibilityRun_InvalidFormAndDomainErrors);
                Case("feasibility cancel", FeasibilityRun_Cancel);
                Case("feasibility save report", FeasibilitySaveReport_WritesIndentedJson);
                Case("plc binding grid parsing", PlcBinding_ParsesAndValidatesGrid);
                Case("plc publish + read back", PlcBinding_PublishReadBackWithMemoryPlc);
                Case("plc standalone memory plc", PlcBinding_StandaloneMemoryPlcSeedsWordBlocks);
                Case("multi-camera form + persistence", MultiCamera_FormAddUpdateRemovePersist);
                Case("multi-camera load / save resilience", MultiCamera_LoadAndSaveResilience);
                Case("multi-camera run sessions", MultiCamera_RunSessionsAndPersistIntrinsics);
            }
            finally
            {
                try { Directory.Delete(_tempRoot, true); } catch { }
            }

            Console.WriteLine($"=== UI controller tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        // ───────────────────────────── harness ─────────────────────────────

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

        private static T Await<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        private static void Await(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        private static bool Throws<T>(Action action) where T : Exception
        {
            try { action(); } catch (T) { return true; } catch { return false; }
            return false;
        }

        private static string NewTempDir(string name)
        {
            string dir = Path.Combine(_tempRoot, name + "-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static FeasibilityDetection DetectLabelOnly(Mat frame, FeasibilitySampleDescriptor sample)
            => new(sample.IsDefect, sample.IsDefect ? DefectClass.Scratch : DefectClass.None, sample.IsDefect ? 0.9 : 0.0);

        private static CameraBridgeOptions FastOptions() => new()
        {
            MaxRetries = 1,
            RequestTimeout = TimeSpan.FromMilliseconds(800),
            StreamReadTimeout = TimeSpan.FromMilliseconds(800),
            RetryBaseDelay = TimeSpan.FromMilliseconds(10),
            RetryBackoffFactor = 2.0,
            MaxRetryDelay = TimeSpan.FromMilliseconds(40),
            MaxStreamReconnects = 0,
            PairDepthOnStream = true,
            DecodeRgbOnStream = false,
            IntrinsicsRefreshInterval = 0
        };

        // ───────────────────────────── feasibility panel ─────────────────────────────

        private static void FeasibilityForm_BuildsRequests()
        {
            var controller = new FeasibilityPanelController();
            Check("feas form: default request is a synthetic run with the documented defaults",
                controller.TryBuildRequest(out FeasibilityRequest? defaultRequest, out string? defaultError) &&
                defaultError == null && defaultRequest != null &&
                defaultRequest.CameraSource?.Type == "synthetic" &&
                defaultRequest.SampleCount == 30 && defaultRequest.Seed == 42 &&
                defaultRequest.MinDetectionRate == 0.9 && defaultRequest.MaxFalsePositiveRate == 0.05 &&
                defaultRequest.AlgorithmProfile == null && defaultRequest.ScenarioId == null && defaultRequest.ProductId == null &&
                defaultRequest.DefectSpec != null && defaultRequest.DefectSpec.MinSizeMm == 0.4 && defaultRequest.DefectSpec.MaxSizeMm == 2.0 &&
                defaultRequest.DefectSpec.DefectTypes != null &&
                defaultRequest.DefectSpec.DefectTypes.SequenceEqual(new[] { "scratch", "spot", "stain" }),
                defaultError ?? "no error");

            controller.SourceMode = FeasibilityPanelController.SourceCameraBridge;
            controller.CameraBaseUrl = " http://127.0.0.1:18080/ ";
            controller.LiveLabels = "good, Scratch, good";
            controller.SampleCount = "3";
            controller.ScenarioId = " scn_live ";
            controller.ProductId = " p-1 ";
            controller.AlgorithmProfile = "surface-defect-v1";
            controller.DefectTypes = "Scratch; spot, scratch, ,STAIN";
            Check("feas form: cameraBridge mode builds a live source with frame count and labels",
                controller.TryBuildRequest(out FeasibilityRequest? live, out string? liveError) && liveError == null && live != null &&
                live.CameraSource?.Type == "cameraBridge" && live.CameraSource.BaseUrl == "http://127.0.0.1:18080/" &&
                live.CameraSource.FrameCount == 3 && live.CameraSource.Labels != null &&
                live.CameraSource.Labels.SequenceEqual(new[] { "good", "scratch", "good" }) &&
                live.SampleCount == 3 && live.ScenarioId == "scn_live" && live.ProductId == "p-1" &&
                live.AlgorithmProfile == "surface-defect-v1" &&
                live.DefectSpec!.DefectTypes!.SequenceEqual(new[] { "scratch", "spot", "stain" }),
                liveError ?? "no error");

            controller.LiveLabels = "  ";
            controller.SampleCount = "";
            Check("feas form: empty labels / sample count become nulls (validator defaults apply)",
                controller.TryBuildRequest(out FeasibilityRequest? live2, out _) && live2 != null &&
                live2.CameraSource?.Labels == null && live2.CameraSource?.FrameCount == null && live2.SampleCount == null);

            controller.SourceMode = FeasibilityPanelController.SourceDataset;
            controller.DatasetDir = " C:\\data\\feas-set ";
            controller.SampleCount = "12";
            controller.Seed = "";
            controller.MinDetectionRate = "";
            controller.MaxFalsePositiveRate = "";
            controller.DefectTypes = "";
            controller.MinSizeMm = "";
            controller.MaxSizeMm = "";
            Check("feas form: dataset mode builds a dataset source and leaves optional fields null",
                controller.TryBuildRequest(out FeasibilityRequest? ds, out string? dsError) && dsError == null && ds != null &&
                ds.CameraSource?.Type == "dataset" && ds.CameraSource.DatasetDir == "C:\\data\\feas-set" &&
                ds.SampleCount == 12 && ds.Seed == null && ds.MinDetectionRate == null && ds.MaxFalsePositiveRate == null &&
                ds.DefectSpec!.DefectTypes == null && ds.DefectSpec.MinSizeMm == null && ds.DefectSpec.MaxSizeMm == null,
                dsError ?? "no error");

            // Invalid inputs produce a message and no request.
            var invalidCases = new (string Name, Action<FeasibilityPanelController> Mutate, string Expect)[]
            {
                ("non-numeric sample count", c => { c.SourceMode = "synthetic"; c.SampleCount = "abc"; }, "sampleCount"),
                ("negative sample count", c => { c.SourceMode = "synthetic"; c.SampleCount = "-1"; }, "sampleCount"),
                ("non-numeric seed", c => { c.SourceMode = "synthetic"; c.SampleCount = "5"; c.Seed = "1.5"; }, "seed"),
                ("non-numeric min size", c => { c.Seed = "1"; c.MinSizeMm = "abc"; }, "minSizeMm"),
                ("non-positive min size", c => { c.MinSizeMm = "0"; }, "minSizeMm"),
                ("max size below min size", c => { c.MinSizeMm = "1"; c.MaxSizeMm = "0.5"; }, "maxSizeMm"),
                ("detection rate above 1", c => { c.MinSizeMm = "0.4"; c.MaxSizeMm = "2.0"; c.MinDetectionRate = "1.2"; }, "minDetectionRate"),
                ("false positive rate below 0", c => { c.MinDetectionRate = "0.9"; c.MaxFalsePositiveRate = "-0.1"; }, "maxFalsePositiveRate"),
                ("profile too long", c => { c.MaxFalsePositiveRate = "0.05"; c.AlgorithmProfile = new string('a', 129); }, "algorithmProfile"),
                ("bad CameraBridge URL", c => { c.SourceMode = "cameraBridge"; c.CameraBaseUrl = "ftp://host"; }, "CameraBridge URL"),
                ("missing dataset folder", c => { c.SourceMode = "dataset"; c.DatasetDir = "  "; }, "Dataset folder"),
                ("unknown source mode", c => { c.SourceMode = "carrier-pigeon"; }, "Unsupported source mode"),
            };
            bool allRejected = true;
            string failedCase = "";
            foreach ((string name, Action<FeasibilityPanelController> mutate, string expect) in invalidCases)
            {
                var bad = new FeasibilityPanelController();
                mutate(bad);
                bool rejected = !bad.TryBuildRequest(out FeasibilityRequest? request, out string? error) &&
                                request == null && error != null && error.Contains(expect, StringComparison.OrdinalIgnoreCase);
                if (!rejected) { allRejected = false; failedCase = name; break; }
            }
            Check("feas form: every invalid field is rejected with a field-specific message", allRejected, failedCase);
        }

        private static void FeasibilityRun_SyntheticWithFakeDetector()
        {
            string artifacts = NewTempDir("ui-feas");
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = artifacts }, DetectLabelOnly);
            var controller = new FeasibilityPanelController(new FeasibilityRunService(validator));
            controller.SampleCount = "12";
            controller.DefectTypes = "scratch, spot";
            controller.MinSizeMm = "0.5";
            controller.MaxSizeMm = "2.0";
            controller.Seed = "5";
            controller.ScenarioId = "scn_ui";

            int stateEvents = 0;
            controller.StateChanged += () => Interlocked.Increment(ref stateEvents);
            FeasibilityRecord? record = Await(controller.RunAsync());

            Check("feas run: returns and stores a feasible report through FeasibilityRunService",
                record != null && record.Report.Feasible && record.Report.SampleCount == 12 &&
                record.Report.DetectionRate == 1.0 && record.Report.FalsePositiveRate == 0.0 &&
                record.Report.ScenarioId == "scn_ui" && record.Report.AlgorithmProfile == FeasibilityValidator.DefaultAlgorithmProfile &&
                record.Report.DefectTypeBreakdown.Count == 2 &&
                // 12 samples = 3 clean + 9 defects spread over scratch (5) and spot (4)
                record.Report.DefectTypeBreakdown.Single(b => b.DefectType == "scratch") is { Total: 5, Detected: 5 } &&
                record.Report.DefectTypeBreakdown.Single(b => b.DefectType == "spot") is { Total: 4, Detected: 4 } &&
                record.Report.MinDefectSizeMm == 0.5,
                record == null ? "<null>" : $"feasible={record.Report.Feasible} samples={record.Report.SampleCount} min={record.Report.MinDefectSizeMm}");
            Check("feas run: controller state reflects completion (last record, no error, not busy)",
                ReferenceEquals(controller.LastRecord, record) && ReferenceEquals(controller.LastReport, record?.Report) &&
                controller.LastError == null && !controller.LastRunCancelled && !controller.IsBusy &&
                controller.Service.Store.Count == 1 && controller.Service.Store.Latest?.Id == record?.Id);
            Check("feas run: busy state transitions raised StateChanged (at least start + finish)",
                stateEvents >= 2, $"events={stateEvents}");
            Check("feas run: evidence files referenced by the report exist",
                record?.Report.EvidenceRefs != null && record.Report.EvidenceRefs.Count == 12 &&
                record.Report.EvidenceRefs.All(r => File.Exists(Path.IsPathRooted(r) ? r : Path.GetFullPath(r))),
                $"{record?.Report.EvidenceRefs?.Count} refs");
            Check("feas run: summary formatters render rates and sizes",
                FeasibilityPanelController.FormatRate(0.934) == "93.4%" && FeasibilityPanelController.FormatRate(null) == "—" &&
                FeasibilityPanelController.FormatMm(0.5) == "0.5 mm" && FeasibilityPanelController.FormatMm(null) == "—");
        }

        private static void FeasibilityRun_InvalidFormAndDomainErrors()
        {
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = "" }, DetectLabelOnly);
            var controller = new FeasibilityPanelController(new FeasibilityRunService(validator));

            controller.SampleCount = "not-a-number";
            FeasibilityRecord? badForm = Await(controller.RunAsync());
            Check("feas errors: invalid form sets LastError without running or storing",
                badForm == null && controller.LastError != null && controller.LastError.Contains("sampleCount") &&
                !controller.IsBusy && !controller.LastRunCancelled && controller.Service.Store.Count == 0,
                controller.LastError ?? "");

            controller.SampleCount = "6";
            controller.SourceMode = FeasibilityPanelController.SourceDataset;
            controller.DatasetDir = Path.Combine(_tempRoot, "does-not-exist");
            FeasibilityRecord? missing = Await(controller.RunAsync());
            Check("feas errors: validator domain errors (missing dataset) surface in LastError",
                missing == null && controller.LastError != null &&
                controller.LastError.Contains("not found", StringComparison.OrdinalIgnoreCase) &&
                !controller.IsBusy && controller.Service.Store.Count == 0 && controller.LastRecord == null,
                controller.LastError ?? "");

            string? lastError = controller.LastError;
            Await(controller.RunAsync()); // failing again resets prior error state deterministically
            Check("feas errors: repeated failure keeps the controller usable", controller.LastError != null &&
                lastError != null && !controller.IsBusy);
        }

        private static void FeasibilityRun_Cancel()
        {
            using var started = new ManualResetEventSlim(false);
            int calls = 0;
            var validator = new FeasibilityValidator(
                new FeasibilityOptions { ArtifactsRoot = "" },
                (frame, sample) =>
                {
                    if (Interlocked.Increment(ref calls) == 1) started.Set();
                    Thread.Sleep(40);
                    return DetectLabelOnly(frame, sample);
                });
            var controller = new FeasibilityPanelController(new FeasibilityRunService(validator));
            controller.SampleCount = "60";

            Task<FeasibilityRecord?> run = controller.RunAsync();
            bool entered = started.Wait(TimeSpan.FromSeconds(5));
            bool busyDuringRun = controller.IsBusy;
            controller.Cancel();
            FeasibilityRecord? result = Await(run);

            Check("feas cancel: run starts asynchronously and reports busy while evaluating",
                entered && busyDuringRun, $"entered={entered} busy={busyDuringRun}");
            Check("feas cancel: Cancel() stops the run (null result, cancelled flag, no error, not busy)",
                result == null && controller.LastRunCancelled && controller.LastError == null &&
                !controller.IsBusy && controller.LastRecord == null && controller.Service.Store.Count == 0,
                $"cancelled={controller.LastRunCancelled} error={controller.LastError}");
            Check("feas cancel: cancelled run stops early instead of evaluating every sample", Volatile.Read(ref calls) < 60, $"calls={calls}");
        }

        private static void FeasibilitySaveReport_WritesIndentedJson()
        {
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = "" }, DetectLabelOnly);
            var controller = new FeasibilityPanelController(new FeasibilityRunService(validator));
            controller.SampleCount = "6";
            FeasibilityRecord? record = Await(controller.RunAsync());
            string path = Path.Combine(NewTempDir("report"), "nested", "feasibility-report.json");
            string saved = FeasibilityPanelController.SaveReport(record!.Report, path);
            string json = File.ReadAllText(saved);
            FeasibilityReport? roundTrip = FeasibilityJson.DeserializeReport(json);

            Check("feas save: SaveReport writes indented JSON that round-trips to the same report",
                File.Exists(path) && saved == Path.GetFullPath(path) && json.Contains('\n') && json.Contains("  \"") &&
                roundTrip != null && roundTrip.Feasible && roundTrip.SampleCount == 6 &&
                roundTrip.DetectionRate == 1.0 && roundTrip.FalsePositiveRate == 0.0 &&
                (roundTrip.EvidenceRefs == null || roundTrip.EvidenceRefs.Count == 0),
                $"{json.Length} chars");
            Check("feas save: empty path rejected", Throws<ArgumentException>(() => FeasibilityPanelController.SaveReport(record.Report, " ")));
        }

        // ───────────────────────────── PLC result binding ─────────────────────────────

        private static void PlcBinding_ParsesAndValidatesGrid()
        {
            Check("plc bind: bit addresses M<byte>.<bit> parsed (case-insensitive, trimmed)",
                PlcResultBindingController.TryParsePoint("M20.0", out PlcPoint p1, out _) && p1 == PlcPoint.Bit(20, 0) &&
                PlcResultBindingController.TryParsePoint(" m20.3 ", out PlcPoint p2, out _) && p2 == PlcPoint.Bit(20, 3) &&
                PlcResultBindingController.TryParsePoint("M0.7", out PlcPoint p3, out _) && p3 == PlcPoint.Bit(0, 7));
            Check("plc bind: word addresses DB<block>.DBW<n> / DB<block>.<n> parsed",
                PlcResultBindingController.TryParsePoint("DB3.DBW0", out PlcPoint w1, out _) && w1 == PlcPoint.Word(3, 0) &&
                PlcResultBindingController.TryParsePoint("db3.2", out PlcPoint w2, out _) && w2 == PlcPoint.Word(3, 2) &&
                PlcResultBindingController.TryParsePoint("DB10.DW4", out PlcPoint w3, out _) && w3 == PlcPoint.Word(10, 4));
            Check("plc bind: malformed addresses rejected with a message",
                !PlcResultBindingController.TryParsePoint("M20.8", out _, out string? e1) && e1 != null &&
                !PlcResultBindingController.TryParsePoint("DB0.DBW0", out _, out _) &&
                !PlcResultBindingController.TryParsePoint("DB3.DBWx", out _, out _) &&
                !PlcResultBindingController.TryParsePoint("X1.2", out _, out _) &&
                !PlcResultBindingController.TryParsePoint("", out _, out _) &&
                !PlcResultBindingController.TryParsePoint("DB3", out _, out _));

            var controller = new PlcResultBindingController();
            Check("plc bind: default grid reproduces the default InspectionPlcBinding",
                controller.TryBuildBinding(out InspectionPlcBinding? defaults, out string? defaultError) && defaultError == null && defaults != null &&
                defaults.PassBit == PlcPoint.Bit(20, 0) && defaults.NgBit == PlcPoint.Bit(20, 1) &&
                defaults.RecheckBit == PlcPoint.Bit(20, 2) && defaults.ResultReadyBit == PlcPoint.Bit(20, 3) &&
                defaults.OrderIdLowWord == null && defaults.OrderIdHighWord == null && defaults.SnWordStart == null,
                defaultError ?? "no error");

            controller.ReadyPoint = "";
            Check("plc bind: empty ready point disables the latch",
                controller.TryBuildBinding(out InspectionPlcBinding? noReady, out _) && noReady != null && noReady.ResultReadyBit == null);

            controller.ReadyPoint = "M20.3";
            controller.OrderIdLowPoint = "DB3.DBW0";
            controller.OrderIdHighPoint = "DB3.1";
            controller.SnStartPoint = "DB3.DBW2";
            controller.SnWordCount = "8";
            Check("plc bind: optional order-id and SN word points are mapped",
                controller.TryBuildBinding(out InspectionPlcBinding? words, out string? wordsError) && wordsError == null && words != null &&
                words.OrderIdLowWord == PlcPoint.Word(3, 0) && words.OrderIdHighWord == PlcPoint.Word(3, 1) &&
                words.SnWordStart == PlcPoint.Word(3, 2) && words.SnWordCount == 8,
                wordsError ?? "no error");

            var invalidCases = new (string Name, Action<PlcResultBindingController> Mutate, string Expect)[]
            {
                ("word point as verdict bit", c => { c.OrderIdLowPoint = ""; c.OrderIdHighPoint = ""; c.SnStartPoint = ""; c.PassPoint = "DB3.DBW0"; }, "PASS"),
                ("malformed verdict bit", c => { c.PassPoint = "M20.9"; }, "PASS"),
                ("duplicate verdict bits", c => { c.PassPoint = "M20.1"; }, "distinct"),
                ("ready bit equals verdict bit", c => { c.PassPoint = "M20.0"; c.ReadyPoint = "M20.1"; }, "READY"),
                ("order high without low", c => { c.ReadyPoint = "M20.3"; c.OrderIdLowPoint = ""; c.OrderIdHighPoint = "DB3.DBW1"; }, "OrderIdLowWord"),
                ("bit point as SN start", c => { c.OrderIdHighPoint = ""; c.SnStartPoint = "M21.0"; }, "SN_START"),
                ("SN range overlaps order low", c => { c.OrderIdLowPoint = "DB3.DBW0"; c.OrderIdHighPoint = ""; c.SnStartPoint = "DB3.DBW0"; }, "overlap"),
                ("non-numeric SN word count", c => { c.OrderIdLowPoint = ""; c.SnStartPoint = ""; c.SnWordCount = "many"; }, "SN word count"),
                ("zero SN word count", c => { c.SnWordCount = "0"; }, "SnWordCount"),
            };
            bool allRejected = true;
            string failed = "";
            foreach ((string name, Action<PlcResultBindingController> mutate, string expect) in invalidCases)
            {
                var bad = new PlcResultBindingController();
                mutate(bad);
                bool rejected = !bad.TryBuildBinding(out InspectionPlcBinding? binding, out string? error) &&
                                binding == null && error != null && error.Contains(expect, StringComparison.OrdinalIgnoreCase);
                if (!rejected) { allRejected = false; failed = name + " → " + (error ?? "no error"); break; }
            }
            Check("plc bind: invalid grids are rejected with a specific message", allRejected, failed);
        }

        private static void PlcBinding_PublishReadBackWithMemoryPlc()
        {
            using var plc = new InMemoryPlcClient();
            var controller = new PlcResultBindingController(plc);
            controller.OrderIdLowPoint = "DB3.DBW0";
            controller.OrderIdHighPoint = "DB3.DBW1";
            controller.SnStartPoint = "DB3.DBW2";
            controller.SnWordCount = "8";

            PlcPublishedResult pass = Await(controller.PublishAsync(InspectionVerdict.Pass, 70000, "ABC123"));
            Check("plc bind publish: PASS writes verdict bits, order id and SN, sets ready and reads back",
                pass.Verdict == InspectionVerdict.Pass && pass.WriteOperations == 8 &&
                pass.Readback.Verdict == InspectionVerdict.Pass && pass.Readback.HasSingleVerdict &&
                pass.Readback.PassBit && !pass.Readback.NgBit && !pass.Readback.RecheckBit && pass.Readback.Ready &&
                pass.Readback.OrderId == 70000 && pass.Readback.Sn == "ABC123" &&
                plc.ReadBit(20, 0) && !plc.ReadBit(20, 1) && !plc.ReadBit(20, 2) && plc.ReadBit(20, 3),
                $"writes={pass.WriteOperations} order={pass.Readback.OrderId} sn={pass.Readback.Sn}");
            Check("plc bind publish: shared client is auto-connected and not owned by the controller",
                plc.State == DeviceDriverState.Connected && !controller.IsStandalone &&
                controller.ClientDescription == plc.Name,
                controller.ClientDescription);

            string passText = PlcResultBindingController.Describe(pass);
            Check("plc bind publish: outcome description includes verdict, order id, SN and read back",
                passText.Contains("PASS") && passText.Contains("70000") && passText.Contains("ABC123") &&
                passText.Contains("Read back:") && passText.Contains("Ready=yes"),
                passText.Replace(Environment.NewLine, " | "));

            PlcPublishedResult ng = Await(controller.PublishAsync(InspectionVerdict.Ng));
            Check("plc bind publish: NG clears stale order id / SN words and switches the active bit",
                ng.Readback.Verdict == InspectionVerdict.Ng && ng.Readback.NgBit && !ng.Readback.PassBit && ng.Readback.Ready &&
                ng.Readback.OrderId == 0 && ng.Readback.Sn == string.Empty &&
                !plc.ReadBit(20, 0) && plc.ReadBit(20, 1) && plc.ReadBlock(3, 0, 2).All(w => w == 0),
                $"order={ng.Readback.OrderId} sn='{ng.Readback.Sn}'");

            PlcPublishedResult recheck = Await(controller.PublishAsync(InspectionVerdict.Recheck, 42, "SN42"));
            PlcResultReadback readBack = Await(controller.ReadBackAsync());
            Check("plc bind: RECHECK publish followed by ReadBackAsync returns the same snapshot",
                recheck.Readback.Verdict == InspectionVerdict.Recheck && readBack.Verdict == InspectionVerdict.Recheck &&
                readBack.RecheckBit && !readBack.PassBit && !readBack.NgBit && readBack.Ready &&
                readBack.OrderId == 42 && readBack.Sn == "SN42",
                PlcResultBindingController.Describe(readBack));

            // Grid edits apply to the next operation; invalid edits fail without touching the PLC.
            controller.NgPoint = "M20.0";
            string? failure = null;
            try { Await(controller.PublishAsync(InspectionVerdict.Ng)); } catch (InvalidOperationException ex) { failure = ex.Message; }
            Check("plc bind publish: invalid binding is rejected before any write",
                failure != null && failure.Contains("distinct") && plc.ReadBit(20, 2) && !plc.ReadBit(20, 1),
                failure ?? "<no error>");

            // No ready latch configured: writes drop to 6 (3 bits + 2 order words + 1 SN block).
            controller.NgPoint = "M20.1";
            controller.ReadyPoint = "";
            PlcPublishedResult noLatch = Await(controller.PublishAsync(InspectionVerdict.Ng, 5, "X"));
            Check("plc bind publish: empty ready point removes the latch from the write sequence",
                noLatch.WriteOperations == 6 && noLatch.Readback.Ready && noLatch.Readback.Verdict == InspectionVerdict.Ng,
                $"writes={noLatch.WriteOperations}");

            // A manually corrupted bit pattern is flagged by the read-back description.
            plc.WriteBit(20, 0, true);
            PlcResultReadback corrupt = Await(controller.ReadBackAsync());
            string corruptText = PlcResultBindingController.Describe(corrupt);
            Check("plc bind: read-back warns when verdict bits are not one-hot",
                corrupt.Verdict == null && !corrupt.HasSingleVerdict && corruptText.Contains("not one-hot"), corruptText);

            controller.Dispose();
            Check("plc bind: disposing a controller with a shared client leaves the client usable",
                plc.State == DeviceDriverState.Connected && Throws<ObjectDisposedException>(() => Await(controller.ReadBackAsync())));
        }

        private static void PlcBinding_StandaloneMemoryPlcSeedsWordBlocks()
        {
            var controller = new PlcResultBindingController();
            Check("plc standalone: creates its own in-memory PLC",
                controller.IsStandalone && controller.Client is InMemoryPlcClient && controller.Client.State == DeviceDriverState.Disconnected,
                controller.ClientDescription);

            controller.OrderIdLowPoint = "DB5.DBW0";
            controller.OrderIdHighPoint = "DB5.DBW1";
            controller.SnStartPoint = "DB5.DBW2";
            controller.SnWordCount = "6";
            PlcPublishedResult published = Await(controller.PublishAsync(InspectionVerdict.Pass, 123456, "LOT-9"));
            PlcResultReadback readBack = Await(controller.ReadBackAsync());
            Check("plc standalone: optional word blocks are created on demand in the memory simulator",
                published.Readback.OrderId == 123456 && published.Readback.Sn == "LOT-9" &&
                readBack.OrderId == 123456 && readBack.Sn == "LOT-9" && readBack.Verdict == InspectionVerdict.Pass &&
                controller.Client.State == DeviceDriverState.Connected,
                $"order={readBack.OrderId} sn={readBack.Sn}");
            controller.Dispose();
            Check("plc standalone: dispose disconnects the owned simulator",
                controller.Client.State == DeviceDriverState.Disconnected &&
                Throws<ObjectDisposedException>(() => Await(controller.ReadBackAsync())));
        }

        // ───────────────────────────── multi-camera panel ─────────────────────────────

        private static void MultiCamera_FormAddUpdateRemovePersist()
        {
            string dir = NewTempDir("cam-registry");
            string path = Path.Combine(dir, "nested", "cameras.json");
            using var controller = new MultiCameraPanelController(path, FastOptions());
            Check("cam panel: starts empty when no registry file exists",
                controller.Registry.Count == 0 && controller.LastError == null && !controller.IsRunning &&
                controller.RegistryPath == Path.GetFullPath(path) && !File.Exists(path));

            Check("cam form: validations reject missing/partial/invalid fields",
                !MultiCameraPanelController.TryBuildRegistration("", "n", "", "", "http://127.0.0.1:8080", "", true, out _, out string? e1) && e1!.Contains("ID") &&
                !MultiCameraPanelController.TryBuildRegistration("cam1", "n", "", "", "", "", true, out _, out string? e2) && e2!.Contains("endpoint") &&
                !MultiCameraPanelController.TryBuildRegistration("cam1", "n", "", "", "ftp://host", "", true, out _, out string? e3) && e3!.Contains("http") &&
                !MultiCameraPanelController.TryBuildRegistration("cam1", "n", "", "", "", "-2", true, out _, out string? e4) && e4!.Contains("Device index") &&
                !MultiCameraPanelController.TryBuildRegistration("cam1", "n", "", "", "", "abc", true, out _, out string? e5) && e5!.Contains("Device index"));

            Check("cam form: endpoint camera registration is built with trimmed fields",
                MultiCameraPanelController.TryBuildRegistration(" cam-1 ", " Line camera ", " ST-10 ", " L1 ", " http://127.0.0.1:8080/ ", "", true, out CameraRegistration? r1, out _) &&
                r1 != null && r1.Id == "cam-1" && r1.Name == "Line camera" && r1.Station == "ST-10" && r1.Line == "L1" &&
                r1.EndpointUrl == "http://127.0.0.1:8080/" && r1.DeviceIndex == null && r1.Enabled);
            Check("cam form: local device camera registration is built from the device index alone",
                MultiCameraPanelController.TryBuildRegistration("cam-local", "", "", "", "", " 2 ", false, out CameraRegistration? r2, out _) &&
                r2 != null && r2.EndpointUrl == null && r2.DeviceIndex == 2 && !r2.Enabled);

            CameraDeviceSnapshot saved1 = Await(controller.SaveCameraAsync(r1!));
            CameraDeviceSnapshot saved2 = Await(controller.SaveCameraAsync(r2!));
            Check("cam panel: SaveCameraAsync adds cameras and persists JSON automatically",
                controller.Registry.Count == 2 && File.Exists(path) &&
                saved1.Status == CameraOnlineStatus.Offline && saved2.Status == CameraOnlineStatus.Offline &&
                controller.LastError == null,
                $"count={controller.Registry.Count}");

            string json = File.ReadAllText(path);
            Check("cam panel: persisted JSON uses schemaVersion 1.0 and camelCase camera fields",
                json.Contains("\"schemaVersion\": \"1.0\"") && json.Contains("\"cameras\"") &&
                json.Contains("\"id\": \"cam-1\"") && json.Contains("\"endpointUrl\": \"http://127.0.0.1:8080\"") &&
                json.Contains("\"deviceIndex\": 2") && json.Contains("\"enabled\": false"),
                json.Replace(Environment.NewLine, " "));

            r1!.Name = "Renamed camera";
            r1.Station = "ST-20";
            r1.Enabled = false;
            CameraDeviceSnapshot updated = Await(controller.SaveCameraAsync(r1));
            Check("cam panel: saving an existing id updates it in place",
                controller.Registry.Count == 2 && updated.Name == "Renamed camera" && updated.Station == "ST-20" &&
                !controller.Registry.Get("cam-1")!.Enabled && File.ReadAllText(path).Contains("Renamed camera"));

            Check("cam panel: invalid registration is rejected by the registry and leaves it unchanged",
                Throws<ArgumentException>(() => Await(controller.SaveCameraAsync(new CameraRegistration { Id = "bad id", EndpointUrl = "http://127.0.0.1:8080" }))) &&
                controller.Registry.Count == 2);

            Check("cam panel: removing existing/unknown cameras",
                Await(controller.RemoveCameraAsync("cam-local")) && !Await(controller.RemoveCameraAsync("cam-local")) &&
                !Await(controller.RemoveCameraAsync("nope")) && controller.Registry.Count == 1 &&
                !File.ReadAllText(path).Contains("cam-local"));

            // Load while running is refused; after stop it succeeds.
            Await(controller.StartAsync());
            bool rejectedReload = !controller.Load() && controller.LastError != null && controller.LastError.Contains("Stop");
            Await(controller.StopAsync());
            bool reloaded = controller.Load() && controller.LastError == null && controller.Registry.Count == 1;
            Check("cam panel: reload is refused while running and works after stopping", rejectedReload && reloaded,
                controller.LastError ?? "");

            // A fresh controller over the same file restores the registration.
            using var restored = new MultiCameraPanelController(path, FastOptions());
            CameraDeviceSnapshot? cam = restored.Registry.Get("cam-1");
            Check("cam panel: a new controller loads the persisted registrations",
                cam != null && cam.Name == "Renamed camera" && cam.Station == "ST-20" &&
                cam.EndpointUrl == "http://127.0.0.1:8080" && !cam.Enabled && cam.Status == CameraOnlineStatus.Offline,
                cam == null ? "<missing>" : $"{cam.Name} {cam.EndpointUrl} enabled={cam.Enabled}");
        }

        private static void MultiCamera_LoadAndSaveResilience()
        {
            string dir = NewTempDir("cam-bad");
            string malformed = Path.Combine(dir, "malformed.json");
            File.WriteAllText(malformed, "{ not json");
            using (var c1 = new MultiCameraPanelController(malformed, FastOptions()))
            {
                Check("cam resilience: malformed registry JSON surfaces in LastError without throwing",
                    c1.Registry.Count == 0 && c1.LastError != null && c1.LastError.Contains("could not be loaded"),
                    c1.LastError ?? "");
            }

            string version = Path.Combine(dir, "version.json");
            File.WriteAllText(version, "{\"schemaVersion\":\"9.9\",\"cameras\":[]}");
            using (var c2 = new MultiCameraPanelController(version, FastOptions()))
            {
                Check("cam resilience: unsupported registry schemaVersion surfaces in LastError",
                    c2.Registry.Count == 0 && c2.LastError != null && c2.LastError.Contains("could not be loaded"),
                    c2.LastError ?? "");
            }

            // Saving under a path whose parent is a file fails gracefully.
            string blocker = Path.Combine(dir, "blocker.txt");
            File.WriteAllText(blocker, "x");
            string badPath = Path.Combine(blocker, "cameras.json");
            using (var c3 = new MultiCameraPanelController(badPath, FastOptions()))
            {
                bool saved = c3.Save();
                Check("cam resilience: unwritable registry path is reported through LastError",
                    !saved && c3.LastError != null && c3.LastError.Contains("could not be saved"),
                    c3.LastError ?? "");
            }

            // A valid file with a disabled camera and a local camera loads.
            string valid = Path.Combine(dir, "valid.json");
            File.WriteAllText(valid,
                "{\"schemaVersion\":\"1.0\",\"cameras\":[" +
                "{\"id\":\"cam-a\",\"name\":\"A\",\"endpointUrl\":\"http://127.0.0.1:8080\",\"enabled\":true}," +
                "{\"id\":\"cam-b\",\"name\":\"B\",\"deviceIndex\":0,\"enabled\":false}]}");
            using (var c4 = new MultiCameraPanelController(valid, FastOptions()))
            {
                Check("cam resilience: valid registry with endpoint and local cameras loads",
                    c4.LastError == null && c4.Registry.Count == 2 &&
                    c4.Registry.Get("cam-a")?.EndpointUrl == "http://127.0.0.1:8080" &&
                    c4.Registry.Get("cam-b")?.DeviceIndex == 0 && c4.Registry.Get("cam-b")?.Enabled == false);
            }
        }

        private static void MultiCamera_RunSessionsAndPersistIntrinsics()
        {
            using var serverA = new FakeCameraBridgeServer { StreamIntervalMs = 10 };
            using var serverB = new FakeCameraBridgeServer { StreamIntervalMs = 10 };
            serverB.RgbJpeg = TestImages.Jpeg(200, 64, 48);
            serverA.Start();
            serverB.Start();
            string path = Path.Combine(NewTempDir("cam-run"), "cameras.json");

            using (var controller = new MultiCameraPanelController(path, FastOptions(), restartDelay: TimeSpan.FromMilliseconds(60)))
            {
                Await(controller.SaveCameraAsync(new CameraRegistration { Id = "cam-a", Name = "A", EndpointUrl = serverA.BaseUrl, Station = "ST-1" }));
                Await(controller.SaveCameraAsync(new CameraRegistration { Id = "cam-b", Name = "B", EndpointUrl = serverB.BaseUrl }));
                Await(controller.SaveCameraAsync(new CameraRegistration { Id = "cam-off", Name = "Off", EndpointUrl = serverA.BaseUrl, Enabled = false }));
                Await(controller.SaveCameraAsync(new CameraRegistration { Id = "cam-local", Name = "Local", DeviceIndex = 0 }));

                Await(controller.StartAsync());
                bool online = TestWait.Until(() =>
                {
                    IReadOnlyList<CameraDeviceSnapshot> list = controller.ListSnapshots();
                    CameraDeviceSnapshot? a = list.FirstOrDefault(x => x.Id == "cam-a");
                    CameraDeviceSnapshot? b = list.FirstOrDefault(x => x.Id == "cam-b");
                    return a is { Status: CameraOnlineStatus.Online } && b is { Status: CameraOnlineStatus.Online } &&
                           a.LastFrameUtc.HasValue && b.LastFrameUtc.HasValue &&
                           a.Intrinsics?.Width == 64 && b.Intrinsics?.Height == 48;
                }, 8000);
                IReadOnlyList<CameraDeviceSnapshot> snapshots = controller.ListSnapshots();
                CameraDeviceSnapshot? off = snapshots.FirstOrDefault(x => x.Id == "cam-off");
                CameraDeviceSnapshot? local = snapshots.FirstOrDefault(x => x.Id == "cam-local");
                Check("cam run: StartAsync launches one session per enabled endpoint camera and streams frames",
                    controller.IsRunning && controller.Manager.ActiveCameraCount == 2 && online &&
                    snapshots.Where(x => x.Id is "cam-a" or "cam-b").All(x => x.Status == CameraOnlineStatus.Online && x.Intrinsics != null && x.Fps >= 0),
                    $"sessions={controller.Manager.ActiveCameraCount} online={online} a={snapshots.FirstOrDefault(x => x.Id == "cam-a")?.Status} b={snapshots.FirstOrDefault(x => x.Id == "cam-b")?.Status}");
                Check("cam run: disabled and local-device cameras stay Offline",
                    off is { Status: CameraOnlineStatus.Offline } && off.ErrorMessage == null &&
                    local is { Status: CameraOnlineStatus.Offline } && !string.IsNullOrEmpty(local.ErrorMessage),
                    $"off={off?.Status} local={local?.Status} ({local?.ErrorMessage})");

                // Re-saving cam-b as disabled stops its session while cam-a keeps running.
                CameraRegistration camB = controller.Registry.Get("cam-b")!.Registration;
                camB.Enabled = false;
                Await(controller.SaveCameraAsync(camB));
                bool bStopped = TestWait.Until(() => controller.Registry.Get("cam-b")?.Status == CameraOnlineStatus.Offline, 3000);
                Check("cam run: disabling a camera stops its session and saves the change",
                    bStopped && controller.Manager.ActiveCameraCount == 1 && controller.Registry.Get("cam-a")?.Status == CameraOnlineStatus.Online &&
                    File.ReadAllText(path).Contains("\"id\": \"cam-b\"") && File.ReadAllText(path).Contains("\"enabled\": false"));

                camB.Enabled = true;
                Await(controller.SaveCameraAsync(camB));
                bool bBack = TestWait.Until(() => controller.Registry.Get("cam-b")?.Status == CameraOnlineStatus.Online, 5000);
                Check("cam run: re-enabling a camera restarts its session and streams again",
                    bBack && controller.Manager.ActiveCameraCount == 2,
                    $"b={controller.Registry.Get("cam-b")?.Status}");

                Await(controller.StopAsync());
                Check("cam run: StopAsync ends sessions, marks cameras Offline and saves the registry",
                    !controller.IsRunning && controller.Manager.ActiveCameraCount == 0 &&
                    controller.ListSnapshots().All(x => x.Status == CameraOnlineStatus.Offline) &&
                    File.Exists(path), $"sessions={controller.Manager.ActiveCameraCount}");
            }

            using (var restored = new MultiCameraPanelController(path, FastOptions()))
            {
                Check("cam run: cached intrinsics survive the restart via the saved registry",
                    restored.Registry.Count == 4 && restored.Registry.Get("cam-a")?.Intrinsics?.Width == 64 &&
                    restored.Registry.Get("cam-b")?.Intrinsics?.Width == 64 &&
                    restored.Registry.Get("cam-a")?.Status == CameraOnlineStatus.Offline &&
                    restored.Registry.Get("cam-a")?.Station == "ST-1");
            }
        }
    }
}
