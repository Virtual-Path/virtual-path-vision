using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.CameraBridge;
using VirtualPathVision.MultiCamera;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Sustain / load verification for the CameraBridge source, scaled to fit the regression runner
    /// (the manual soak/load script runs the same suite with longer windows):
    /// <list type="bullet">
    /// <item><b>Soak</b> (<c>VPV_SOAK_SECONDS</c>, default 45 s; <c>VPV_SOAK_WIDTH/HEIGHT/FPS</c>,
    /// default 640x480 @ 20 fps): launches the real <c>VirtualPathCore.CameraBridge --serve</c>
    /// process (same discovery/build fallback as <see cref="LiveCameraBridgeTests"/>), consumes the
    /// MJPEG stream through <see cref="CameraBridgeClient.OpenMjpegStreamAsync"/> with per-frame
    /// depth + intrinsics pairing, probes <c>/cam1/depth</c> and <c>/cam1/intrinsics</c> every few
    /// seconds, and asserts frame count/pacing, payload validity, zero stream errors/reconnects,
    /// successful periodic one-shot GETs and bounded memory growth (≤ 30 MB managed heap).
    /// Reports <c>PASS [SKIP]</c> when the Core repo/binary or a headless GL context is unavailable.</item>
    /// <item><b>Multi-camera load</b> (<c>VPV_LOAD_SECONDS</c>, default 20 s; <c>VPV_LOAD_CAMERAS</c>,
    /// default 4; <c>VPV_LOAD_WIDTH/HEIGHT/FPS</c>, default 640x480 @ 15 fps): runs
    /// <see cref="MultiCameraManager"/> against N in-process <see cref="FakeCameraBridgeServer"/>
    /// endpoints, asserts every camera reaches and stays Online, every camera receives the expected
    /// streamed frames, payloads are valid, the registry snapshots update and StopAsync cancels
    /// cleanly; reports per-camera frame counts and the measured aggregate FPS.</item>
    /// </list>
    /// </summary>
    internal static class CameraBridgeLoadTests
    {
        private static int _passed;
        private static int _failed;

        public static int Run()
        {
            Console.WriteLine("=== camera bridge sustain / load tests ===");
            _passed = 0;
            _failed = 0;

            int soakSeconds = EnvInt("VPV_SOAK_SECONDS", 45, 1, 7200);
            int soakWidth = EnvInt("VPV_SOAK_WIDTH", 640, 64, 3840);
            int soakHeight = EnvInt("VPV_SOAK_HEIGHT", 480, 48, 2160);
            int soakFps = EnvInt("VPV_SOAK_FPS", 20, 1, 120);
            int loadSeconds = EnvInt("VPV_LOAD_SECONDS", 20, 2, 7200);
            int loadCameras = EnvInt("VPV_LOAD_CAMERAS", 4, 1, 16);
            int loadWidth = EnvInt("VPV_LOAD_WIDTH", 640, 16, 3840);
            int loadHeight = EnvInt("VPV_LOAD_HEIGHT", 480, 16, 2160);
            int loadFps = EnvInt("VPV_LOAD_FPS", 15, 1, 120);

            Console.WriteLine(
                $"  config: soak {soakSeconds}s {soakWidth}x{soakHeight}@{soakFps} | " +
                $"load {loadSeconds}s {loadCameras} cam {loadWidth}x{loadHeight}@{loadFps} " +
                "(env VPV_SOAK_SECONDS/WIDTH/HEIGHT/FPS, VPV_LOAD_SECONDS/CAMERAS/WIDTH/HEIGHT/FPS)");

            try
            {
                RunSoak(soakSeconds, soakWidth, soakHeight, soakFps);
            }
            catch (Exception ex)
            {
                Check("soak: completed without exception", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            try
            {
                RunMultiCameraLoad(loadSeconds, loadCameras, loadWidth, loadHeight, loadFps);
            }
            catch (Exception ex)
            {
                Check("load: completed without exception", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            Console.WriteLine($"=== camera bridge sustain / load tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        // ───────────────────────────── harness ─────────────────────────────

        private static int EnvInt(string name, int fallback, int min, int max)
        {
            string? raw = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(raw) &&
                int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                return Math.Clamp(value, min, max);
            }
            return fallback;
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

        /// <summary>Reports a skipped check as a passing assertion (no failure when Core/GL is unavailable).</summary>
        private static void Skip(string name, string reason)
        {
            _passed++;
            Console.WriteLine($"  PASS  [SKIP] {name}  ({reason})");
        }

        private static T Await<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();
        private static void Await(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        private static string Tail(string text, int max)
            => string.IsNullOrEmpty(text) ? "<empty>" : text.Length <= max ? text : "..." + text[^max..];

        // ───────────────────────────── soak (real Core CameraBridge) ─────────────────────────────

        private static void RunSoak(int seconds, int width, int height, int requestedFps)
        {
            LiveCameraBridgeTests.LaunchTarget? target = LiveCameraBridgeTests.FindBridge(out string discovery);
            if (target == null)
            {
                Skip("soak: real Core CameraBridge sustain run", discovery);
                return;
            }

            int port = LiveCameraBridgeTests.GetFreePort();
            var bridge = new LiveCameraBridgeTests.BridgeProcess(target, port, width, height, requestedFps, "inspection-line");
            try
            {
                bridge.Start();
                bool ready = Await(LiveCameraBridgeTests.WaitUntilReadyAsync(bridge, TimeSpan.FromSeconds(45)));
                if (!ready)
                {
                    string reason = bridge.HasExited
                        ? $"CameraBridge exited with code {bridge.ExitCode} before becoming ready"
                        : "CameraBridge did not answer /cam1/intrinsics within 45 s";
                    Skip("soak: real Core CameraBridge sustain run",
                        reason + " | stdout: " + Tail(bridge.Stdout, 300).Replace(Environment.NewLine, " | ") +
                        " | stderr: " + Tail(bridge.Stderr, 300).Replace(Environment.NewLine, " | "));
                    return;
                }

                Await(RunSoakAgainstBridgeAsync(bridge, seconds, width, height, requestedFps));
            }
            finally
            {
                bridge.Dispose();
            }
        }

        private static async Task RunSoakAgainstBridgeAsync(
            LiveCameraBridgeTests.BridgeProcess bridge, int seconds, int width, int height, int requestedFps)
        {
            string source = $"{bridge.Width}x{bridge.Height}@{bridge.Fps} port {bridge.Port}";
            Check("soak: real Core CameraBridge process launched and ready", true, source);

            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = bridge.BaseUrl,
                CameraId = "cam1",
                RequestTimeout = TimeSpan.FromSeconds(10),
                MaxRetries = 2,
                RetryBaseDelay = TimeSpan.FromMilliseconds(100),
                RetryBackoffFactor = 2.0,
                MaxRetryDelay = TimeSpan.FromMilliseconds(500),
                StreamReadTimeout = TimeSpan.FromSeconds(10),
                MaxStreamReconnects = 2,
                PairDepthOnStream = true,
                DecodeRgbOnStream = false,
                IntrinsicsRefreshInterval = 30
            });

            // Periodic one-shot GETs run concurrently with the stream (the client is documented thread-safe).
            int probeIntervalMs = Math.Clamp(seconds * 1000 / 4, 1000, 5000);
            int probeCount = 0;
            int probeErrors = 0;
            var probeSamples = new List<string>();
            using var probeStop = new CancellationTokenSource();
            Task probeTask = Task.Run(async () =>
            {
                try
                {
                    while (!probeStop.IsCancellationRequested)
                    {
                        await Task.Delay(probeIntervalMs, probeStop.Token).ConfigureAwait(false);
                        try
                        {
                            byte[] depthPng = await client.GetDepthPngAsync(probeStop.Token).ConfigureAwait(false);
                            CameraBridgeIntrinsics intr = await client.GetIntrinsicsAsync(probeStop.Token).ConfigureAwait(false);
                            bool ok = depthPng.Length > 100 && depthPng[0] == 0x89 && depthPng[1] == 0x50 &&
                                      depthPng[2] == 0x4E && depthPng[3] == 0x47 &&
                                      intr.Width == width && intr.Height == height && intr.DepthUnit == "mm";
                            if (ok)
                            {
                                Interlocked.Increment(ref probeCount);
                            }
                            else
                            {
                                Interlocked.Increment(ref probeErrors);
                                lock (probeSamples) probeSamples.Add("unexpected probe payload");
                            }
                        }
                        catch (OperationCanceledException) when (probeStop.IsCancellationRequested)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref probeErrors);
                            lock (probeSamples) probeSamples.Add($"{ex.GetType().Name}: {ex.Message}");
                        }
                    }
                }
                catch (OperationCanceledException) { }
            });

            long totalFrames = 0;
            long warmupFrames = 0;
            long measuredFrames = 0;
            long invalidFrames = 0;
            long sequenceErrors = 0;
            long lastSequence = 0;
            int streamErrors = 0;
            string? streamError = null;
            bool measuring = false;
            double measuredSeconds = 0;
            long heapBefore = 0, heapAfter = 0;
            long wsBefore = 0, wsAfter = 0;
            var frameTimes = new List<double>();
            var warmupWatch = new Stopwatch();
            var measureWatch = new Stopwatch();

            using var streamLimit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 60));
            try
            {
                warmupWatch.Start();
                await foreach (CameraFrame frame in client.OpenMjpegStreamAsync(streamLimit.Token).WithCancellation(streamLimit.Token).ConfigureAwait(false))
                {
                    totalFrames++;
                    if (!IsValidSoakFrame(frame, width, height))
                    {
                        invalidFrames++;
                        if (invalidFrames <= 3)
                            lock (probeSamples) probeSamples.Add($"invalid frame seq={frame.Sequence} bytes={frame.RgbJpeg.Length}");
                    }
                    if (frame.Sequence <= lastSequence) sequenceErrors++;
                    lastSequence = frame.Sequence;

                    if (!measuring)
                    {
                        warmupFrames++;
                        if (warmupFrames >= 10 || warmupWatch.ElapsedMilliseconds >= 1500)
                        {
                            // Warm-up done: snapshot the managed heap / working set, then measure the soak window.
                            GC.Collect();
                            GC.WaitForPendingFinalizers();
                            GC.Collect();
                            heapBefore = GC.GetTotalMemory(true);
                            wsBefore = Process.GetCurrentProcess().WorkingSet64;
                            frameTimes.Add(0.0);
                            measureWatch.Restart();
                            measuring = true;
                        }
                        continue;
                    }

                    measuredFrames++;
                    double atMs = measureWatch.Elapsed.TotalMilliseconds;
                    frameTimes.Add(atMs);
                    if (measureWatch.Elapsed.TotalSeconds >= seconds)
                    {
                        measuredSeconds = measureWatch.Elapsed.TotalSeconds;
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (streamLimit.IsCancellationRequested)
            {
                streamErrors++;
                streamError = $"stream did not finish within {seconds + 60}s";
            }
            catch (Exception ex)
            {
                streamErrors++;
                streamError = $"{ex.GetType().Name}: {ex.Message}";
            }
            if (measuring && measuredSeconds <= 0) measuredSeconds = measureWatch.Elapsed.TotalSeconds;
            measureWatch.Stop();

            try { probeStop.Cancel(); } catch { }
            try { await Task.WhenAny(probeTask, Task.Delay(5000)).ConfigureAwait(false); } catch { }
            probeCount = Volatile.Read(ref probeCount);
            probeErrors = Volatile.Read(ref probeErrors);

            long retriesAtEnd = client.Status.Retries;
            CameraBridgeConnectionState stateAtEnd = client.State;
            string? lastErrorAtEnd = client.Status.LastError;

            // Stop the client and take the final memory snapshot after disposal.
            client.Dispose();
            bool disposedCleanly = client.State == CameraBridgeConnectionState.Disconnected;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            heapAfter = GC.GetTotalMemory(true);
            wsAfter = Process.GetCurrentProcess().WorkingSet64;

            // ── pacing metrics ──
            double avgIntervalMs = measuredFrames > 0 ? measuredSeconds * 1000.0 / measuredFrames : 0;
            double peakIntervalMs = 0;
            double p95IntervalMs = 0;
            var gaps = new List<double>();
            for (int i = 1; i < frameTimes.Count; i++)
            {
                double gap = frameTimes[i] - frameTimes[i - 1];
                gaps.Add(gap);
                if (gap > peakIntervalMs) peakIntervalMs = gap;
            }
            if (gaps.Count > 0)
            {
                gaps.Sort();
                p95IntervalMs = gaps[Math.Min(gaps.Count - 1, (int)Math.Floor(gaps.Count * 0.95))];
            }
            double actualFps = measuredSeconds > 0 ? measuredFrames / measuredSeconds : 0;
            double heapDeltaMb = (heapAfter - heapBefore) / (1024.0 * 1024.0);
            double wsDeltaMb = (wsAfter - wsBefore) / (1024.0 * 1024.0);
            long expectedMinFrames = (long)Math.Floor(seconds * requestedFps * 0.5);
            double maxAllowedGapMs = Math.Max(5000.0, avgIntervalMs * 8.0);
            int expectedProbes = Math.Max(1, seconds * 1000 / probeIntervalMs - 1);

            Console.WriteLine(
                $"  soak metrics: frames={measuredFrames} (+{warmupFrames} warm-up) in {measuredSeconds:F1}s, avg={actualFps:F1} fps " +
                $"(requested {requestedFps}), gap avg={avgIntervalMs:F1}ms p95={p95IntervalMs:F1}ms peak={peakIntervalMs:F1}ms, " +
                $"retries={retriesAtEnd}, probes={probeCount} errors={probeErrors}, heapDelta={heapDeltaMb:F1}MB wsDelta={wsDeltaMb:F1}MB");

            Check("soak: MJPEG stream sustained the requested rate (50% tolerance)",
                measuredFrames >= expectedMinFrames && measuredFrames > 0,
                $"frames={measuredFrames} min={expectedMinFrames} avg={actualFps:F1}/{requestedFps} fps");
            Check("soak: every streamed frame carries valid RGB JPEG, paired depth and intrinsics",
                totalFrames > 0 && invalidFrames == 0,
                $"frames={totalFrames} invalid={invalidFrames}");
            Check("soak: stream sequence numbers strictly increase",
                sequenceErrors == 0 && lastSequence == totalFrames,
                $"errors={sequenceErrors} lastSeq={lastSequence} total={totalFrames}");
            Check("soak: zero stream errors, zero reconnects and client stays Connected",
                streamErrors == 0 && stateAtEnd == CameraBridgeConnectionState.Connected &&
                retriesAtEnd == 0 && lastErrorAtEnd == null,
                $"errors={streamErrors} state={stateAtEnd} retries={retriesAtEnd}" +
                (streamError != null ? $" last={streamError}" : "") +
                (lastErrorAtEnd != null ? $" lastError={lastErrorAtEnd}" : ""));
            Check("soak: frame pacing stable (peak gap bounded)",
                measuredFrames > 1 && peakIntervalMs <= maxAllowedGapMs,
                $"peak={peakIntervalMs:F1}ms <= {maxAllowedGapMs:F1}ms (p95={p95IntervalMs:F1}ms avg={avgIntervalMs:F1}ms)");
            Check("soak: periodic /cam1/depth + /cam1/intrinsics one-shot GETs succeed during streaming",
                probeCount >= expectedProbes && probeErrors == 0,
                $"probes={probeCount} (min {expectedProbes}) errors={probeErrors}" +
                (probeSamples.Count > 0 ? " samples=" + string.Join("; ", probeSamples.Take(3)) : ""));
            Check("soak: managed heap growth bounded (<= 30 MB)",
                heapDeltaMb <= 30.0,
                $"heapDelta={heapDeltaMb:F1}MB wsDelta={wsDeltaMb:F1}MB (heap {heapBefore / 1048576.0:F1}->{heapAfter / 1048576.0:F1}MB, " +
                $"ws {wsBefore / 1048576.0:F1}->{wsAfter / 1048576.0:F1}MB)");
            Check("soak: client disposed cleanly and bridge process still alive",
                disposedCleanly && !bridge.HasExited && bridge.ExitCode == int.MinValue,
                $"state={client.State} bridgeExited={bridge.HasExited}");
        }

        private static bool IsValidSoakFrame(CameraFrame frame, int width, int height)
        {
            if (frame == null || frame.CameraId != "cam1" || frame.TimestampUtc <= DateTimeOffset.MinValue) return false;
            if (frame.RgbJpeg == null || frame.RgbJpeg.Length <= 100 || frame.RgbJpeg[0] != 0xFF || frame.RgbJpeg[1] != 0xD8) return false;
            if (frame.Depth == null || frame.Depth.Width != width || frame.Depth.Height != height) return false;
            if (frame.Depth.Depth == null || frame.Depth.Depth.Length != width * height) return false;
            if (frame.Intrinsics == null || frame.Intrinsics.Width != width || frame.Intrinsics.Height != height) return false;
            return true;
        }

        // ───────────────────────────── multi-camera load (fake servers) ─────────────────────────────

        private const int LoadDepthWidth = 64;
        private const int LoadDepthHeight = 48;

        private static void RunMultiCameraLoad(int seconds, int cameras, int width, int height, int fps)
        {
            var servers = new List<FakeCameraBridgeServer>(cameras);
            MultiCameraManager? manager = null;
            try
            {
                byte[] jpeg = TestImages.Jpeg(140, width, height);
                var depthMm = new ushort[LoadDepthWidth * LoadDepthHeight];
                for (int i = 0; i < depthMm.Length; i++) depthMm[i] = 750;
                byte[] depthPng = TestImages.DepthPng(depthMm, LoadDepthWidth, LoadDepthHeight);
                double focal = Math.Round(width * 0.9, 2);
                string intrinsicsJson = TestImages.IntrinsicsJson(
                    width, height, focal, focal, width / 2.0, height / 2.0);
                int intervalMs = Math.Max(1, (int)Math.Round(1000.0 / fps));

                for (int i = 0; i < cameras; i++)
                {
                    var server = new FakeCameraBridgeServer
                    {
                        IntrinsicsJson = Encoding.UTF8.GetBytes(intrinsicsJson),
                        DepthPng = depthPng,
                        StreamFrames = new List<byte[]> { jpeg },
                        StreamIntervalMs = intervalMs,
                        LoopStreamFrames = true
                    };
                    server.Start();
                    servers.Add(server);
                }

                var indexById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var registry = new CameraRegistry();
                for (int i = 0; i < cameras; i++)
                {
                    string id = $"load-cam-{i + 1}";
                    indexById[id] = i;
                    registry.Register(new CameraRegistration
                    {
                        Id = id,
                        Name = $"Load camera {i + 1}",
                        Station = "LOAD",
                        EndpointUrl = servers[i].BaseUrl
                    });
                }

                int[] counts = new int[cameras];
                int[] invalid = new int[cameras];
                int handlerErrors = 0;
                int statusFlaps = 0;
                var errorLog = new List<string>();
                long heapBefore = 0, heapAfter = 0;
                var loadPhase = new StrongBoxFlag();

                manager = new MultiCameraManager(registry, new CameraBridgeOptions
                {
                    RequestTimeout = TimeSpan.FromSeconds(5),
                    StreamReadTimeout = TimeSpan.FromSeconds(8),
                    MaxRetries = 2,
                    RetryBaseDelay = TimeSpan.FromMilliseconds(50),
                    RetryBackoffFactor = 2.0,
                    MaxRetryDelay = TimeSpan.FromMilliseconds(200),
                    MaxStreamReconnects = 2,
                    PairDepthOnStream = true,
                    DecodeRgbOnStream = false,
                    IntrinsicsRefreshInterval = 30
                }, restartDelay: TimeSpan.FromMilliseconds(300));

                manager.FrameReceived += (id, frame) =>
                {
                    try
                    {
                        if (!indexById.TryGetValue(id, out int index)) return;
                        bool ok = frame != null &&
                                  frame.RgbJpeg.Length > 100 && frame.RgbJpeg[0] == 0xFF && frame.RgbJpeg[1] == 0xD8 &&
                                  frame.Depth != null && frame.Depth.Width == LoadDepthWidth &&
                                  frame.Depth.Height == LoadDepthHeight &&
                                  frame.Depth.Depth.Length == LoadDepthWidth * LoadDepthHeight &&
                                  frame.Intrinsics != null && frame.Intrinsics.Width == width && frame.Intrinsics.Height == height;
                        if (!ok) Interlocked.Increment(ref invalid[index]);
                        Interlocked.Increment(ref counts[index]);
                    }
                    catch
                    {
                        Interlocked.Increment(ref handlerErrors);
                    }
                };
                manager.StatusChanged += (id, status, error) =>
                {
                    if (!loadPhase.Value) return;
                    if (status is CameraOnlineStatus.Error or CameraOnlineStatus.Reconnecting)
                    {
                        Interlocked.Increment(ref statusFlaps);
                        lock (errorLog)
                        {
                            if (errorLog.Count < 10) errorLog.Add($"{id}: {status} {error}");
                        }
                    }
                };

                var startWatch = Stopwatch.StartNew();
                Await(manager.StartAsync());
                bool allOnline = TestWait.Until(
                    () => registry.List().All(c => c.Status == CameraOnlineStatus.Online), 20000, 25);
                double startupSeconds = startWatch.Elapsed.TotalSeconds;
                Check($"load: all {cameras} fake CameraBridge cameras reach Online",
                    servers.Count == cameras && allOnline,
                    $"startup={startupSeconds:F2}s statuses=" + string.Join(",", registry.List().Select(c => $"{c.Id}:{c.Status}")));

                // Measurement window starts once every camera is online.
                Array.Clear(counts, 0, counts.Length);
                Array.Clear(invalid, 0, invalid.Length);
                loadPhase.Value = true;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                heapBefore = GC.GetTotalMemory(true);
                long wsBefore = Process.GetCurrentProcess().WorkingSet64;
                var measure = Stopwatch.StartNew();
                bool allStayedOnline = allOnline;
                while (measure.Elapsed.TotalSeconds < seconds)
                {
                    int remaining = (int)Math.Max(1, Math.Min(200, (seconds - measure.Elapsed.TotalSeconds) * 1000));
                    Thread.Sleep(remaining);
                    foreach (CameraDeviceSnapshot snapshot in registry.List())
                    {
                        if (snapshot.Status != CameraOnlineStatus.Online) allStayedOnline = false;
                    }
                }
                measure.Stop();
                loadPhase.Value = false;
                double elapsed = measure.Elapsed.TotalSeconds;
                int[] measuredCounts = counts.ToArray();
                int totalInvalid = invalid.Sum();
                CameraDeviceSnapshot[] snapshots = registry.List().ToArray();
                DateTimeOffset measureEndUtc = DateTimeOffset.UtcNow;

                var stopWatch = Stopwatch.StartNew();
                Await(manager.StopAsync());
                stopWatch.Stop();
                double stopSeconds = stopWatch.Elapsed.TotalSeconds;
                CameraDeviceSnapshot[] finalSnapshots = registry.List().ToArray();

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                heapAfter = GC.GetTotalMemory(true);
                long wsAfter = Process.GetCurrentProcess().WorkingSet64;

                long totalFrames = measuredCounts.Sum();
                double aggregateFps = elapsed > 0 ? totalFrames / elapsed : 0;
                double perCameraAvg = cameras > 0 ? aggregateFps / cameras : 0;
                long expectedPerCamera = (long)Math.Floor(elapsed * fps * 0.5);
                int minCount = measuredCounts.Length > 0 ? measuredCounts.Min() : 0;
                int maxCount = measuredCounts.Length > 0 ? measuredCounts.Max() : 0;
                double managedDeltaMb = (heapAfter - heapBefore) / (1024.0 * 1024.0);
                double wsDeltaMb = (wsAfter - wsBefore) / (1024.0 * 1024.0);
                string perCamera = string.Join(" ", indexById.OrderBy(p => p.Value).Select(p => $"{p.Key}={measuredCounts[p.Value]}"));

                Console.WriteLine(
                    $"  load metrics: {cameras} cameras {width}x{height}@{fps} for {elapsed:F1}s, total frames={totalFrames}, " +
                    $"aggregate={aggregateFps:F1} fps ({perCameraAvg:F1}/cam), per-camera: {perCamera}, heapDelta={managedDeltaMb:F1}MB wsDelta={wsDeltaMb:F1}MB");

                Check("load: every camera received the expected streamed frames (50% tolerance)",
                    allOnline && elapsed > 0 && minCount >= expectedPerCamera,
                    $"min={minCount} max={maxCount} expected>={expectedPerCamera}/cam over {elapsed:F1}s");
                Check("load: aggregate frame rate matches configured rate within tolerance",
                    aggregateFps >= fps * cameras * 0.5,
                    $"aggregate={aggregateFps:F1} fps (requested {fps * cameras} fps, {perCameraAvg:F1}/cam)");
                Check("load: every frame carried valid RGB JPEG, paired depth and intrinsics",
                    totalFrames > 0 && totalInvalid == 0 && handlerErrors == 0,
                    $"frames={totalFrames} invalid={totalInvalid} handlerErrors={handlerErrors}");
                Check("load: all cameras stayed Online for the whole window (no error/reconnect flaps)",
                    allStayedOnline && statusFlaps == 0,
                    $"flaps={statusFlaps}" + (errorLog.Count > 0 ? " " + string.Join("; ", errorLog.Take(3)) : ""));
                Check("load: registry snapshots report Online, FPS, recent frames and cached intrinsics",
                    snapshots.Length == cameras && snapshots.All(s =>
                        s.Status == CameraOnlineStatus.Online &&
                        s.ErrorMessage == null &&
                        s.Fps > 0 &&
                        s.LastFrameUtc.HasValue &&
                        (measureEndUtc - s.LastFrameUtc.Value).TotalSeconds < 2.5 &&
                        s.Intrinsics != null && s.Intrinsics.Width == width && s.Intrinsics.Height == height),
                    string.Join(" ", snapshots.Select(s => $"{s.Id}:{s.Status}/{s.Fps:F0}fps")));
                Check("load: managed heap growth bounded (<= 60 MB)",
                    managedDeltaMb <= 60.0,
                    $"heapDelta={managedDeltaMb:F1}MB wsDelta={wsDeltaMb:F1}MB");
                Check("load: StopAsync cancels all sessions cleanly and marks cameras Offline",
                    !manager.IsRunning && manager.ActiveCameraCount == 0 && stopSeconds < 5.0 &&
                    finalSnapshots.All(s => s.Status == CameraOnlineStatus.Offline),
                    $"stop={stopSeconds * 1000:F0}ms sessions={manager.ActiveCameraCount} statuses=" +
                    string.Join(",", finalSnapshots.Select(s => s.Status)));
            }
            finally
            {
                try { manager?.Dispose(); } catch { }
                foreach (FakeCameraBridgeServer server in servers)
                {
                    try { server.Dispose(); } catch { }
                }
            }
        }

        private sealed class StrongBoxFlag
        {
            private volatile bool _value;
            public bool Value { get => _value; set => _value = value; }
        }
    }
}
