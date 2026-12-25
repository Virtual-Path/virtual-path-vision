using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.CameraBridge;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Headless tests for the CameraBridge live source adapter: intrinsics parsing, 16-bit depth
    /// PNG decoding, MJPEG multipart parsing, retry/backoff/reconnect, status and cancellation,
    /// all against an in-process fake CameraBridge HTTP server.
    /// </summary>
    internal static class CameraBridgeTests
    {
        private static int _passed;
        private static int _failed;

        public static int Run()
        {
            Console.WriteLine("=== camera bridge tests ===");
            _passed = 0;
            _failed = 0;

            Case("intrinsics contract", Intrinsics_ParsesContractAndOptionalFields);
            Case("intrinsics invalid", Intrinsics_RejectsInvalidPayloads);
            Case("multipart parsing", MultipartBoundary_And_BoundaryDelimitedParser);
            Case("options normalization", Options_NormalizesBaseUrlAndValidates);
            Case("capture pairing", CaptureFrame_PairsRgbDepthIntrinsics);
            Case("depth/rgb endpoints", DepthAndRgb_RawAndDecoded);
            Case("invalid depth png", InvalidDepthPng_IsRejectedWithoutRetry);
            Case("transient retry", TransientFailures_RetriedThenSucceed);
            Case("retry exhaustion", ExhaustedRetries_LeaveErrorStatus);
            Case("non-transient 404", NonTransient404_IsNotRetried);
            Case("timeout recovery", RequestTimeout_RetriedThenRecovers);
            Case("timeout exhaustion", RequestTimeout_Exhausted_Throws);
            Case("one-shot cancellation", Cancellation_OneShot_StopsPromptly);
            Case("stream paired frames", Stream_YieldsPairedFrames);
            Case("stream no depth", Stream_WithoutDepthPairing);
            Case("stream drop reconnect", Stream_DropReconnectsWithBackoff);
            Case("stream reconnect exhaustion", Stream_ExhaustsReconnects_EndsInError);
            Case("stream stall reconnect", Stream_StallTriggersReconnect);
            Case("stream header timeout", Stream_HeaderTimeout_Reconnects);
            Case("stream restart reconnect", Stream_ReconnectsAfterServerRestart);
            Case("stream cancellation", Stream_CancellationStopsPromptly);
            Case("dispose", Dispose_CancelsAndRejectsFurtherCalls);

            Console.WriteLine($"=== camera bridge tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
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

        // ───────────────────────────── intrinsics ─────────────────────────────

        private static void Intrinsics_ParsesContractAndOptionalFields()
        {
            string json = TestImages.IntrinsicsJson(1280, 720, 869.12, 869.12, 640.0, 360.0);
            CameraBridgeIntrinsics intr = CameraBridgeIntrinsics.Parse(json);

            Check("intrinsics: width/height parsed", intr.Width == 1280 && intr.Height == 720, $"{intr.Width}x{intr.Height}");
            Check("intrinsics: fx/fy/cx/cy parsed",
                Math.Abs(intr.Fx - 869.12) < 1e-9 && Math.Abs(intr.Fy - 869.12) < 1e-9 && intr.Cx == 640.0 && intr.Cy == 360.0,
                $"fx={intr.Fx} cx={intr.Cx}");
            Check("intrinsics: near/far/depthUnit/depthScale parsed",
                intr.Near == 0.1 && intr.Far == 1000.0 && intr.DepthUnit == "mm" && intr.DepthScale == 1.0,
                $"{intr.Near}/{intr.Far} {intr.DepthUnit} x{intr.DepthScale}");
            Check("intrinsics: camera pose parsed",
                intr.Camera != null &&
                intr.Camera.Position.SequenceEqual(new[] { 0.0, 2.2, -6.2 }) &&
                intr.Camera.Front.SequenceEqual(new[] { 0.0, -0.33, 0.94 }) &&
                intr.Camera.Right.SequenceEqual(new[] { 1.0, 0.0, 0.0 }) &&
                intr.Camera.Up.SequenceEqual(new[] { 0.0, 0.94, 0.33 }),
                intr.Camera?.Position.Length.ToString() ?? "<null>");
            Check("intrinsics: optional fields absent for the base contract",
                intr.Model == null && intr.FocalLengthMm == null && intr.WorkingDistanceMm == null);

            CameraBridgeIntrinsics withOptional = CameraBridgeIntrinsics.Parse(
                TestImages.IntrinsicsJson(1280, 720, 869.12, 869.12, 640.0, 360.0, includeOptionalFields: true));
            Check("intrinsics: optional model/focalLengthMm/workingDistanceMm parsed",
                withOptional.Model == "virtual-cam-12mm-1/2.8in" && withOptional.FocalLengthMm == 12 && withOptional.WorkingDistanceMm == 800,
                $"{withOptional.Model} f={withOptional.FocalLengthMm} d={withOptional.WorkingDistanceMm}");

            var pinhole = intr.ToCameraIntrinsics();
            Check("intrinsics: converts to Vision3D pinhole",
                Math.Abs(pinhole.Fx - 869.12f) < 0.01f && Math.Abs(pinhole.Fy - 869.12f) < 0.01f && pinhole.Cx == 640f && pinhole.Cy == 360f && !pinhole.HasDistortion);

            CameraBridgeIntrinsics roundTrip = CameraBridgeIntrinsics.Parse(withOptional.ToJson());
            Check("intrinsics: JSON round-trip preserves fields",
                roundTrip.Width == 1280 && roundTrip.Height == 720 && roundTrip.Model == withOptional.Model &&
                roundTrip.FocalLengthMm == 12 && roundTrip.WorkingDistanceMm == 800 &&
                roundTrip.Camera != null && roundTrip.Camera.Up[2] == 0.33);
        }

        private static void Intrinsics_RejectsInvalidPayloads()
        {
            string json = TestImages.IntrinsicsJson();
            Check("intrinsics: empty payload rejected", !CameraBridgeIntrinsics.TryParse("", out _, out _));
            Check("intrinsics: missing fx rejected", !CameraBridgeIntrinsics.TryParse(json.Replace("\"fx\":869.12,", ""), out _, out _));
            Check("intrinsics: zero width rejected", !CameraBridgeIntrinsics.TryParse(json.Replace("\"width\":1280", "\"width\":0"), out _, out _));
            Check("intrinsics: fractional height rejected", !CameraBridgeIntrinsics.TryParse(json.Replace("\"height\":720", "\"height\":720.5"), out _, out _));
            Check("intrinsics: non-mm depthUnit rejected", !CameraBridgeIntrinsics.TryParse(json.Replace("\"depthUnit\":\"mm\"", "\"depthUnit\":\"cm\""), out _, out _));
            Check("intrinsics: non-positive depthScale rejected", !CameraBridgeIntrinsics.TryParse(json.Replace("\"depthScale\":1.0", "\"depthScale\":0"), out _, out _));
            Check("intrinsics: malformed JSON rejected", !CameraBridgeIntrinsics.TryParse("{not json", out _, out _));

            bool threw = false;
            bool transient = true;
            try
            {
                CameraBridgeIntrinsics.Parse("{\"width\":1}");
            }
            catch (CameraBridgeException ex)
            {
                threw = true;
                transient = ex.IsTransient;
            }
            Check("intrinsics: Parse throws non-transient CameraBridgeException", threw && !transient);
        }

        // ───────────────────────────── multipart / options ─────────────────────────────

        private static void MultipartBoundary_And_BoundaryDelimitedParser()
        {
            Check("multipart: parses unquoted boundary",
                MjpegMultipartReader.ParseBoundary("multipart/x-mixed-replace; boundary=vpframe") == "vpframe");
            Check("multipart: parses quoted boundary with spaces",
                MjpegMultipartReader.ParseBoundary("multipart/x-mixed-replace; charset=x; boundary=\"a b\"") == "a b");
            Check("multipart: missing boundary returns null", MjpegMultipartReader.ParseBoundary("image/jpeg") == null);

            byte[] a = { 1, 2, 3, 4, 5 };
            byte[] b = { 9, 8, 7 };
            var body = new List<byte>();
            body.AddRange(Encoding.ASCII.GetBytes("preamble\r\n--frame\r\nContent-Type: image/jpeg\r\n\r\n"));
            body.AddRange(a);
            body.AddRange(Encoding.ASCII.GetBytes("\r\n--frame\r\nContent-Type: image/jpeg\r\n\r\n"));
            body.AddRange(b);
            body.AddRange(Encoding.ASCII.GetBytes("\r\n--frame--\r\n"));

            List<byte[]> frames = ReadAllFramesAsync(body.ToArray(), "frame").GetAwaiter().GetResult();
            Check("multipart: boundary-delimited parts (no Content-Length) yield payloads",
                frames.Count == 2 && frames[0].SequenceEqual(a) && frames[1].SequenceEqual(b), $"count={frames.Count}");

            byte[] lf = Encoding.ASCII.GetBytes("--f\nContent-Type: image/jpeg\n\nabc\n--f--\n");
            List<byte[]> lfFrames = ReadAllFramesAsync(lf, "f").GetAwaiter().GetResult();
            Check("multipart: LF-only line endings supported",
                lfFrames.Count == 1 && Encoding.ASCII.GetString(lfFrames[0]) == "abc", $"count={lfFrames.Count}");
        }

        private static async Task<List<byte[]>> ReadAllFramesAsync(byte[] body, string boundary)
        {
            var frames = new List<byte[]>();
            using var ms = new MemoryStream(body);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await foreach (byte[] frame in MjpegMultipartReader.ReadFramesAsync(ms, boundary, TimeSpan.FromSeconds(2), cts.Token))
                frames.Add(frame);
            return frames;
        }

        private static void Options_NormalizesBaseUrlAndValidates()
        {
            using (var c1 = new CameraBridgeClient("http://127.0.0.1:8080/"))
                Check("client: trailing slash trimmed", c1.BaseUrl == "http://127.0.0.1:8080" && c1.CameraId == "cam1", c1.BaseUrl);
            using (var c2 = new CameraBridgeClient("http://127.0.0.1:8080/cam1/"))
                Check("client: base URL ending in /cam1 is accepted and stripped", c2.BaseUrl == "http://127.0.0.1:8080" && c2.CameraId == "cam1", c2.BaseUrl);
            using (var c3 = new CameraBridgeClient(new CameraBridgeOptions { BaseUrl = "http://127.0.0.1:9000/api", CameraId = "cam2" }))
                Check("client: base path prefix preserved", c3.BaseUrl == "http://127.0.0.1:9000/api" && c3.CameraId == "cam2", c3.BaseUrl);

            bool badScheme = false;
            try { _ = new CameraBridgeClient("ftp://example.com"); } catch (ArgumentException) { badScheme = true; }
            Check("client: non-http base URL rejected", badScheme);

            bool slashId = false;
            try { _ = new CameraBridgeClient(new CameraBridgeOptions { BaseUrl = "http://127.0.0.1:8080", CameraId = "a/b" }); }
            catch (ArgumentException) { slashId = true; }
            Check("client: camera id with slash rejected", slashId);

            bool badTimeout = false;
            try { _ = new CameraBridgeClient(new CameraBridgeOptions { BaseUrl = "http://127.0.0.1:8080", RequestTimeout = TimeSpan.Zero }); }
            catch (ArgumentOutOfRangeException) { badTimeout = true; }
            Check("client: non-positive request timeout rejected", badTimeout);
        }

        // ───────────────────────────── one-shot capture ─────────────────────────────

        private static void CaptureFrame_PairsRgbDepthIntrinsics()
        {
            using var server = new FakeCameraBridgeServer();
            server.IntrinsicsJson = Encoding.UTF8.GetBytes(TestImages.IntrinsicsJson(4, 3, 100.5, 101.5, 2.0, 1.5, includeOptionalFields: true));
            ushort[] mm = { 0, 500, 1200, 65535, 1, 2, 3, 4, 5, 6, 7, 8 };
            server.DepthPng = TestImages.DepthPng(mm, 4, 3);
            server.RgbJpeg = TestImages.Jpeg(200, 32, 24);
            server.Start();

            using var client = new CameraBridgeClient(new CameraBridgeOptions { BaseUrl = server.BaseUrl });
            DateTimeOffset before = DateTimeOffset.UtcNow;
            CameraFrame frame = Await(client.CaptureFrameAsync());

            Check("capture: intrinsics mapped",
                frame.Intrinsics.Width == 4 && frame.Intrinsics.Height == 3 && frame.Intrinsics.Fx == 100.5 &&
                frame.Intrinsics.Cx == 2.0 && frame.Intrinsics.Model == "virtual-cam-12mm-1/2.8in",
                frame.Intrinsics.ToString());
            Check("capture: depth PNG16 converted to millimetres",
                frame.Depth != null && frame.Depth!.Width == 4 && frame.Depth.Height == 3 &&
                frame.Depth.Depth[0] == 0f && frame.Depth.Depth[1] == 500f && frame.Depth.Depth[3] == 65535f,
                frame.Depth == null ? "<null>" : $"{frame.Depth.Width}x{frame.Depth.Height}");
            Check("capture: RGB JPEG bytes preserved", frame.RgbJpeg.SequenceEqual(server.RgbJpeg), $"len={frame.RgbJpeg.Length}");
            Check("capture: RGB decoded to ColorFrame",
                frame.Color != null && frame.Color!.Width == 32 && frame.Color.Height == 24 &&
                frame.Color.Rgb.Length == 32 * 24 * 3 && frame.Color.Rgb[0] > 150,
                frame.Color == null ? "<null>" : $"{frame.Color.Width}x{frame.Color.Height}");
            Check("capture: identity/timestamp/sequence set",
                frame.CameraId == "cam1" && frame.Sequence == 1 &&
                frame.TimestampUtc >= before && frame.TimestampUtc <= DateTimeOffset.UtcNow);

            CameraBridgeStatus status = client.Status;
            Check("capture: status connected with last-frame time and counters",
                status.State == CameraBridgeConnectionState.Connected && status.FramesReceived == 1 &&
                status.LastFrameUtc != null && status.LastConnectedUtc != null && status.LastError == null,
                $"{status.State} frames={status.FramesReceived}");

            CameraFrame frame2 = Await(client.CaptureFrameAsync(includeRgb: false, decodeRgb: false));
            Check("capture: includeRgb=false leaves RGB empty and Color null",
                frame2.RgbJpeg.Length == 0 && frame2.Color == null && frame2.Depth != null && frame2.Sequence == 2);
            Check("capture: second capture increments frames received", client.Status.FramesReceived == 2);
        }

        private static void DepthAndRgb_RawAndDecoded()
        {
            using var server = new FakeCameraBridgeServer();
            server.RgbJpeg = TestImages.Jpeg(180, 16, 12);
            server.Start();

            using var client = new CameraBridgeClient(new CameraBridgeOptions { BaseUrl = server.BaseUrl });
            var observed = new List<CameraBridgeConnectionState>();
            client.StatusChanged += s => { lock (observed) observed.Add(s.State); };

            byte[] png = Await(client.GetDepthPngAsync());
            Check("depth: raw PNG bytes returned", png.SequenceEqual(server.DepthPng), $"len={png.Length}");
            byte[] jpeg = Await(client.GetRgbJpegAsync());
            Check("rgb: raw JPEG bytes returned", jpeg.SequenceEqual(server.RgbJpeg), $"len={jpeg.Length}");
            var color = Await(client.GetRgbAsync());
            Check("rgb: decoded to RGB pixels", color.Width == 16 && color.Height == 12 && color.Rgb.Length == 16 * 12 * 3 && color.Rgb[1] > 140);
            var depth = Await(client.GetDepthAsync());
            Check("depth: decoded millimetres", depth.Width == 2 && depth.Height == 2 && depth.Depth.SequenceEqual(new[] { 0f, 500f, 1200f, 65535f }));
            var intrinsics = Await(client.GetIntrinsicsAsync());
            Check("intrinsics: fetched over HTTP", intrinsics.Width == 64 && intrinsics.Height == 48 && intrinsics.Fx == 50.0);

            lock (observed)
            {
                Check("status: transitions include Connecting then Connected",
                    observed.Contains(CameraBridgeConnectionState.Connecting) && observed.Contains(CameraBridgeConnectionState.Connected),
                    string.Join(",", observed));
            }
        }

        private static void InvalidDepthPng_IsRejectedWithoutRetry()
        {
            using var server = new FakeCameraBridgeServer();
            server.DepthPng = TestImages.GrayPng(128, 8, 6); // 8-bit, not the 16-bit contract
            server.Start();

            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                MaxRetries = 3,
                RetryBaseDelay = TimeSpan.FromMilliseconds(5)
            });

            CameraBridgeException? error = null;
            try { Await(client.GetDepthAsync()); }
            catch (CameraBridgeException ex) { error = ex; }

            Check("depth: 8-bit PNG rejected as non-transient", error != null && !error.IsTransient && error.Message.Contains("16-bit"),
                error?.Message ?? "<no error>");
            Check("depth: payload error is not retried", server.RequestsToDepth == 1, $"requests={server.RequestsToDepth}");
            Check("depth: status becomes Error", client.State == CameraBridgeConnectionState.Error && (client.Status.LastError ?? "").Contains("depth"),
                client.Status.LastError ?? "");
        }

        // ───────────────────────────── retry / timeout / cancellation ─────────────────────────────

        private static void TransientFailures_RetriedThenSucceed()
        {
            using var server = new FakeCameraBridgeServer { IntrinsicsFailuresRemaining = 2 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                MaxRetries = 3,
                RetryBaseDelay = TimeSpan.FromMilliseconds(15),
                RetryBackoffFactor = 2.0,
                MaxRetryDelay = TimeSpan.FromSeconds(1)
            });
            var states = new List<CameraBridgeConnectionState>();
            client.StatusChanged += s => { lock (states) states.Add(s.State); };

            var sw = Stopwatch.StartNew();
            CameraBridgeIntrinsics intrinsics = Await(client.GetIntrinsicsAsync());
            sw.Stop();

            Check("retry: call succeeds after two transient 503s", intrinsics.Width == 64, $"{intrinsics}");
            Check("retry: server saw three attempts", server.RequestsToIntrinsics == 3, $"requests={server.RequestsToIntrinsics}");
            Check("retry: backoff applied between attempts (15ms + 30ms)", sw.ElapsedMilliseconds >= 35, $"{sw.ElapsedMilliseconds} ms");
            Check("retry: status connected, retries counted, error cleared",
                client.State == CameraBridgeConnectionState.Connected && client.Status.Retries == 2 && client.Status.LastError == null,
                $"{client.State} retries={client.Status.Retries}");
            lock (states)
            {
                Check("retry: status transitions include Reconnecting",
                    states.Contains(CameraBridgeConnectionState.Reconnecting) && states.Contains(CameraBridgeConnectionState.Connected),
                    string.Join(",", states));
            }
        }

        private static void ExhaustedRetries_LeaveErrorStatus()
        {
            using var server = new FakeCameraBridgeServer { IntrinsicsFailuresRemaining = 10 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                MaxRetries = 1,
                RetryBaseDelay = TimeSpan.FromMilliseconds(5)
            });
            var states = new List<CameraBridgeConnectionState>();
            client.StatusChanged += s => { lock (states) states.Add(s.State); };

            CameraBridgeException? error = null;
            try { Await(client.GetIntrinsicsAsync()); }
            catch (CameraBridgeException ex) { error = ex; }

            Check("retry exhaustion: throws CameraBridgeException", error != null && error.Message.Contains("503") && error.Message.Contains("2 attempt"),
                error?.Message ?? "<no error>");
            Check("retry exhaustion: server saw maxRetries+1 attempts", server.RequestsToIntrinsics == 2, $"requests={server.RequestsToIntrinsics}");
            Check("retry exhaustion: status Error with last error retained",
                client.State == CameraBridgeConnectionState.Error && (client.Status.LastError ?? "").Contains("503") && client.Status.Retries == 1,
                $"{client.State} retries={client.Status.Retries} error={client.Status.LastError}");
            lock (states)
            {
                Check("retry exhaustion: never reports Connected",
                    states.Contains(CameraBridgeConnectionState.Error) && !states.Contains(CameraBridgeConnectionState.Connected),
                    string.Join(",", states));
            }
        }

        private static void NonTransient404_IsNotRetried()
        {
            using var server = new FakeCameraBridgeServer { IntrinsicsStatusOverride = 404 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                MaxRetries = 3,
                RetryBaseDelay = TimeSpan.FromMilliseconds(5)
            });

            CameraBridgeException? error = null;
            try { Await(client.GetIntrinsicsAsync()); }
            catch (CameraBridgeException ex) { error = ex; }

            Check("non-transient: HTTP 404 fails immediately", error != null && error.StatusCode == System.Net.HttpStatusCode.NotFound,
                error?.Message ?? "<no error>");
            Check("non-transient: 404 is not retried", server.RequestsToIntrinsics == 1, $"requests={server.RequestsToIntrinsics}");
            Check("non-transient: status Error", client.State == CameraBridgeConnectionState.Error && client.Status.Retries == 0);
        }

        private static void RequestTimeout_RetriedThenRecovers()
        {
            using var server = new FakeCameraBridgeServer { FirstRgbDelayMs = 500 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                RequestTimeout = TimeSpan.FromMilliseconds(80),
                MaxRetries = 2,
                RetryBaseDelay = TimeSpan.FromMilliseconds(15)
            });

            var sw = Stopwatch.StartNew();
            byte[] jpeg = Await(client.GetRgbJpegAsync());
            sw.Stop();

            Check("timeout: retry succeeds after first attempt times out", jpeg.SequenceEqual(server.RgbJpeg) && server.RequestsToRgb == 2,
                $"requests={server.RequestsToRgb} elapsed={sw.ElapsedMilliseconds} ms");
            Check("timeout: retry count and connected status recorded",
                client.Status.Retries == 1 && client.State == CameraBridgeConnectionState.Connected && client.Status.LastError == null,
                $"{client.State} retries={client.Status.Retries}");
            Check("timeout: waited at least the request timeout", sw.ElapsedMilliseconds >= 70, $"{sw.ElapsedMilliseconds} ms");
        }

        private static void RequestTimeout_Exhausted_Throws()
        {
            using var server = new FakeCameraBridgeServer { RgbDelayMs = 500 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                RequestTimeout = TimeSpan.FromMilliseconds(60),
                MaxRetries = 1,
                RetryBaseDelay = TimeSpan.FromMilliseconds(10)
            });

            CameraBridgeException? error = null;
            try { Await(client.GetRgbJpegAsync()); }
            catch (CameraBridgeException ex) { error = ex; }

            Check("timeout exhaustion: throws with timeout message",
                error != null && error.Message.Contains("timed out") && error.Message.Contains("2 attempt"),
                error?.Message ?? "<no error>");
            Check("timeout exhaustion: two requests attempted", server.RequestsToRgb == 2, $"requests={server.RequestsToRgb}");
            Check("timeout exhaustion: status Error with timeout message",
                client.State == CameraBridgeConnectionState.Error && (client.Status.LastError ?? "").Contains("timed out"));
        }

        private static void Cancellation_OneShot_StopsPromptly()
        {
            using var server = new FakeCameraBridgeServer { IntrinsicsDelayMs = 3000 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                RequestTimeout = TimeSpan.FromSeconds(5),
                MaxRetries = 3
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
            var sw = Stopwatch.StartNew();
            bool cancelled = false;
            try { Await(client.GetIntrinsicsAsync(cts.Token)); }
            catch (OperationCanceledException) { cancelled = true; }
            sw.Stop();

            Check("cancellation: caller token cancels promptly", cancelled && sw.ElapsedMilliseconds < 1500, $"{sw.ElapsedMilliseconds} ms");
            Check("cancellation: no retry after cancellation", server.RequestsToIntrinsics == 1, $"requests={server.RequestsToIntrinsics}");
            Check("cancellation: status is not Error", client.State != CameraBridgeConnectionState.Error, client.State.ToString());
        }

        // ───────────────────────────── MJPEG stream ─────────────────────────────

        private static List<CameraFrame> TakeFrames(CameraBridgeClient client, int count, TimeSpan timeout)
        {
            var frames = new List<CameraFrame>();
            using var cts = new CancellationTokenSource(timeout);
            IAsyncEnumerator<CameraFrame> enumerator = client.OpenMjpegStreamAsync(cts.Token).GetAsyncEnumerator(cts.Token);
            try
            {
                while (frames.Count < count)
                {
                    if (!enumerator.MoveNextAsync().AsTask().ConfigureAwait(false).GetAwaiter().GetResult()) break;
                    frames.Add(enumerator.Current);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                try { enumerator.DisposeAsync().AsTask().ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
            }
            return frames;
        }

        private static void Stream_YieldsPairedFrames()
        {
            using var server = new FakeCameraBridgeServer { StreamIntervalMs = 5 };
            byte[] f1 = TestImages.Jpeg(60, 64, 48);
            byte[] f2 = TestImages.Jpeg(130, 64, 48);
            byte[] f3 = TestImages.Jpeg(200, 64, 48);
            server.StreamFrames = new List<byte[]> { f1, f2, f3 };
            server.DepthPng = TestImages.DepthPng(new ushort[] { 10, 0, 2000, 30 }, 2, 2);
            server.Start();

            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                StreamReadTimeout = TimeSpan.FromSeconds(2),
                PairDepthOnStream = true,
                DecodeRgbOnStream = true,
                IntrinsicsRefreshInterval = 0
            });

            var sw = Stopwatch.StartNew();
            List<CameraFrame> frames = TakeFrames(client, 3, TimeSpan.FromSeconds(6));
            sw.Stop();

            Check("stream: yields requested number of frames", frames.Count == 3, $"frames={frames.Count} elapsed={sw.ElapsedMilliseconds} ms");
            if (frames.Count == 3)
            {
                Check("stream: sequence and JPEG payloads match pushed frames",
                    frames[0].RgbJpeg.SequenceEqual(f1) && frames[1].RgbJpeg.SequenceEqual(f2) && frames[2].RgbJpeg.SequenceEqual(f3) &&
                    frames.Select(f => f.Sequence).SequenceEqual(new long[] { 1, 2, 3 }),
                    string.Join(",", frames.Select(f => f.Sequence)));
                Check("stream: every frame carries paired depth",
                    frames.All(f => f.Depth != null && f.Depth!.Width == 2 && f.Depth.Height == 2 && f.Depth.Depth[2] == 2000f),
                    frames[0].Depth?.ToString() ?? "<null>");
                Check("stream: every frame carries intrinsics",
                    frames.All(f => f.Intrinsics.Width == 64 && f.Intrinsics.Height == 48 && f.Intrinsics.Fx == 50.0));
                Check("stream: decoded ColorFrame matches frame size",
                    frames.All(f => f.Color != null && f.Color!.Width == 64 && f.Color.Height == 48 && f.Color.Rgb.Length == 64 * 48 * 3));
            }
            Check("stream: intrinsics fetched once with refresh interval 0", server.RequestsToIntrinsics == 1, $"intrinsics={server.RequestsToIntrinsics}");
            Check("stream: one depth PNG fetched per streamed frame", server.RequestsToDepth == 3, $"depth={server.RequestsToDepth}");
            Check("stream: status connected with frame counters",
                client.State == CameraBridgeConnectionState.Connected && client.Status.FramesReceived == 3 &&
                client.Status.LastFrameUtc != null && client.Status.Retries == 0 && server.StreamConnections == 1,
                $"{client.State} frames={client.Status.FramesReceived} retries={client.Status.Retries}");
        }

        private static void Stream_WithoutDepthPairing()
        {
            using var server = new FakeCameraBridgeServer { StreamIntervalMs = 5 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                PairDepthOnStream = false,
                DecodeRgbOnStream = false,
                StreamReadTimeout = TimeSpan.FromSeconds(2)
            });

            List<CameraFrame> frames = TakeFrames(client, 2, TimeSpan.FromSeconds(5));
            Check("stream: RGB-only mode yields frames without depth/color",
                frames.Count == 2 && frames.All(f => f.Depth == null && f.Color == null && f.RgbJpeg.Length > 0),
                $"frames={frames.Count}");
            Check("stream: RGB-only mode makes no depth requests", server.RequestsToDepth == 0, $"depth={server.RequestsToDepth}");
        }

        private static void Stream_DropReconnectsWithBackoff()
        {
            using var server = new FakeCameraBridgeServer
            {
                CloseStreamAfterFrames = 1,
                LoopStreamFrames = true,
                StreamIntervalMs = 5
            };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                MaxStreamReconnects = 5,
                RetryBaseDelay = TimeSpan.FromMilliseconds(10),
                RetryBackoffFactor = 2.0,
                MaxRetryDelay = TimeSpan.FromMilliseconds(30),
                StreamReadTimeout = TimeSpan.FromSeconds(2)
            });
            var states = new List<CameraBridgeConnectionState>();
            client.StatusChanged += s => { lock (states) states.Add(s.State); };

            var sw = Stopwatch.StartNew();
            List<CameraFrame> frames = TakeFrames(client, 3, TimeSpan.FromSeconds(8));
            sw.Stop();

            Check("stream reconnect: consecutive drops still deliver 3 frames",
                frames.Count == 3 && frames.Select(f => f.Sequence).SequenceEqual(new long[] { 1, 2, 3 }),
                $"frames={frames.Count} seq={string.Join(",", frames.Select(f => f.Sequence))}");
            Check("stream reconnect: server accepted multiple stream connections", server.StreamConnections >= 3, $"connections={server.StreamConnections}");
            Check("stream reconnect: backoff retries counted and status recovered",
                client.Status.Retries >= 2 && client.State == CameraBridgeConnectionState.Connected && client.Status.LastError == null,
                $"{client.State} retries={client.Status.Retries}");
            Check("stream reconnect: backoff delays took time", sw.ElapsedMilliseconds >= 20, $"{sw.ElapsedMilliseconds} ms");
            lock (states)
            {
                Check("stream reconnect: Reconnecting state observed",
                    states.Contains(CameraBridgeConnectionState.Reconnecting) && states.Contains(CameraBridgeConnectionState.Connected),
                    string.Join(",", states));
            }
        }

        private static void Stream_ExhaustsReconnects_EndsInError()
        {
            using var server = new FakeCameraBridgeServer { StreamErrorStatus = 500 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                MaxStreamReconnects = 1,
                RetryBaseDelay = TimeSpan.FromMilliseconds(10),
                MaxRetryDelay = TimeSpan.FromMilliseconds(20),
                StreamReadTimeout = TimeSpan.FromSeconds(1)
            });

            List<CameraFrame> frames = TakeFrames(client, 1, TimeSpan.FromSeconds(6));

            Check("stream exhaustion: yields no frames", frames.Count == 0, $"frames={frames.Count}");
            Check("stream exhaustion: initial attempt + one reconnect", server.StreamRequests == 2, $"requests={server.StreamRequests}");
            Check("stream exhaustion: status Error with last HTTP error",
                client.State == CameraBridgeConnectionState.Error && (client.Status.LastError ?? "").Contains("500") && client.Status.Retries == 1,
                $"{client.State} retries={client.Status.Retries} error={client.Status.LastError}");
        }

        private static void Stream_StallTriggersReconnect()
        {
            using var server = new FakeCameraBridgeServer
            {
                StallAfterFrames = 1,
                StreamIntervalMs = 5
            };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                StreamReadTimeout = TimeSpan.FromMilliseconds(120),
                MaxStreamReconnects = 2,
                RetryBaseDelay = TimeSpan.FromMilliseconds(25),
                MaxRetryDelay = TimeSpan.FromMilliseconds(50)
            });

            var frames = new List<CameraFrame>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            IAsyncEnumerator<CameraFrame>? enumerator = null;
            var sw = Stopwatch.StartNew();
            try
            {
                enumerator = client.OpenMjpegStreamAsync(cts.Token).GetAsyncEnumerator(cts.Token);
                if (enumerator.MoveNextAsync().AsTask().ConfigureAwait(false).GetAwaiter().GetResult())
                    frames.Add(enumerator.Current);
                server.StallAfterFrames = -1; // second connection streams normally
                while (frames.Count < 2 && enumerator.MoveNextAsync().AsTask().ConfigureAwait(false).GetAwaiter().GetResult())
                    frames.Add(enumerator.Current);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (enumerator != null)
                {
                    try { enumerator.DisposeAsync().AsTask().ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
                }
            }
            sw.Stop();

            Check("stream stall: stalled connection times out and reconnects",
                frames.Count == 2 && server.StreamConnections == 2,
                $"frames={frames.Count} connections={server.StreamConnections} elapsed={sw.ElapsedMilliseconds} ms");
            Check("stream stall: waited for the read timeout before reconnecting", sw.ElapsedMilliseconds >= 110, $"{sw.ElapsedMilliseconds} ms");
            Check("stream stall: status recovered to Connected with retries recorded",
                client.State == CameraBridgeConnectionState.Connected && client.Status.Retries >= 1,
                $"{client.State} retries={client.Status.Retries}");
        }

        private static void Stream_HeaderTimeout_Reconnects()
        {
            using var server = new FakeCameraBridgeServer { StreamHeaderDelayMs = 500 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                RequestTimeout = TimeSpan.FromMilliseconds(70),
                StreamReadTimeout = TimeSpan.FromSeconds(1),
                MaxStreamReconnects = 1,
                RetryBaseDelay = TimeSpan.FromMilliseconds(10),
                MaxRetryDelay = TimeSpan.FromMilliseconds(20)
            });

            var sw = Stopwatch.StartNew();
            List<CameraFrame> frames = TakeFrames(client, 1, TimeSpan.FromSeconds(5));
            sw.Stop();

            Check("stream header timeout: no frames and two attempts",
                frames.Count == 0 && server.StreamRequests == 2, $"frames={frames.Count} requests={server.StreamRequests}");
            Check("stream header timeout: status Error with timeout message and retry counted",
                client.State == CameraBridgeConnectionState.Error && (client.Status.LastError ?? "").Contains("timed out") &&
                client.Status.Retries == 1, $"{client.State} retries={client.Status.Retries} error={client.Status.LastError}");
            Check("stream header timeout: wait bounded by two header timeouts + backoff",
                sw.ElapsedMilliseconds >= 140 && sw.ElapsedMilliseconds < 4000, $"{sw.ElapsedMilliseconds} ms");
        }

        private static void Stream_ReconnectsAfterServerRestart()
        {
            using var server = new FakeCameraBridgeServer { StreamIntervalMs = 5 };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                StreamReadTimeout = TimeSpan.FromMilliseconds(500),
                MaxStreamReconnects = 20,
                RetryBaseDelay = TimeSpan.FromMilliseconds(20),
                RetryBackoffFactor = 1.0,
                MaxRetryDelay = TimeSpan.FromMilliseconds(20)
            });
            var states = new List<CameraBridgeConnectionState>();
            client.StatusChanged += s => { lock (states) states.Add(s.State); };

            var received = new List<CameraFrame>();
            using var cts = new CancellationTokenSource();
            Exception? consumerError = null;
            Task consumer = Task.Run(async () =>
            {
                try
                {
                    await foreach (CameraFrame frame in client.OpenMjpegStreamAsync(cts.Token))
                    {
                        lock (received) received.Add(frame);
                    }
                }
                catch (Exception ex)
                {
                    consumerError = ex;
                }
            });

            bool gotFirst = TestWait.Until(() => { lock (received) return received.Count >= 1; }, 5000);
            server.Stop();
            Thread.Sleep(150); // stream drops, reconnect attempts fail while the server is down
            server.Start();
            bool gotAfterRestart = TestWait.Until(() => { lock (received) return received.Count >= 2; }, 8000);
            TestWait.Until(() => client.State == CameraBridgeConnectionState.Connected, 3000);
            cts.Cancel();
            bool finished = consumer.Wait(4000);

            int count;
            lock (received) count = received.Count;
            Check("restart: first frame received before the outage", gotFirst);
            Check("restart: stream reconnects after the server restarts", gotAfterRestart && count >= 2, $"frames={count}");
            Check("restart: consumer ends cleanly on cancellation", finished && consumerError == null, consumerError?.Message ?? "");
            Check("restart: server accepted a second stream connection", server.StreamConnections >= 2, $"connections={server.StreamConnections}");
            Check("restart: retries counted and status Connected after recovery",
                client.Status.Retries >= 1 && client.State == CameraBridgeConnectionState.Connected &&
                client.Status.FramesReceived == count && client.Status.LastError == null,
                $"{client.State} retries={client.Status.Retries} frames={client.Status.FramesReceived}");
            lock (states)
            {
                Check("restart: Reconnecting state observed during outage",
                    states.Contains(CameraBridgeConnectionState.Reconnecting) && states.Contains(CameraBridgeConnectionState.Connected),
                    string.Join(",", states));
            }
        }

        private static void Stream_CancellationStopsPromptly()
        {
            using var server = new FakeCameraBridgeServer { StreamHeadersOnly = true };
            server.Start();
            using var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                StreamReadTimeout = TimeSpan.FromSeconds(10)
            });

            var sw = Stopwatch.StartNew();
            List<CameraFrame> frames = TakeFrames(client, 1, TimeSpan.FromMilliseconds(150));
            sw.Stop();

            Check("stream cancellation: cancelling a stalled stream returns promptly",
                frames.Count == 0 && sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
            Check("stream cancellation: client is not left in Error", client.State != CameraBridgeConnectionState.Error, client.State.ToString());
        }

        private static void Dispose_CancelsAndRejectsFurtherCalls()
        {
            using var server = new FakeCameraBridgeServer { StreamIntervalMs = 5 };
            server.Start();
            var client = new CameraBridgeClient(new CameraBridgeOptions
            {
                BaseUrl = server.BaseUrl,
                StreamReadTimeout = TimeSpan.FromSeconds(5)
            });

            int received = 0;
            Exception? error = null;
            Task consumer = Task.Run(async () =>
            {
                try
                {
                    await foreach (CameraFrame _ in client.OpenMjpegStreamAsync())
                        Interlocked.Increment(ref received);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });

            bool gotFrame = TestWait.Until(() => Volatile.Read(ref received) >= 1, 4000);
            client.Dispose();
            bool ended = consumer.Wait(4000);

            Check("dispose: active stream consumer observed a frame", gotFrame, $"received={received}");
            Check("dispose: active stream ends cleanly on dispose", ended && error == null, error?.Message ?? "");
            Check("dispose: status becomes Disconnected", client.State == CameraBridgeConnectionState.Disconnected, client.State.ToString());

            bool rejected = false;
            try { Await(client.GetIntrinsicsAsync()); }
            catch (ObjectDisposedException) { rejected = true; }
            Check("dispose: further calls throw ObjectDisposedException", rejected);

            bool secondDisposeOk = true;
            try { client.Dispose(); } catch { secondDisposeOk = false; }
            Check("dispose: idempotent", secondDisposeOk);
        }
    }
}
