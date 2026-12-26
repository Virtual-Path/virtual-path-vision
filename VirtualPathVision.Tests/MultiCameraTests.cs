using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.CameraBridge;
using VirtualPathVision.MultiCamera;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Headless tests for multi-camera management: thread-safe CameraRegistry CRUD/status/
    /// intrinsics cache + JSON persistence, and MultiCameraManager concurrent sessions, frame
    /// routing, per-camera fault isolation, automatic recovery, runtime add/update/remove and
    /// restart, driven by three to four in-process fake CameraBridge servers.
    /// </summary>
    internal static class MultiCameraTests
    {
        private static int _passed;
        private static int _failed;
        private static string _tempRoot = "";

        public static int Run()
        {
            Console.WriteLine("=== multi-camera tests ===");
            _passed = 0;
            _failed = 0;
            _tempRoot = Path.Combine(Path.GetTempPath(), "vpv-tests", "multicam-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_tempRoot);
            try
            {
                Case("registry crud", Registry_CrudAndValidation);
                Case("registry runtime status", Registry_RuntimeStatusAndIntrinsicsCache);
                Case("registry persistence", Registry_PersistenceRoundTrip);
                Case("registry concurrency", Registry_ThreadSafety);
                Case("manager three cameras", Manager_StreamsThreeCameras_WithRouting);
                Case("manager outage recovery", Manager_OneCameraDown_OthersContinue_Recovers);
                Case("manager runtime control", Manager_AddUpdateRemoveAndLocalCamera);
                Case("manager persisted registry", Manager_RunsFromPersistedRegistry);
            }
            finally
            {
                try { Directory.Delete(_tempRoot, true); } catch { }
            }

            Console.WriteLine($"=== multi-camera tests: {_passed} passed, {_failed} failed ===");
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

        private static bool Throws<T>(Action action) where T : Exception
        {
            try { action(); return false; }
            catch (T) { return true; }
            catch { return false; }
        }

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

        private static string NewTempDir(string name)
        {
            string dir = Path.Combine(_tempRoot, name + "-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static FakeCameraBridgeServer StartServer(byte gray)
        {
            var server = new FakeCameraBridgeServer();
            server.StreamFrames = new List<byte[]> { TestImages.Jpeg(gray, 64, 48) };
            server.StreamIntervalMs = 8;
            server.Start();
            return server;
        }

        private static int CountFor(List<(string Id, CameraFrame Frame)> frames, string id)
        {
            lock (frames) return frames.Count(f => f.Id == id);
        }

        // ───────────────────────────── registry ─────────────────────────────

        private static void Registry_CrudAndValidation()
        {
            var registry = new CameraRegistry();
            CameraDeviceSnapshot snap = registry.Register(new CameraRegistration
            {
                Id = "cam-a",
                EndpointUrl = "http://127.0.0.1:8080/"
            });
            Check("registry: register normalizes defaults",
                snap.Id == "cam-a" && snap.Name == "cam-a" && snap.EndpointUrl == "http://127.0.0.1:8080" &&
                snap.Enabled && snap.Status == CameraOnlineStatus.Offline && snap.Intrinsics == null &&
                snap.LastFrameUtc == null && snap.Fps == 0 && snap.ErrorMessage == null,
                $"{snap.Id} {snap.EndpointUrl} {snap.Status}");

            CameraDeviceSnapshot local = registry.Register(new CameraRegistration
            {
                Id = "cam-local",
                Name = "Local 0",
                DeviceIndex = 0,
                Station = "ST-1",
                Line = "L1",
                Enabled = false
            });
            Check("registry: local device registration with metadata",
                local.DeviceIndex == 0 && local.EndpointUrl == null && local.Name == "Local 0" &&
                local.Station == "ST-1" && local.Line == "L1" && !local.Enabled);
            Check("registry: count/get/tryget are case-insensitive on id",
                registry.Count == 2 && registry.Get("cam-a")?.Id == "cam-a" && registry.Get("CAM-A")?.Id == "cam-a" &&
                registry.TryGet("cam-a", out CameraDeviceSnapshot? found) && found?.Id == "cam-a" &&
                !registry.TryGet("missing", out CameraDeviceSnapshot? missing) && missing == null);

            Check("registry: duplicate id rejected",
                Throws<InvalidOperationException>(() => registry.Register(new CameraRegistration { Id = "cam-a", EndpointUrl = "http://127.0.0.1:8081" })));
            Check("registry: invalid or missing ids rejected",
                Throws<ArgumentException>(() => registry.Register(new CameraRegistration { Id = "", EndpointUrl = "http://127.0.0.1:8080" })) &&
                Throws<ArgumentException>(() => registry.Register(new CameraRegistration { Id = "-bad id", EndpointUrl = "http://127.0.0.1:8080" })) &&
                Throws<ArgumentException>(() => registry.Register(new CameraRegistration { Id = new string('a', 65), EndpointUrl = "http://127.0.0.1:8080" })));
            Check("registry: camera needs an endpointUrl or a deviceIndex",
                Throws<ArgumentException>(() => registry.Register(new CameraRegistration { Id = "cam-x" })));
            Check("registry: non-http endpoint rejected",
                Throws<ArgumentException>(() => registry.Register(new CameraRegistration { Id = "cam-y", EndpointUrl = "rtsp://127.0.0.1/live" })));
            Check("registry: negative device index rejected",
                Throws<ArgumentException>(() => registry.Register(new CameraRegistration { Id = "cam-z", DeviceIndex = -1 })));
            Check("registry: null registration rejected",
                Throws<ArgumentNullException>(() => registry.Register(null!)));

            registry.Register(new CameraRegistration { Id = "cam-b", EndpointUrl = "http://127.0.0.1:8081" });
            IReadOnlyList<CameraDeviceSnapshot> list = registry.List();
            Check("registry: list is ordered by id", list.Select(c => c.Id).SequenceEqual(new[] { "cam-a", "cam-b", "cam-local" }),
                string.Join(",", list.Select(c => c.Id)));

            CameraDeviceSnapshot fetched = registry.Get("cam-a")!;
            fetched.Registration.Name = "mutated";
            Check("registry: snapshots are defensive copies", registry.Get("cam-a")!.Name == "cam-a");

            var intrinsics = new CameraBridgeIntrinsics { Width = 640, Height = 480, Fx = 500, Fy = 500, Cx = 320, Cy = 240 };
            registry.UpdateIntrinsics("cam-a", intrinsics);
            registry.UpdateStatus("cam-a", CameraOnlineStatus.Error, "boom");
            CameraDeviceSnapshot updated = registry.Update(new CameraRegistration
            {
                Id = "cam-a",
                Name = "Renamed",
                Station = "ST-2",
                Line = "L2",
                EndpointUrl = "http://127.0.0.1:8080"
            });
            Check("registry: update keeps runtime status/error/intrinsics when endpoint is unchanged",
                updated.Name == "Renamed" && updated.Station == "ST-2" && updated.Line == "L2" &&
                updated.Status == CameraOnlineStatus.Error && updated.ErrorMessage == "boom" && updated.Intrinsics?.Fx == 500);

            CameraDeviceSnapshot moved = registry.Update(new CameraRegistration
            {
                Id = "cam-a",
                Name = "Renamed",
                EndpointUrl = "http://127.0.0.1:9090"
            });
            Check("registry: changing the endpoint clears the stale intrinsics cache",
                moved.Intrinsics == null && moved.EndpointUrl == "http://127.0.0.1:9090" && moved.Status == CameraOnlineStatus.Error);
            Check("registry: update of an unknown camera throws",
                Throws<KeyNotFoundException>(() => registry.Update(new CameraRegistration { Id = "nope", EndpointUrl = "http://127.0.0.1:8080" })));

            Check("registry: remove existing/unknown",
                registry.Remove("cam-b") && !registry.Remove("cam-b") && registry.Get("cam-b") == null && registry.Count == 2);
        }

        private static void Registry_RuntimeStatusAndIntrinsicsCache()
        {
            var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));
            var registry = new CameraRegistry(clock);
            registry.Register(new CameraRegistration { Id = "cam-a", EndpointUrl = "http://127.0.0.1:8080" });

            var intrinsics = new CameraBridgeIntrinsics
            {
                Width = 1280,
                Height = 720,
                Fx = 869.12,
                Fy = 869.12,
                Cx = 640,
                Cy = 360,
                DepthUnit = "mm",
                DepthScale = 1.0,
                Model = "m",
                FocalLengthMm = 12,
                WorkingDistanceMm = 800,
                Camera = new CameraBridgePose(new[] { 0.0, 1, 2 }, new[] { 0.0, 0, -1 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 1, 0 })
            };

            CameraDeviceSnapshot? online = registry.RecordFrame("cam-a", clock.GetUtcNow(), 24.5, intrinsics);
            Check("registry: record frame sets online/fps/last-frame/intrinsics",
                online != null && online.Status == CameraOnlineStatus.Online && online.LastFrameUtc == clock.GetUtcNow() &&
                online.Fps == 24.5 && online.ErrorMessage == null && online.Intrinsics?.Model == "m" &&
                online.Intrinsics!.Fx == 869.12 && online.UpdatedAtUtc == clock.GetUtcNow());

            clock.Advance(TimeSpan.FromMilliseconds(50));
            CameraDeviceSnapshot? second = registry.RecordFrame("cam-a", clock.GetUtcNow(), 20, null);
            Check("registry: later frames keep the cached intrinsics when none are supplied",
                second != null && second.Intrinsics?.Width == 1280 && second.Fps == 20 && second.LastFrameUtc == clock.GetUtcNow());

            CameraDeviceSnapshot? error = registry.UpdateStatus("cam-a", CameraOnlineStatus.Error, "timeout");
            Check("registry: error status clears fps and records the message",
                error != null && error.Status == CameraOnlineStatus.Error && error.Fps == 0 && error.ErrorMessage == "timeout");
            CameraDeviceSnapshot? reconnecting = registry.UpdateStatus("cam-a", CameraOnlineStatus.Reconnecting, null);
            Check("registry: reconnecting status clears the error message",
                reconnecting != null && reconnecting.Status == CameraOnlineStatus.Reconnecting && reconnecting.ErrorMessage == null);
            CameraDeviceSnapshot? recovered = registry.RecordFrame("cam-a", clock.GetUtcNow(), 30, null);
            Check("registry: a frame after an error recovers to Online and clears the error",
                recovered != null && recovered.Status == CameraOnlineStatus.Online && recovered.ErrorMessage == null && recovered.Fps == 30);

            Check("registry: unknown camera runtime updates return null/false",
                registry.UpdateStatus("ghost", CameraOnlineStatus.Online) == null &&
                registry.RecordFrame("ghost", clock.GetUtcNow(), 1) == null &&
                !registry.UpdateIntrinsics("ghost", intrinsics) &&
                registry.UpdateStatus("", CameraOnlineStatus.Online) == null);
        }

        private static void Registry_PersistenceRoundTrip()
        {
            string dir = NewTempDir("registry");
            string path = Path.Combine(dir, "nested", "cameras.json");

            var registry = new CameraRegistry();
            registry.Register(new CameraRegistration { Id = "cam-a", Name = "Station A", Station = "ST-10", Line = "Line 1", EndpointUrl = "http://127.0.0.1:8080" });
            registry.Register(new CameraRegistration { Id = "cam-b", Name = "Station B", Station = "ST-20", Line = "Line 1", EndpointUrl = "http://127.0.0.1:8081", Enabled = false });
            registry.Register(new CameraRegistration { Id = "cam-local", Name = "USB 0", DeviceIndex = 0 });
            var intrinsics = new CameraBridgeIntrinsics
            {
                Width = 1280,
                Height = 720,
                Fx = 869.12,
                Fy = 869.12,
                Cx = 640,
                Cy = 360,
                DepthUnit = "mm",
                DepthScale = 1.0,
                Model = "virtual-cam",
                FocalLengthMm = 12,
                WorkingDistanceMm = 800,
                Camera = new CameraBridgePose(new[] { 0.0, 2.2, -6.2 }, new[] { 0.0, -0.33, 0.94 }, new[] { 1.0, 0.0, 0.0 }, new[] { 0.0, 0.94, 0.33 })
            };
            registry.UpdateIntrinsics("cam-a", intrinsics);
            registry.UpdateStatus("cam-a", CameraOnlineStatus.Online);
            registry.Save(path);
            Check("persistence: save creates nested folders and writes the file", File.Exists(path));

            string json = File.ReadAllText(path);
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                JsonElement root = doc.RootElement;
                Check("persistence: document uses schemaVersion 1.0, cameras[] and camelCase fields",
                    root.GetProperty("schemaVersion").GetString() == "1.0" && root.GetProperty("cameras").GetArrayLength() == 3 &&
                    root.GetProperty("cameras")[0].GetProperty("id").GetString() == "cam-a" &&
                    root.GetProperty("cameras")[0].GetProperty("endpointUrl").GetString() == "http://127.0.0.1:8080" &&
                    root.GetProperty("cameras")[0].GetProperty("intrinsics").GetProperty("fx").GetDouble() == 869.12 &&
                    root.GetProperty("cameras")[0].GetProperty("intrinsics").GetProperty("model").GetString() == "virtual-cam" &&
                    root.GetProperty("cameras")[0].GetProperty("intrinsics").GetProperty("camera").GetProperty("position")[1].GetDouble() == 2.2 &&
                    root.GetProperty("cameras")[1].GetProperty("enabled").GetBoolean() == false &&
                    root.GetProperty("cameras")[2].GetProperty("deviceIndex").GetInt32() == 0 &&
                    !root.GetProperty("cameras")[2].TryGetProperty("endpointUrl", out _) &&
                    !root.GetProperty("cameras")[0].TryGetProperty("status", out _));
            }

            CameraRegistry loaded = CameraRegistry.Load(path);
            CameraDeviceSnapshot? la = loaded.Get("cam-a");
            CameraDeviceSnapshot? lb = loaded.Get("cam-b");
            CameraDeviceSnapshot? ll = loaded.Get("cam-local");
            Check("persistence: round-trip restores registrations",
                loaded.Count == 3 && la != null && la.Name == "Station A" && la.Station == "ST-10" && la.Line == "Line 1" &&
                la.EndpointUrl == "http://127.0.0.1:8080" && la.Enabled && lb != null && lb.Name == "Station B" && !lb.Enabled &&
                ll != null && ll.DeviceIndex == 0 && ll.EndpointUrl == null);
            Check("persistence: round-trip restores cached intrinsics and resets runtime status to Offline",
                la!.Intrinsics?.Fx == 869.12 && la.Intrinsics!.Model == "virtual-cam" && la.Intrinsics.Camera?.Position[2] == -6.2 &&
                la.Intrinsics.FocalLengthMm == 12 && la.Status == CameraOnlineStatus.Offline && la.ErrorMessage == null && la.LastFrameUtc == null,
                $"status={la.Status} fx={la.Intrinsics?.Fx}");

            Check("persistence: loading a missing file gives an empty registry",
                CameraRegistry.Load(Path.Combine(dir, "absent.json")).Count == 0);
            var target = new CameraRegistry();
            target.Register(new CameraRegistration { Id = "old", EndpointUrl = "http://127.0.0.1:1" });
            target.LoadFrom(path);
            Check("persistence: LoadFrom replaces existing contents",
                target.Count == 3 && target.Get("old") == null && target.Get("cam-a") != null);

            string badPath = Path.Combine(dir, "bad.json");
            File.WriteAllText(badPath, "{not json");
            Check("persistence: malformed JSON throws InvalidDataException", Throws<InvalidDataException>(() => CameraRegistry.Load(badPath)));

            string dupPath = Path.Combine(dir, "dup.json");
            File.WriteAllText(dupPath,
                "{\"schemaVersion\":\"1.0\",\"cameras\":[" +
                "{\"id\":\"a\",\"name\":\"a\",\"endpointUrl\":\"http://127.0.0.1:8080\"}," +
                "{\"id\":\"a\",\"name\":\"b\",\"endpointUrl\":\"http://127.0.0.1:8081\"}]}");
            Check("persistence: duplicate ids in file rejected", Throws<InvalidDataException>(() => CameraRegistry.Load(dupPath)));

            string versionPath = Path.Combine(dir, "version.json");
            File.WriteAllText(versionPath, "{\"schemaVersion\":\"2.0\",\"cameras\":[]}");
            Check("persistence: unsupported schemaVersion rejected", Throws<InvalidDataException>(() => CameraRegistry.Load(versionPath)));

            string invalidEntryPath = Path.Combine(dir, "invalid-entry.json");
            File.WriteAllText(invalidEntryPath, "{\"schemaVersion\":\"1.0\",\"cameras\":[{\"id\":\"a\",\"name\":\"a\"}]}");
            Check("persistence: invalid camera entry rejected on load", Throws<ArgumentException>(() => CameraRegistry.Load(invalidEntryPath)));

            Check("persistence: saving to an empty path rejected", Throws<ArgumentException>(() => registry.Save(" ")));
        }

        private static void Registry_ThreadSafety()
        {
            var registry = new CameraRegistry();
            Task[] registers = Enumerable.Range(0, 16)
                .Select(i => Task.Run(() => registry.Register(new CameraRegistration
                {
                    Id = $"cam-{i:D2}",
                    EndpointUrl = $"http://127.0.0.1:{8100 + i}"
                })))
                .ToArray();
            Task.WaitAll(registers);
            Check("concurrency: 16 parallel registrations all stored",
                registry.Count == 16 && registers.All(t => t.IsCompletedSuccessfully));

            Task[] mutators = Enumerable.Range(0, 16)
                .Select(i => Task.Run(() =>
                {
                    string id = $"cam-{i:D2}";
                    for (int k = 0; k < 60; k++)
                    {
                        registry.RecordFrame(id, DateTimeOffset.UtcNow, k);
                        registry.UpdateStatus(id, CameraOnlineStatus.Reconnecting, "x");
                        _ = registry.List();
                        _ = registry.Get(id);
                    }
                }))
                .ToArray();
            Task.WaitAll(mutators);
            IReadOnlyList<CameraDeviceSnapshot> list = registry.List();
            Check("concurrency: concurrent frame/status/list access keeps every camera consistent",
                registry.Count == 16 && list.Count == 16 &&
                list.All(c => c.Status == CameraOnlineStatus.Reconnecting && c.Fps == 0),
                $"count={list.Count} first={list[0].Status}/{list[0].Fps}");
        }

        // ───────────────────────────── manager ─────────────────────────────

        private static void Manager_StreamsThreeCameras_WithRouting()
        {
            using FakeCameraBridgeServer serverA = StartServer(70);
            using FakeCameraBridgeServer serverB = StartServer(140);
            using FakeCameraBridgeServer serverC = StartServer(210);
            try
            {
                var registry = new CameraRegistry();
                registry.Register(new CameraRegistration { Id = "cam-a", Name = "A", EndpointUrl = serverA.BaseUrl });
                registry.Register(new CameraRegistration { Id = "cam-b", Name = "B", EndpointUrl = serverB.BaseUrl });
                registry.Register(new CameraRegistration { Id = "cam-c", Name = "C", EndpointUrl = serverC.BaseUrl });

                using var manager = new MultiCameraManager(registry, FastOptions(), restartDelay: TimeSpan.FromMilliseconds(80));
                var allFrames = new List<(string Id, CameraFrame Frame)>();
                var handlerA = new List<CameraFrame>();
                var handlerB = new List<CameraFrame>();
                manager.FrameReceived += (id, frame) => { lock (allFrames) allFrames.Add((id, frame)); };
                manager.SetFrameHandler("cam-a", f => { lock (handlerA) handlerA.Add(f); });
                manager.SetFrameHandler("cam-b", f => { lock (handlerB) handlerB.Add(f); });

                manager.StartAsync().Wait(TimeSpan.FromSeconds(5));
                Check("manager: starts one session per enabled camera", manager.IsRunning && manager.ActiveCameraCount == 3,
                    $"running={manager.IsRunning} sessions={manager.ActiveCameraCount}");

                bool gotAll = TestWait.Until(() =>
                    CountFor(allFrames, "cam-a") >= 2 && CountFor(allFrames, "cam-b") >= 2 && CountFor(allFrames, "cam-c") >= 2, 8000);
                Check("manager: three cameras stream frames concurrently", gotAll,
                    $"a={CountFor(allFrames, "cam-a")} b={CountFor(allFrames, "cam-b")} c={CountFor(allFrames, "cam-c")}");

                CameraDeviceSnapshot? a = registry.Get("cam-a");
                CameraDeviceSnapshot? b = registry.Get("cam-b");
                CameraDeviceSnapshot? c = registry.Get("cam-c");
                Check("manager: registry shows Online with last frame, FPS, intrinsics and no error",
                    a != null && a.Status == CameraOnlineStatus.Online && a.LastFrameUtc != null && a.Fps > 0 &&
                    a.Intrinsics?.Width == 64 && a.ErrorMessage == null &&
                    b != null && b.Status == CameraOnlineStatus.Online && b.Fps > 0 && b.Intrinsics?.Width == 64 &&
                    c != null && c.Status == CameraOnlineStatus.Online && c.Fps > 0 && c.Intrinsics?.Width == 64,
                    $"a={a?.Status}/{a?.Fps} b={b?.Status}/{b?.Fps} c={c?.Status}/{c?.Fps}");

                List<(string Id, CameraFrame Frame)> snapshot;
                lock (allFrames) snapshot = allFrames.ToList();
                bool routed = snapshot.All(f =>
                    (f.Id == "cam-a" && f.Frame.RgbJpeg.SequenceEqual(serverA.StreamFrames[0])) ||
                    (f.Id == "cam-b" && f.Frame.RgbJpeg.SequenceEqual(serverB.StreamFrames[0])) ||
                    (f.Id == "cam-c" && f.Frame.RgbJpeg.SequenceEqual(serverC.StreamFrames[0])));
                Check("manager: each frame is routed under its camera id with that camera's JPEG + paired depth",
                    routed && snapshot.All(f => f.Frame.Depth != null && f.Frame.Intrinsics.Width == 64), $"frames={snapshot.Count}");
                lock (handlerA)
                lock (handlerB)
                {
                    Check("manager: per-camera handlers receive only their own camera's frames",
                        handlerA.Count >= 2 && handlerB.Count >= 2 &&
                        handlerA.All(f => f.RgbJpeg.SequenceEqual(serverA.StreamFrames[0])) &&
                        handlerB.All(f => f.RgbJpeg.SequenceEqual(serverB.StreamFrames[0])),
                        $"a={handlerA.Count} b={handlerB.Count}");
                }

                manager.ClearFrameHandler("cam-b");
                // Let any frame callback that was already in flight when the handler was cleared finish,
                // then take the baseline so the check is not racy on slow machines.
                Thread.Sleep(150);
                int beforeB;
                lock (handlerB) beforeB = handlerB.Count;
                Thread.Sleep(250);
                int afterB;
                lock (handlerB) afterB = handlerB.Count;
                Check("manager: clearing a handler stops delivery to it", afterB == beforeB, $"{beforeB}->{afterB}");
                Check("manager: other handlers and FrameReceived keep working after clearing cam-b",
                    TestWait.Until(() => CountFor(allFrames, "cam-b") > 2, 2000));

                manager.StopAsync().Wait(TimeSpan.FromSeconds(5));
                Check("manager: StopAsync ends sessions and marks cameras Offline",
                    !manager.IsRunning && manager.ActiveCameraCount == 0 &&
                    registry.List().All(x => x.Status == CameraOnlineStatus.Offline),
                    $"sessions={manager.ActiveCameraCount}");
            }
            finally
            {
                serverA.Stop();
                serverB.Stop();
                serverC.Stop();
            }
        }

        private static void Manager_OneCameraDown_OthersContinue_Recovers()
        {
            using FakeCameraBridgeServer serverA = StartServer(70);
            using FakeCameraBridgeServer serverB = StartServer(140);
            using FakeCameraBridgeServer serverC = StartServer(210);
            try
            {
                var registry = new CameraRegistry();
                registry.Register(new CameraRegistration { Id = "cam-a", EndpointUrl = serverA.BaseUrl });
                registry.Register(new CameraRegistration { Id = "cam-b", EndpointUrl = serverB.BaseUrl });
                registry.Register(new CameraRegistration { Id = "cam-c", EndpointUrl = serverC.BaseUrl });

                using var manager = new MultiCameraManager(registry, FastOptions(), restartDelay: TimeSpan.FromMilliseconds(90));
                var allFrames = new List<(string Id, CameraFrame Frame)>();
                var statusLog = new List<(string Id, CameraOnlineStatus Status, string? Error)>();
                manager.FrameReceived += (id, frame) => { lock (allFrames) allFrames.Add((id, frame)); };
                manager.StatusChanged += (id, status, error) => { lock (statusLog) statusLog.Add((id, status, error)); };
                manager.StartAsync().Wait(TimeSpan.FromSeconds(5));

                bool initialOnline = TestWait.Until(() =>
                    CountFor(allFrames, "cam-a") >= 1 && CountFor(allFrames, "cam-b") >= 1 && CountFor(allFrames, "cam-c") >= 1, 8000);
                Check("outage: all three cameras online before the outage", initialOnline);

                // Cam-C server goes down.
                serverC.Stop();
                bool cLeftOnline = TestWait.Until(() =>
                {
                    CameraOnlineStatus? status = registry.Get("cam-c")?.Status;
                    return status is CameraOnlineStatus.Error or CameraOnlineStatus.Reconnecting or CameraOnlineStatus.Offline;
                }, 6000);
                Check("outage: stopped camera leaves Online (Error/Reconnecting)", cLeftOnline, $"c={registry.Get("cam-c")?.Status}");

                int aBefore = CountFor(allFrames, "cam-a");
                int bBefore = CountFor(allFrames, "cam-b");
                Thread.Sleep(300);
                int aAfter = CountFor(allFrames, "cam-a");
                int bAfter = CountFor(allFrames, "cam-b");
                Check("outage: cam-a and cam-b keep streaming while cam-c is down",
                    aAfter > aBefore && bAfter > bBefore &&
                    registry.Get("cam-a")?.Status == CameraOnlineStatus.Online &&
                    registry.Get("cam-b")?.Status == CameraOnlineStatus.Online,
                    $"a {aBefore}->{aAfter} b {bBefore}->{bAfter} c={registry.Get("cam-c")?.Status}");

                // Slow CI runners can still be inside the client's reconnect/timeout path when the stream
                // first drops, so wait for the manager to report the Error transition before asserting.
                bool cErrorReported = TestWait.Until(() =>
                {
                    lock (statusLog)
                        return statusLog.Any(e => e.Id == "cam-c" && e.Status == CameraOnlineStatus.Error && !string.IsNullOrEmpty(e.Error));
                }, 6000);
                lock (statusLog)
                {
                    Check("outage: StatusChanged reports cam-c Error with a message",
                        cErrorReported,
                        string.Join("; ", statusLog.Where(e => e.Id == "cam-c").Select(e => $"{e.Status}:{e.Error}").Distinct().Take(4)));
                }

                // Cam-C comes back: the manager must reconnect on its own.
                int cDuring = CountFor(allFrames, "cam-c");
                serverC.Start();
                bool cRecovered = TestWait.Until(() =>
                {
                    CameraDeviceSnapshot? c = registry.Get("cam-c");
                    return c != null && c.Status == CameraOnlineStatus.Online && CountFor(allFrames, "cam-c") > cDuring;
                }, 8000);
                Check("outage: cam-c recovers automatically when the server returns",
                    cRecovered && registry.Get("cam-c")?.ErrorMessage == null,
                    $"c={registry.Get("cam-c")?.Status} frames={CountFor(allFrames, "cam-c")}");

                // Cam-A goes down permanently while B and C stay healthy.
                int bBefore2 = CountFor(allFrames, "cam-b");
                int cBefore2 = CountFor(allFrames, "cam-c");
                serverA.Stop();
                bool aDown = TestWait.Until(() =>
                {
                    CameraOnlineStatus? status = registry.Get("cam-a")?.Status;
                    return status is CameraOnlineStatus.Error or CameraOnlineStatus.Reconnecting;
                }, 6000);
                Thread.Sleep(250);
                Check("outage: a second camera going down does not disturb the remaining cameras",
                    aDown && CountFor(allFrames, "cam-b") > bBefore2 && CountFor(allFrames, "cam-c") > cBefore2 &&
                    registry.Get("cam-b")?.Status == CameraOnlineStatus.Online &&
                    registry.Get("cam-c")?.Status == CameraOnlineStatus.Online,
                    $"a={registry.Get("cam-a")?.Status} b+={CountFor(allFrames, "cam-b") - bBefore2} c+={CountFor(allFrames, "cam-c") - cBefore2}");

                manager.StopAsync().Wait(TimeSpan.FromSeconds(5));
                Check("outage: StopAsync completes promptly even with a camera down",
                    !manager.IsRunning && manager.ActiveCameraCount == 0);
            }
            finally
            {
                serverA.Stop();
                serverB.Stop();
                serverC.Stop();
            }
        }

        private static void Manager_AddUpdateRemoveAndLocalCamera()
        {
            using FakeCameraBridgeServer serverA = StartServer(70);
            using FakeCameraBridgeServer serverD = StartServer(150);
            using FakeCameraBridgeServer serverD2 = StartServer(230);
            using FakeCameraBridgeServer serverOff = StartServer(40);
            try
            {
                var registry = new CameraRegistry();
                registry.Register(new CameraRegistration { Id = "cam-a", EndpointUrl = serverA.BaseUrl });
                registry.Register(new CameraRegistration { Id = "cam-local", Name = "USB camera", DeviceIndex = 0 });
                registry.Register(new CameraRegistration { Id = "cam-off", EndpointUrl = serverOff.BaseUrl, Enabled = false });

                using var manager = new MultiCameraManager(registry, FastOptions(), restartDelay: TimeSpan.FromMilliseconds(80));
                var allFrames = new List<(string Id, CameraFrame Frame)>();
                manager.FrameReceived += (id, frame) => { lock (allFrames) allFrames.Add((id, frame)); };
                manager.StartAsync().Wait(TimeSpan.FromSeconds(5));

                Check("runtime: only enabled endpoint cameras get a session",
                    manager.ActiveCameraCount == 1 && TestWait.Until(() => CountFor(allFrames, "cam-a") >= 1, 5000) &&
                    registry.Get("cam-a")?.Status == CameraOnlineStatus.Online);
                CameraDeviceSnapshot? local = registry.Get("cam-local");
                CameraDeviceSnapshot? off = registry.Get("cam-off");
                Check("runtime: local-device camera stays Offline with an explanatory message",
                    local != null && local.Status == CameraOnlineStatus.Offline && local.ErrorMessage != null &&
                    local.ErrorMessage!.Contains("endpointUrl"), local?.ErrorMessage ?? "");
                Check("runtime: disabled camera stays Offline and is never started",
                    off != null && off.Status == CameraOnlineStatus.Offline && off.ErrorMessage == null &&
                    serverOff.StreamRequests == 0 && serverOff.RequestsToIntrinsics == 0,
                    $"off requests={serverOff.StreamRequests}");

                // Add a camera at runtime.
                CameraDeviceSnapshot added = manager.AddCameraAsync(new CameraRegistration { Id = "cam-d", Name = "D", EndpointUrl = serverD.BaseUrl }).GetAwaiter().GetResult();
                Check("runtime: AddCameraAsync registers and starts the new camera while running",
                    added.Id == "cam-d" && registry.Count == 4 && manager.ActiveCameraCount == 2 &&
                    TestWait.Until(() => registry.Get("cam-d")?.Status == CameraOnlineStatus.Online && CountFor(allFrames, "cam-d") >= 1, 6000),
                    $"sessions={manager.ActiveCameraCount} d={registry.Get("cam-d")?.Status}");

                // Disable cam-d at runtime.
                manager.UpdateCameraAsync(new CameraRegistration { Id = "cam-d", Name = "D", EndpointUrl = serverD.BaseUrl, Enabled = false }).GetAwaiter().GetResult();
                Check("runtime: UpdateCameraAsync(disabled) stops the session and marks Offline",
                    registry.Get("cam-d")?.Status == CameraOnlineStatus.Offline && !registry.Get("cam-d")!.Enabled &&
                    manager.ActiveCameraCount == 1, $"sessions={manager.ActiveCameraCount} d={registry.Get("cam-d")?.Status}");
                int dBefore;
                lock (allFrames) dBefore = allFrames.Count(f => f.Id == "cam-d");
                Thread.Sleep(120);
                int dAfter;
                lock (allFrames) dAfter = allFrames.Count(f => f.Id == "cam-d");
                Check("runtime: disabled camera stops delivering frames", dAfter == dBefore, $"{dBefore}->{dAfter}");

                // Re-enable cam-d and move it to another endpoint.
                manager.UpdateCameraAsync(new CameraRegistration { Id = "cam-d", Name = "D", EndpointUrl = serverD2.BaseUrl, Enabled = true }).GetAwaiter().GetResult();
                bool dMoved = TestWait.Until(() =>
                {
                    CameraDeviceSnapshot? d = registry.Get("cam-d");
                    lock (allFrames)
                        return d?.Status == CameraOnlineStatus.Online && d.EndpointUrl == serverD2.BaseUrl &&
                               allFrames.Any(f => f.Id == "cam-d" && f.Frame.RgbJpeg.SequenceEqual(serverD2.StreamFrames[0]));
                }, 7000);
                Check("runtime: re-enabled camera on a new endpoint streams from the new server",
                    dMoved && manager.ActiveCameraCount == 2, $"d={registry.Get("cam-d")?.Status} sessions={manager.ActiveCameraCount}");

                // Remove cam-a at runtime; cam-d keeps streaming.
                bool removed = manager.RemoveCameraAsync("cam-a").GetAwaiter().GetResult();
                Check("runtime: RemoveCameraAsync returns true and deletes the camera",
                    removed && registry.Get("cam-a") == null && manager.ActiveCameraCount == 1 && !manager.RemoveCameraAsync("cam-a").GetAwaiter().GetResult());
                int dCount = CountFor(allFrames, "cam-d");
                bool stillStreaming = TestWait.Until(() => CountFor(allFrames, "cam-d") > dCount + 1, 4000);
                Check("runtime: remaining camera keeps streaming after a removal", stillStreaming);

                // Stop and restart the manager (sessions restart for enabled endpoint cameras only).
                manager.StopAsync().Wait(TimeSpan.FromSeconds(5));
                Check("runtime: StopAsync marks remaining cameras Offline", manager.ActiveCameraCount == 0 && registry.Get("cam-d")?.Status == CameraOnlineStatus.Offline);
                manager.StartAsync().Wait(TimeSpan.FromSeconds(5));
                Check("runtime: StartAsync can be called again and resumes cam-d only",
                    manager.IsRunning && manager.ActiveCameraCount == 1 && registry.Get("cam-local")?.Status == CameraOnlineStatus.Offline &&
                    TestWait.Until(() => registry.Get("cam-d")?.Status == CameraOnlineStatus.Online, 6000),
                    $"sessions={manager.ActiveCameraCount} d={registry.Get("cam-d")?.Status}");

                manager.Dispose();
                bool rejected = false;
                try { manager.AddCameraAsync(new CameraRegistration { Id = "late", EndpointUrl = serverD.BaseUrl }).GetAwaiter().GetResult(); }
                catch (ObjectDisposedException) { rejected = true; }
                Check("runtime: disposed manager rejects further mutations and double dispose is safe",
                    rejected && manager.ActiveCameraCount == 0);
                manager.Dispose();
            }
            finally
            {
                serverA.Stop();
                serverD.Stop();
                serverD2.Stop();
                serverOff.Stop();
            }
        }

        private static void Manager_RunsFromPersistedRegistry()
        {
            using FakeCameraBridgeServer serverA = StartServer(80);
            using FakeCameraBridgeServer serverB = StartServer(180);
            string dir = NewTempDir("manager-persist");
            string path = Path.Combine(dir, "cameras.json");

            using var manager = new MultiCameraManager(
                BuildAndSave(path, serverA.BaseUrl, serverB.BaseUrl), FastOptions(), restartDelay: TimeSpan.FromMilliseconds(80));
            // The registry above was returned by CameraRegistry.Load; its live instance is manager.Registry.
            var frames = new List<(string Id, CameraFrame Frame)>();
            manager.FrameReceived += (id, frame) => { lock (frames) frames.Add((id, frame)); };
            try
            {
                manager.StartAsync().Wait(TimeSpan.FromSeconds(5));
                bool bothOnline = TestWait.Until(() => CountFor(frames, "cam-a") >= 2 && CountFor(frames, "cam-b") >= 2, 8000);
                Check("persisted manager: loaded registry cameras stream concurrently",
                    bothOnline && manager.Registry.Get("cam-a")?.Status == CameraOnlineStatus.Online &&
                    manager.Registry.Get("cam-b")?.Status == CameraOnlineStatus.Online,
                    $"a={CountFor(frames, "cam-a")} b={CountFor(frames, "cam-b")}");

                manager.StopAsync().Wait(TimeSpan.FromSeconds(5));
                manager.Registry.Save(path);
                CameraRegistry reloaded = CameraRegistry.Load(path);
                Check("persisted manager: stopping persists intrinsics cache back to JSON",
                    reloaded.Get("cam-a")?.Intrinsics?.Width == 64 && reloaded.Get("cam-a")?.Status == CameraOnlineStatus.Offline &&
                    reloaded.Get("cam-c")?.Enabled == false);
            }
            finally
            {
                serverA.Stop();
                serverB.Stop();
            }

            // A second manager over the reloaded file also runs.
            using FakeCameraBridgeServer serverA2 = StartServer(85);
            using FakeCameraBridgeServer serverB2 = StartServer(185);
            using var second = new MultiCameraManager(
                BuildAndSave(Path.Combine(dir, "second.json"), serverA2.BaseUrl, serverB2.BaseUrl), FastOptions(), restartDelay: TimeSpan.FromMilliseconds(80));
            try
            {
                var frames2 = new List<(string Id, CameraFrame Frame)>();
                second.FrameReceived += (id, frame) => { lock (frames2) frames2.Add((id, frame)); };
                second.StartAsync().Wait(TimeSpan.FromSeconds(5));
                bool bothOnline = TestWait.Until(() => CountFor(frames2, "cam-a") >= 1 && CountFor(frames2, "cam-b") >= 1, 8000);
                Check("persisted manager: a fresh manager over saved JSON runs again", bothOnline);
                second.StopAsync().Wait(TimeSpan.FromSeconds(5));
            }
            finally
            {
                serverA2.Stop();
                serverB2.Stop();
            }
        }

        private static CameraRegistry BuildAndSave(string path, string urlA, string urlB)
        {
            var registry = new CameraRegistry();
            registry.Register(new CameraRegistration { Id = "cam-a", Name = "Station A", Station = "ST-1", Line = "L1", EndpointUrl = urlA });
            registry.Register(new CameraRegistration { Id = "cam-b", Name = "Station B", Station = "ST-2", Line = "L1", EndpointUrl = urlB });
            registry.Register(new CameraRegistration { Id = "cam-c", Name = "Disabled", EndpointUrl = urlA, Enabled = false });
            registry.Save(path);
            return CameraRegistry.Load(path);
        }

        private sealed class FixedTimeProvider : TimeProvider
        {
            private DateTimeOffset _now;
            public FixedTimeProvider(DateTimeOffset now) => _now = now;
            public override DateTimeOffset GetUtcNow() => _now;
            public void Advance(TimeSpan delta) => _now += delta;
        }
    }
}
