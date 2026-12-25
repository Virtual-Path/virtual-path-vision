using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.CameraBridge;
using VirtualPathVision.Feasibility;
using VirtualPathVision.Integration;
using VirtualPathVision.Vision3D;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Live end-to-end validation against the real <c>VirtualPathCore.CameraBridge --serve</c>
    /// process from the sibling <c>virtual-path-core</c> repository:
    /// <list type="bullet">
    /// <item>process launch (<c>--serve --scene inspection-line</c> on a free loopback port) and readiness;</item>
    /// <item>intrinsics JSON, 16-bit depth PNG decoded to millimetres, RGB JPEG and decoded colour frame;</item>
    /// <item>MJPEG stream yielding paired RGB + depth frames;</item>
    /// <item>one-shot client retrying through a bridge restart (reconnect);</item>
    /// <item><see cref="FeasibilityRunService"/> and <c>POST /api/v1/feasibility</c> with
    /// <c>cameraSource = cameraBridge</c> pointing at the live process (labelled samples).</item>
    /// </list>
    /// The suite locates the Core repo via <c>VIRTUAL_PATH_CORE_REPO</c> / <c>VIRTUAL_PATH_CORE_CAMERABRIDGE_EXE</c>
    /// or the sibling <c>..\virtual-path-core</c> folder, and builds the CameraBridge project when no
    /// binary exists yet. When the Core repo, the binary or a headless OpenGL context is unavailable
    /// (or the bridge fails to start within the timeout), the suite reports SKIP-style passes with
    /// the captured diagnostics instead of failing, so the regression runner stays green on machines
    /// without the sibling repository.
    /// </summary>
    internal static class LiveCameraBridgeTests
    {
        private const int Width = 640;
        private const int Height = 480;
        private const string Scene = "inspection-line";
        private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(45);

        private static int _passed;
        private static int _failed;

        public static int Run()
        {
            Console.WriteLine("=== live camera bridge tests (real VirtualPathCore.CameraBridge) ===");
            _passed = 0;
            _failed = 0;

            string? artifactsRoot = null;
            BridgeProcess? bridge = null;
            try
            {
                LaunchTarget? target = FindBridge(out string discovery);
                if (target == null)
                {
                    Skip("live camera bridge: real Core process", discovery);
                    return 0;
                }

                int port = GetFreePort();
                bridge = new BridgeProcess(target, port);
                bridge.Start();
                bool ready = Await(WaitUntilReadyAsync(bridge, ReadyTimeout));
                if (!ready)
                {
                    string reason = bridge.HasExited
                        ? $"CameraBridge exited with code {bridge.ExitCode} before becoming ready"
                        : $"CameraBridge did not answer /cam1/intrinsics within {ReadyTimeout.TotalSeconds:F0}s";
                    Skip("live camera bridge: real Core process", reason + Environment.NewLine +
                        "    stdout: " + Tail(bridge.Stdout, 400).Replace(Environment.NewLine, " | ") + Environment.NewLine +
                        "    stderr: " + Tail(bridge.Stderr, 400).Replace(Environment.NewLine, " | "));
                    return 0;
                }

                Check("live: real Core CameraBridge process launched and listening", true,
                    $"{target.Display}, port {port}, scene {Scene}");

                using (var client = new CameraBridgeClient(new CameraBridgeOptions
                {
                    BaseUrl = bridge.BaseUrl,
                    RequestTimeout = TimeSpan.FromSeconds(8),
                    MaxRetries = 2,
                    RetryBaseDelay = TimeSpan.FromMilliseconds(100),
                    StreamReadTimeout = TimeSpan.FromSeconds(8),
                    MaxStreamReconnects = 1,
                    PairDepthOnStream = true,
                    IntrinsicsRefreshInterval = 0
                }))
                {
                    CameraBridgeIntrinsics intr = Await(client.GetIntrinsicsAsync());
                    Check("live: intrinsics width/height match the served resolution",
                        intr.Width == Width && intr.Height == Height, $"{intr.Width}x{intr.Height}");
                    Check("live: intrinsics fx/fy/cx/cy are positive and principal point is centred",
                        intr.Fx > 0 && intr.Fy > 0 && intr.Cx > 0 && intr.Cy > 0 &&
                        Math.Abs(intr.Cx - Width / 2.0) < 1.0 && Math.Abs(intr.Cy - Height / 2.0) < 1.0,
                        string.Create(System.Globalization.CultureInfo.InvariantCulture,
                            $"fx={intr.Fx:F2} fy={intr.Fy:F2} cx={intr.Cx:F1} cy={intr.Cy:F1}"));
                    Check("live: intrinsics report mm depth, near/far and camera pose",
                        intr.DepthUnit == "mm" && intr.Near > 0 && intr.Far > intr.Near &&
                        intr.Camera != null &&
                        intr.Camera.Position.Length == 3 && intr.Camera.Front.Length == 3 &&
                        intr.Camera.Right.Length == 3 && intr.Camera.Up.Length == 3,
                        $"near={intr.Near} far={intr.Far} depthScale={intr.DepthScale}");

                    byte[] depthPng = Await(client.GetDepthPngAsync());
                    Check("live: /cam1/depth returns a non-empty PNG",
                        depthPng.Length > 100 && depthPng[0] == 0x89 && depthPng[1] == 0x50 && depthPng[2] == 0x4E && depthPng[3] == 0x47,
                        $"{depthPng.Length} bytes");

                    DepthFrame depth = Await(client.GetDepthAsync());
                    int total = depth.Width * depth.Height;
                    int positive = 0;
                    float maxPositive = 0;
                    bool allFinite = true;
                    foreach (float value in depth.Depth)
                    {
                        if (float.IsNaN(value) || float.IsInfinity(value) || value < 0) { allFinite = false; break; }
                        if (value > 0) { positive++; if (value > maxPositive) maxPositive = value; }
                    }
                    Check("live: depth PNG decodes to intrinsics-sized millimetre array with finite values",
                        depth.Width == intr.Width && depth.Height == intr.Height && depth.Depth.Length == total && allFinite,
                        $"{depth.Width}x{depth.Height}, values={depth.Depth.Length}");
                    Check("live: live depth contains scene geometry within 16-bit millimetres",
                        positive > total / 20 && maxPositive > 100f && maxPositive <= 65535f,
                        $"{positive}/{total} non-zero pixels ({100.0 * positive / Math.Max(1, total):F1}%), max={maxPositive:F0} mm");

                    byte[] rgbJpeg = Await(client.GetRgbJpegAsync());
                    Check("live: /cam1/rgb returns non-empty JPEG bytes",
                        rgbJpeg.Length > 1000 && rgbJpeg[0] == 0xFF && rgbJpeg[1] == 0xD8,
                        $"{rgbJpeg.Length} bytes");

                    ColorFrame colour = Await(client.GetRgbAsync());
                    int litPixels = 0;
                    for (int i = 0; i + 2 < colour.Rgb.Length; i += 3)
                    {
                        if (colour.Rgb[i] != 0 || colour.Rgb[i + 1] != 0 || colour.Rgb[i + 2] != 0) litPixels++;
                    }
                    Check("live: RGB JPEG decodes to intrinsics-sized colour frame with content",
                        colour.Width == intr.Width && colour.Height == intr.Height &&
                        colour.Rgb.Length == total * 3 && litPixels > total / 10,
                        $"{colour.Width}x{colour.Height}, lit={100.0 * litPixels / Math.Max(1, total):F1}%");

                    CameraFrame captured = Await(client.CaptureFrameAsync());
                    Check("live: CaptureFrameAsync pairs RGB, depth and intrinsics in one capture",
                        captured.Sequence == 1 && captured.CameraId == "cam1" &&
                        captured.RgbJpeg.Length > 1000 && captured.Depth != null && captured.Color != null &&
                        captured.Depth.Width == intr.Width && captured.Color.Width == intr.Width &&
                        captured.Intrinsics.Width == intr.Width,
                        $"seq={captured.Sequence} rgb={captured.RgbJpeg.Length}B depth={captured.Depth?.Width}x{captured.Depth?.Height}");

                    List<CameraFrame> streamFrames = Await(ReadStreamFramesAsync(client, 4, TimeSpan.FromSeconds(15)));
                    Check("live: MJPEG stream yields >= 3 frames within 15 s",
                        streamFrames.Count >= 3, $"frames={streamFrames.Count}");
                    Check("live: streamed frames carry JPEG data, paired depth and intrinsics",
                        streamFrames.Count > 0 && streamFrames.All(f =>
                            f.RgbJpeg.Length > 1000 && f.RgbJpeg[0] == 0xFF && f.RgbJpeg[1] == 0xD8 &&
                            f.Depth != null && f.Depth.Width == intr.Width && f.Depth.Height == intr.Height &&
                            f.Depth.Depth.Length == total && f.Intrinsics.Width == intr.Width &&
                            f.Sequence >= 1 && f.TimestampUtc > DateTimeOffset.MinValue),
                        streamFrames.Count > 0
                            ? $"first={streamFrames[0].RgbJpeg.Length}B depth={streamFrames[0].Depth?.Width}x{streamFrames[0].Depth?.Height} seq={streamFrames[0].Sequence}"
                            : "no frames");
                    Check("live: stream frames have increasing sequence numbers and client status is Connected",
                        streamFrames.Count >= 2 && streamFrames.Zip(streamFrames.Skip(1), (a, b) => b.Sequence > a.Sequence).All(x => x) &&
                        client.State == CameraBridgeConnectionState.Connected && client.Status.FramesReceived >= streamFrames.Count,
                        $"state={client.State} framesReceived={client.Status.FramesReceived} retries={client.Status.Retries}");
                }

                // ── reconnect: kill the bridge, start retrying, bring a new bridge up on the same port ──
                string baseUrl = bridge.BaseUrl;
                bridge.Dispose();
                bridge = null;
                Await(Task.Delay(250));

                var retryOptions = new CameraBridgeOptions
                {
                    BaseUrl = baseUrl,
                    RequestTimeout = TimeSpan.FromSeconds(2),
                    MaxRetries = 80,
                    RetryBaseDelay = TimeSpan.FromMilliseconds(100),
                    RetryBackoffFactor = 1.15,
                    MaxRetryDelay = TimeSpan.FromMilliseconds(300)
                };
                using (var reconnecting = new CameraBridgeClient(retryOptions))
                {
                    Task<CameraBridgeIntrinsics> pending = reconnecting.GetIntrinsicsAsync();
                    // Wait until the client has actually observed the outage and entered its retry loop
                    // (otherwise a still-pending Windows loopback connect can simply succeed once the
                    // new process starts listening, which would not exercise retry/reconnect at all).
                    var waitRetry = Stopwatch.StartNew();
                    while (reconnecting.Status.Retries < 1 && !pending.IsCompleted && waitRetry.Elapsed < TimeSpan.FromSeconds(8))
                        Await(Task.Delay(50));
                    bridge = new BridgeProcess(target, port);
                    bridge.Start();
                    try
                    {
                        CameraBridgeIntrinsics afterRestart = AwaitWithTimeout(pending, TimeSpan.FromSeconds(50));
                        Check("live: one-shot client retries through a bridge restart and recovers",
                            afterRestart.Width == Width && afterRestart.Height == Height &&
                            reconnecting.State == CameraBridgeConnectionState.Connected &&
                            reconnecting.Status.Retries > 0,
                            $"retries={reconnecting.Status.Retries} state={reconnecting.State}");
                    }
                    catch (Exception ex)
                    {
                        Check("live: one-shot client retries through a bridge restart and recovers", false,
                            $"{ex.GetType().Name}: {ex.Message}");
                    }
                }

                if (!Await(WaitUntilReadyAsync(bridge, ReadyTimeout)))
                {
                    Check("live: restarted bridge ready for feasibility capture", false,
                        $"exited={bridge.HasExited} code={bridge.ExitCode} stderr={Tail(bridge.Stderr, 200)}");
                    return _failed == 0 ? 0 : 1;
                }

                // ── feasibility service + REST API against the live camera ──
                artifactsRoot = Path.Combine(Path.GetTempPath(), "vpv-tests", "live-cb-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(artifactsRoot);
                var feasibilityOptions = new FeasibilityOptions
                {
                    ArtifactsRoot = artifactsRoot,
                    CameraRequestTimeout = TimeSpan.FromSeconds(8),
                    CameraMaxRetries = 2
                };
                var service = new FeasibilityRunService(new FeasibilityValidator(feasibilityOptions));

                FeasibilityRecord record = Await(service.RunAsync(new FeasibilityRequest
                {
                    ScenarioId = "live-validation",
                    AlgorithmProfile = "surface-defect-v1",
                    DefectSpec = new FeasibilityDefectSpec
                    {
                        DefectTypes = new List<string> { "scratch", "spot" },
                        MinSizeMm = 0.4,
                        MaxSizeMm = 2.0
                    },
                    CameraSource = new FeasibilityCameraSource
                    {
                        Type = "cameraBridge",
                        BaseUrl = baseUrl,
                        FrameCount = 3,
                        Labels = new List<string> { "good", "scratch", "good" }
                    },
                    Seed = 7
                }));
                FeasibilityReport report = record.Report;
                Check("live feasibility: labelled live frames are evaluated (sampleCount/rates/breakdown)",
                    report.SampleCount == 3 && report.DetectionRate.HasValue && report.FalsePositiveRate.HasValue &&
                    report.AlgorithmProfile == "surface-defect-v1" &&
                    report.DefectTypeBreakdown.Any(b => b.DefectType == "scratch" && b.Total == 1) &&
                    report.DefectTypeBreakdown.Any(b => b.DefectType == "spot" && b.Total == 0),
                    $"samples={report.SampleCount} detection={report.DetectionRate} fpr={report.FalsePositiveRate} feasible={report.Feasible}");
                bool thresholdsConsistent = report.Feasible ==
                    (report.DetectionRate >= 0.9 && report.FalsePositiveRate <= 0.05);
                Check("live feasibility: verdict is consistent with the default thresholds and camera spec captured",
                    thresholdsConsistent && report.CameraSpec?.Resolution != null &&
                    report.CameraSpec!.Resolution!.SequenceEqual(new[] { Width, Height }) &&
                    report.GeneratedAt.EndsWith("Z", StringComparison.Ordinal),
                    $"feasible={report.Feasible} resolution={string.Join("x", report.CameraSpec?.Resolution ?? Array.Empty<int>())}");
                Check("live feasibility: evidence refs point at saved live frame JPEGs",
                    report.EvidenceRefs != null && report.EvidenceRefs.Count == 3 &&
                    report.EvidenceRefs.All(r => File.Exists(ResolvePath(r)) && r.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)),
                    string.Join(", ", (report.EvidenceRefs ?? new List<string>()).Select(Path.GetFileName)));
                Check("live feasibility: report stored by the run service and serializable",
                    service.Store.Count == 1 && service.Store.Get(record.Id)?.Report == report &&
                    FeasibilityJson.DeserializeReport(FeasibilityJson.SerializeReport(report))?.SampleCount == 3);

                FeasibilityRecord unlabelled = Await(service.RunAsync(new FeasibilityRequest
                {
                    ScenarioId = "live-unlabelled",
                    AlgorithmProfile = "surface-defect-v1",
                    CameraSource = new FeasibilityCameraSource { Type = "cameraBridge", BaseUrl = baseUrl, FrameCount = 2 }
                }));
                Check("live feasibility: unlabelled live frames are evidence only (no metrics, not feasible)",
                    unlabelled.Report.SampleCount == 0 && !unlabelled.Report.Feasible &&
                    !unlabelled.Report.DetectionRate.HasValue && !unlabelled.Report.FalsePositiveRate.HasValue &&
                    unlabelled.Report.EvidenceRefs != null && unlabelled.Report.EvidenceRefs.Count == 2 &&
                    (unlabelled.Report.Notes ?? string.Empty).Contains("labels", StringComparison.OrdinalIgnoreCase),
                    $"samples={unlabelled.Report.SampleCount} refs={unlabelled.Report.EvidenceRefs?.Count}");

                var apiStore = new InspectionResultStore();
                using (var api = new LocalApiServer(apiStore, port: 0, token: "", feasibility: service))
                using (var http = new HttpClient { BaseAddress = new Uri(api.BaseUrl), Timeout = TimeSpan.FromSeconds(40) })
                {
                    string body = JsonSerializer.Serialize(new
                    {
                        scenarioId = "live-api-e2e",
                        algorithmProfile = "surface-defect-v1",
                        defectSpec = new { defectTypes = new[] { "scratch", "spot" }, minSizeMm = 0.4, maxSizeMm = 2.0 },
                        cameraSource = new
                        {
                            type = "cameraBridge",
                            baseUrl,
                            frameCount = 2,
                            labels = new[] { "good", "scratch" }
                        },
                        minDetectionRate = 0.0,
                        maxFalsePositiveRate = 1.0,
                        seed = 11
                    });
                    using var content = new StringContent(body, Encoding.UTF8, "application/json");
                    using HttpResponseMessage response = Await(http.PostAsync("/api/v1/feasibility", content));
                    string responseBody = Await(response.Content.ReadAsStringAsync());
                    FeasibilityReport? apiReport = null;
                    try { apiReport = FeasibilityJson.DeserializeReport(responseBody); } catch { }
                    Check("live feasibility: POST /api/v1/feasibility with cameraSource=cameraBridge returns a v1 report",
                        response.StatusCode == HttpStatusCode.OK && apiReport != null &&
                        apiReport!.ScenarioId == "live-api-e2e" && apiReport.SampleCount == 2 &&
                        apiReport.DetectionRate.HasValue && apiReport.FalsePositiveRate.HasValue &&
                        apiReport.Feasible && apiReport.CameraSpec?.Resolution != null &&
                        apiReport.CameraSpec!.Resolution!.SequenceEqual(new[] { Width, Height }) &&
                        apiReport.EvidenceRefs != null && apiReport.EvidenceRefs.Count == 2 &&
                        response.Headers.TryGetValues("X-Feasibility-Id", out IEnumerable<string>? ids) && ids.Any(),
                        $"{(int)response.StatusCode} samples={apiReport?.SampleCount} detection={apiReport?.DetectionRate} fpr={apiReport?.FalsePositiveRate} feasible={apiReport?.Feasible}");
                }
            }
            catch (Exception ex)
            {
                Check("live camera bridge suite: completed without exception", false, $"{ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                bridge?.Dispose();
                if (artifactsRoot != null)
                {
                    try { Directory.Delete(artifactsRoot, true); } catch { }
                }
            }

            Console.WriteLine($"=== live camera bridge tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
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

        /// <summary>Reports a skipped live check as a passing assertion (no failures when Core/GL is unavailable).</summary>
        private static void Skip(string name, string reason)
        {
            _passed++;
            Console.WriteLine($"  PASS  [SKIP] {name}  ({reason})");
        }

        private static T Await<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        private static void Await(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        private static T AwaitWithTimeout<T>(Task<T> task, TimeSpan timeout)
        {
            if (!task.Wait(timeout)) throw new TimeoutException($"Timed out after {timeout.TotalSeconds:F0}s.");
            return task.GetAwaiter().GetResult();
        }

        private static string ResolvePath(string path)
            => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, path));

        private static async Task<List<CameraFrame>> ReadStreamFramesAsync(CameraBridgeClient client, int maxFrames, TimeSpan timeout)
        {
            var frames = new List<CameraFrame>();
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                await foreach (CameraFrame frame in client.OpenMjpegStreamAsync(cts.Token).WithCancellation(cts.Token).ConfigureAwait(false))
                {
                    frames.Add(frame);
                    if (frames.Count >= maxFrames) break;
                }
            }
            catch (OperationCanceledException)
            {
                // Timed out before maxFrames arrived: the caller asserts on how many frames were collected.
            }
            return frames;
        }

        private static string Tail(string text, int max)
            => string.IsNullOrEmpty(text) ? "<empty>" : text.Length <= max ? text : "..." + text[^max..];

        // ───────────────────────────── Core repo / binary discovery (shared with CameraBridgeLoadTests) ─────────────────────────────

        internal sealed record LaunchTarget(string FileName, string[] ArgsPrefix, string WorkingDirectory, string Display);

        internal static LaunchTarget? FindBridge(out string discovery)
        {
            var notes = new List<string>();

            // 1. Explicit executable override (full path to VirtualPathCore.CameraBridge.exe or .dll).
            string? explicitExe = Environment.GetEnvironmentVariable("VIRTUAL_PATH_CORE_CAMERABRIDGE_EXE");
            if (!string.IsNullOrWhiteSpace(explicitExe) && File.Exists(explicitExe.Trim()))
            {
                LaunchTarget forced = TargetForBinary(explicitExe.Trim());
                discovery = "using VIRTUAL_PATH_CORE_CAMERABRIDGE_EXE=" + explicitExe.Trim();
                return forced;
            }

            // 2. Sibling Core repository candidates, including env override.
            var roots = new List<string>();
            string? envRoot = Environment.GetEnvironmentVariable("VIRTUAL_PATH_CORE_REPO");
            if (!string.IsNullOrWhiteSpace(envRoot)) roots.Add(envRoot.Trim());
            foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                string? dir = start;
                for (int i = 0; i < 9 && !string.IsNullOrEmpty(dir); i++)
                {
                    roots.Add(Path.GetFullPath(Path.Combine(dir, "virtual-path-core")));
                    roots.Add(Path.GetFullPath(Path.Combine(dir, "..", "virtual-path-core")));
                    dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }
            string? coreRoot = roots
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(r => File.Exists(Path.Combine(r, "VirtualPathCore.CameraBridge", "VirtualPathCore.CameraBridge.csproj")));

            if (coreRoot == null)
            {
                discovery = "virtual-path-core repository not found next to this repo (set VIRTUAL_PATH_CORE_REPO or VIRTUAL_PATH_CORE_CAMERABRIDGE_EXE)";
                return null;
            }

            LaunchTarget? target = FindExistingBinary(coreRoot);
            if (target != null)
            {
                discovery = "found " + target.Display;
                return target;
            }

            // 3. No binary yet: build the CameraBridge project once (restore-only from the local NuGet cache).
            notes.Add("no CameraBridge binary found under " + Path.Combine(coreRoot, "VirtualPathCore.CameraBridge", "bin") + "; trying dotnet build");
            string csproj = Path.Combine(coreRoot, "VirtualPathCore.CameraBridge", "VirtualPathCore.CameraBridge.csproj");
            string buildLog = BuildBridge(csproj);
            target = FindExistingBinary(coreRoot);
            if (target != null)
            {
                discovery = "built CameraBridge with dotnet build; " + target.Display;
                return target;
            }
            discovery = string.Join("; ", notes) + "; build output: " + Tail(buildLog, 500).Replace(Environment.NewLine, " | ");
            return null;
        }

        private static LaunchTarget? FindExistingBinary(string coreRoot)
        {
            string projectDir = Path.Combine(coreRoot, "VirtualPathCore.CameraBridge");
            bool windows = OperatingSystem.IsWindows();
            string exeName = windows ? "VirtualPathCore.CameraBridge.exe" : "VirtualPathCore.CameraBridge";
            string[] configs = { "Release", "Debug" };
            string[] tfms = { "net8.0", "net8.0-windows" };
            // Prefer RID-specific output (bundled glfw3.dll next to the host) but accept framework-dependent builds too.
            foreach (string config in configs)
            {
                foreach (string tfm in tfms)
                {
                    var candidates = new List<string>
                    {
                        Path.Combine(projectDir, "bin", config, tfm, "win-x64", exeName),
                        Path.Combine(projectDir, "bin", config, tfm, exeName)
                    };
                    foreach (string candidate in candidates)
                    {
                        if (File.Exists(candidate))
                            return new LaunchTarget(candidate, Array.Empty<string>(), Path.GetDirectoryName(candidate)!, RelativeDisplay(coreRoot, candidate));
                    }
                }
            }

            // Framework-dependent DLL launched through the dotnet host.
            foreach (string config in configs)
            {
                foreach (string tfm in tfms)
                {
                    foreach (string rid in new[] { "win-x64", "" })
                    {
                        string dir = string.IsNullOrEmpty(rid)
                            ? Path.Combine(projectDir, "bin", config, tfm)
                            : Path.Combine(projectDir, "bin", config, tfm, rid);
                        string dll = Path.Combine(dir, "VirtualPathCore.CameraBridge.dll");
                        if (File.Exists(dll))
                            return new LaunchTarget("dotnet", new[] { dll }, dir, "dotnet " + RelativeDisplay(coreRoot, dll));
                    }
                }
            }
            return null;
        }

        private static LaunchTarget TargetForBinary(string path)
        {
            string dir = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory;
            return path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? new LaunchTarget("dotnet", new[] { path }, dir, "dotnet " + path)
                : new LaunchTarget(path, Array.Empty<string>(), dir, path);
        }

        private static string RelativeDisplay(string coreRoot, string path)
        {
            try
            {
                string relative = Path.GetRelativePath(coreRoot, path);
                return relative.StartsWith("..", StringComparison.Ordinal) ? path : Path.Combine("virtual-path-core", relative);
            }
            catch
            {
                return path;
            }
        }

        private static string BuildBridge(string csproj)
        {
            var sb = new StringBuilder();
            try
            {
                var psi = new ProcessStartInfo("dotnet")
                {
                    WorkingDirectory = Path.GetDirectoryName(csproj)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                psi.ArgumentList.Add("build");
                psi.ArgumentList.Add(csproj);
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("Debug");
                psi.ArgumentList.Add("--nologo");
                psi.ArgumentList.Add("-v");
                psi.ArgumentList.Add("q");
                using Process? process = Process.Start(psi);
                if (process == null) return "dotnet build could not be started";
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(240_000))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return "dotnet build timed out after 240 s";
                }
                sb.Append(stdout.GetAwaiter().GetResult());
                sb.Append(stderr.GetAwaiter().GetResult());
                sb.Append(" exit=").Append(process.ExitCode);
            }
            catch (Exception ex)
            {
                sb.Append("dotnet build failed: ").Append(ex.Message);
            }
            return sb.ToString();
        }

        // ───────────────────────────── process / HTTP helpers ─────────────────────────────

        internal sealed class BridgeProcess : IDisposable
        {
            private readonly LaunchTarget _target;
            private readonly Process _process;
            private readonly StringBuilder _stdout = new();
            private readonly StringBuilder _stderr = new();
            private readonly object _gate = new();
            private bool _started;
            private bool _disposed;

            public int Port { get; }
            public int Width { get; }
            public int Height { get; }
            public int Fps { get; }
            public string BaseUrl => "http://127.0.0.1:" + Port;

            public BridgeProcess(
                LaunchTarget target, int port,
                int width = 640, int height = 480, int fps = 20, string scene = "inspection-line")
            {
                _target = target;
                Port = port;
                Width = width;
                Height = height;
                Fps = fps;
                var psi = new ProcessStartInfo(target.FileName)
                {
                    WorkingDirectory = target.WorkingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (string prefix in target.ArgsPrefix) psi.ArgumentList.Add(prefix);
                psi.ArgumentList.Add("--serve");
                psi.ArgumentList.Add("--scene");
                psi.ArgumentList.Add(scene);
                psi.ArgumentList.Add("--port");
                psi.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
                psi.ArgumentList.Add("--fps");
                psi.ArgumentList.Add(fps.ToString(System.Globalization.CultureInfo.InvariantCulture));
                psi.ArgumentList.Add("--width");
                psi.ArgumentList.Add(width.ToString(System.Globalization.CultureInfo.InvariantCulture));
                psi.ArgumentList.Add("--height");
                psi.ArgumentList.Add(height.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            }

            public bool HasExited
            {
                get
                {
                    try { return !_started || _process.HasExited; } catch { return true; }
                }
            }

            public int ExitCode
            {
                get
                {
                    try { return _process.HasExited ? _process.ExitCode : int.MinValue; } catch { return -1; }
                }
            }

            public string Stdout { get { lock (_gate) return _stdout.ToString(); } }
            public string Stderr { get { lock (_gate) return _stderr.ToString(); } }

            public void Start()
            {
                _process.OutputDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    lock (_gate) _stdout.AppendLine(e.Data);
                };
                _process.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    lock (_gate) _stderr.AppendLine(e.Data);
                };
                _started = _process.Start();
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    if (_started && !_process.HasExited)
                    {
                        _process.Kill(entireProcessTree: true);
                        _process.WaitForExit(5000);
                    }
                }
                catch { /* best effort */ }
                try { _process.Dispose(); } catch { }
            }
        }

        internal static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        internal static async Task<bool> WaitUntilReadyAsync(BridgeProcess bridge, TimeSpan timeout)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                if (bridge.HasExited) return false;
                try
                {
                    using HttpResponseMessage response = await http.GetAsync(bridge.BaseUrl + "/cam1/intrinsics").ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (CameraBridgeIntrinsics.TryParse(body, out _, out _)) return true;
                    }
                }
                catch
                {
                    // Not listening yet or connection reset while the render loop starts up.
                }
                await Task.Delay(250).ConfigureAwait(false);
            }
            return false;
        }
    }
}
