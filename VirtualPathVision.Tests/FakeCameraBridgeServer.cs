using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// In-process fake CameraBridge HTTP server for headless tests. Serves <c>/cam1</c> (MJPEG),
    /// <c>/cam1/depth</c> (16-bit PNG), <c>/cam1/rgb</c> (JPEG) and <c>/cam1/intrinsics</c> (JSON)
    /// with fault-injection knobs (transient failures, delays, stream errors, abrupt closes, stalls).
    /// Uses a raw <see cref="TcpListener"/> on 127.0.0.1 (ephemeral port) instead of HttpListener,
    /// because Windows rejects loopback HttpListener prefixes without an URL ACL for non-admin users.
    /// </summary>
    internal sealed class FakeCameraBridgeServer : IDisposable
    {
        private readonly object _gate = new();
        private TcpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private readonly List<TcpClient> _clients = new();
        private bool _disposed;
        private int _firstRgbDelayUsed;

        public int Port { get; private set; }
        public string BaseUrl => $"http://127.0.0.1:{Port}";

        public byte[] IntrinsicsJson { get; set; } = Encoding.UTF8.GetBytes(TestImages.IntrinsicsJson(64, 48, 50.0, 50.0, 32.0, 24.0));
        public byte[] DepthPng { get; set; } = TestImages.DepthPng(new ushort[] { 0, 500, 1200, 65535 }, 2, 2);
        public byte[] RgbJpeg { get; set; } = TestImages.Jpeg(120, 64, 48);

        /// <summary>Optional per-request RGB responses (cycled); when empty <see cref="RgbJpeg"/> is served.</summary>
        public List<byte[]> RgbSequence { get; set; } = new();
        public List<byte[]> StreamFrames { get; set; } = new();
        public int StreamIntervalMs { get; set; } = 15;
        public bool LoopStreamFrames { get; set; } = true;

        /// <summary>&gt; 0: close the TCP connection after this many frames on each stream request.</summary>
        public int CloseStreamAfterFrames { get; set; }

        /// <summary>&gt;= 0: after sending N frames hang without sending more (stall) on each stream request.</summary>
        public int StallAfterFrames { get; set; } = -1;

        /// <summary>Non-zero: <c>/cam1</c> answers with this HTTP status instead of streaming.</summary>
        public int StreamErrorStatus { get; set; }

        /// <summary>Send stream response headers and then stall without any frame.</summary>
        public bool StreamHeadersOnly { get; set; }

        /// <summary>Delay before sending stream response headers (tests the header timeout).</summary>
        public int StreamHeaderDelayMs { get; set; }

        public int IntrinsicsFailuresRemaining;
        public int DepthFailuresRemaining;
        public int RgbFailuresRemaining;
        public int IntrinsicsStatusOverride { get; set; }
        public int IntrinsicsDelayMs { get; set; }
        public int RgbDelayMs { get; set; }
        public int FirstRgbDelayMs { get; set; }

        public int RequestsToIntrinsics;
        public int RequestsToDepth;
        public int RequestsToRgb;
        public int StreamRequests;
        public int StreamConnections;

        public FakeCameraBridgeServer()
        {
            StreamFrames.Add(TestImages.Jpeg(100, 64, 48));
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(FakeCameraBridgeServer));
                if (_listener != null) return;
                var listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _listener = listener;
                _cts = new CancellationTokenSource();
                CancellationToken ct = _cts.Token;
                _acceptTask = Task.Run(() => AcceptLoopAsync(listener, ct), ct);
            }
        }

        public void Stop()
        {
            TcpListener? listener;
            CancellationTokenSource? cts;
            Task? acceptTask;
            lock (_gate)
            {
                listener = _listener;
                cts = _cts;
                acceptTask = _acceptTask;
                _listener = null;
                _cts = null;
                _acceptTask = null;
            }
            if (listener == null) return;

            try { cts!.Cancel(); } catch { }
            try { listener.Stop(); } catch { }

            List<TcpClient> clients;
            lock (_gate)
            {
                clients = new List<TcpClient>(_clients);
                _clients.Clear();
            }
            foreach (TcpClient client in clients)
            {
                try { client.Close(); } catch { }
            }
            try { acceptTask?.Wait(1000); } catch { }
            try { cts!.Dispose(); } catch { }
        }

        public void Restart()
        {
            Stop();
            Start();
        }

        public void ResetRequestCounters()
        {
            Interlocked.Exchange(ref RequestsToIntrinsics, 0);
            Interlocked.Exchange(ref RequestsToDepth, 0);
            Interlocked.Exchange(ref RequestsToRgb, 0);
            Interlocked.Exchange(ref StreamRequests, 0);
            Interlocked.Exchange(ref StreamConnections, 0);
            Interlocked.Exchange(ref _firstRgbDelayUsed, 0);
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _disposed = true;
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }

                lock (_gate) _clients.Add(client);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                client.NoDelay = true;
                using NetworkStream stream = client.GetStream();
                string? head = await ReadHeaderAsync(stream, ct).ConfigureAwait(false);
                if (head == null) return;

                string requestLine = head.Split("\r\n")[0];
                string[] parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return;
                string path = parts[1];
                int query = path.IndexOf('?');
                if (query >= 0) path = path[..query];
                path = path.TrimEnd('/');

                if (path.Equals("/cam1/intrinsics", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref RequestsToIntrinsics);
                    if (IntrinsicsDelayMs > 0) await Task.Delay(IntrinsicsDelayMs, ct).ConfigureAwait(false);
                    if (IntrinsicsStatusOverride != 0)
                    {
                        await WriteStatusAsync(stream, IntrinsicsStatusOverride, "override", ct).ConfigureAwait(false);
                        return;
                    }
                    if (TakeFailure(ref IntrinsicsFailuresRemaining))
                    {
                        await WriteStatusAsync(stream, 503, "intrinsics unavailable", ct).ConfigureAwait(false);
                        return;
                    }
                    await WriteResponseAsync(stream, 200, "OK", "application/json", IntrinsicsJson, ct).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/cam1/depth", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref RequestsToDepth);
                    if (TakeFailure(ref DepthFailuresRemaining))
                    {
                        await WriteStatusAsync(stream, 503, "depth unavailable", ct).ConfigureAwait(false);
                        return;
                    }
                    await WriteResponseAsync(stream, 200, "OK", "image/png", DepthPng, ct).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/cam1/rgb", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref RequestsToRgb);
                    int firstUsed = Interlocked.Exchange(ref _firstRgbDelayUsed, 1);
                    int delay = firstUsed == 0 && FirstRgbDelayMs > 0 ? FirstRgbDelayMs : RgbDelayMs;
                    if (delay > 0) await Task.Delay(delay, ct).ConfigureAwait(false);
                    if (TakeFailure(ref RgbFailuresRemaining))
                    {
                        await WriteStatusAsync(stream, 503, "rgb unavailable", ct).ConfigureAwait(false);
                        return;
                    }
                    byte[] rgb = RgbJpeg;
                    if (RgbSequence.Count > 0)
                    {
                        int index = Math.Max(0, Volatile.Read(ref RequestsToRgb) - 1) % RgbSequence.Count;
                        rgb = RgbSequence[index];
                    }
                    await WriteResponseAsync(stream, 200, "OK", "image/jpeg", rgb, ct).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/cam1", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref StreamRequests);
                    if (StreamHeaderDelayMs > 0) await Task.Delay(StreamHeaderDelayMs, ct).ConfigureAwait(false);
                    if (StreamErrorStatus != 0)
                    {
                        await WriteStatusAsync(stream, StreamErrorStatus, "stream unavailable", ct).ConfigureAwait(false);
                        return;
                    }
                    Interlocked.Increment(ref StreamConnections);
                    await StreamMjpegAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                await WriteStatusAsync(stream, 404, "not found", ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private async Task StreamMjpegAsync(NetworkStream stream, CancellationToken ct)
        {
            byte[] headers = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: multipart/x-mixed-replace; boundary=vpframe\r\n" +
                "Cache-Control: no-cache, no-store, must-revalidate\r\n" +
                "Pragma: no-cache\r\n" +
                "Connection: close\r\n\r\n");
            await stream.WriteAsync(headers, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            if (StreamHeadersOnly)
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return;
            }

            List<byte[]> frames = StreamFrames.Count > 0 ? StreamFrames : new List<byte[]> { RgbJpeg };
            // Fault-injection knobs are sampled per connection: changing them affects reconnects only.
            int stallAfterFrames = StallAfterFrames;
            int closeAfterFrames = CloseStreamAfterFrames;
            int sent = 0;
            int index = 0;
            while (!ct.IsCancellationRequested)
            {
                if (stallAfterFrames >= 0 && sent >= stallAfterFrames)
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                    return;
                }

                byte[] jpeg = frames[index % frames.Count];
                index++;
                sent++;

                byte[] header = Encoding.ASCII.GetBytes(
                    $"--vpframe\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length}\r\n\r\n");
                await stream.WriteAsync(header, ct).ConfigureAwait(false);
                await stream.WriteAsync(jpeg, ct).ConfigureAwait(false);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);

                if (closeAfterFrames > 0 && sent >= closeAfterFrames) return;
                if (!LoopStreamFrames && index >= frames.Count) return;
                if (StreamIntervalMs > 0) await Task.Delay(StreamIntervalMs, ct).ConfigureAwait(false);
            }
        }

        private static bool TakeFailure(ref int remaining)
        {
            while (true)
            {
                int value = Volatile.Read(ref remaining);
                if (value <= 0) return false;
                if (Interlocked.CompareExchange(ref remaining, value - 1, value) == value) return true;
            }
        }

        private static async Task<string?> ReadHeaderAsync(NetworkStream stream, CancellationToken ct)
        {
            var sb = new StringBuilder();
            var buffer = new byte[1];
            while (sb.Length < 16 * 1024)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false);
                if (read <= 0) return null;
                sb.Append((char)buffer[0]);
                if (sb.Length >= 4 && sb[^4] == '\r' && sb[^3] == '\n' && sb[^2] == '\r' && sb[^1] == '\n')
                    return sb.ToString(0, sb.Length - 4);
            }
            return null;
        }

        private static Task WriteStatusAsync(NetworkStream stream, int status, string message, CancellationToken ct)
            => WriteResponseAsync(stream, status, status == 404 ? "Not Found" : "Error", "text/plain; charset=utf-8",
                Encoding.UTF8.GetBytes(message), ct);

        private static async Task WriteResponseAsync(
            NetworkStream stream, int status, string reason, string contentType, byte[] body, CancellationToken ct)
        {
            byte[] head = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status} {reason}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n");
            await stream.WriteAsync(head, ct).ConfigureAwait(false);
            if (body.Length > 0) await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Image/JSON fixtures for CameraBridge, feasibility and multi-camera tests.</summary>
    internal static class TestImages
    {
        public static byte[] Jpeg(byte gray, int width, int height)
        {
            using var mat = new Mat(height, width, MatType.CV_8UC3, Scalar.All(gray));
            Cv2.ImEncode(".jpg", mat, out byte[] bytes);
            return bytes;
        }

        public static byte[] JpegGray(byte gray, int width, int height)
        {
            using var grayMat = new Mat(height, width, MatType.CV_8UC1, Scalar.All(gray));
            using var bgr = new Mat();
            Cv2.CvtColor(grayMat, bgr, ColorConversionCodes.GRAY2BGR);
            Cv2.ImEncode(".jpg", bgr, out byte[] bytes);
            return bytes;
        }

        public static byte[] JpegFromGrayMat(Mat gray)
        {
            using var bgr = new Mat();
            Cv2.CvtColor(gray, bgr, ColorConversionCodes.GRAY2BGR);
            Cv2.ImEncode(".jpg", bgr, out byte[] bytes);
            return bytes;
        }

        public static byte[] DepthPng(ushort[] millimetres, int width, int height)
        {
            if (millimetres.Length != width * height) throw new ArgumentException("depth length mismatch");
            using var mat = new Mat(height, width, MatType.CV_16UC1);
            mat.SetArray(millimetres);
            Cv2.ImEncode(".png", mat, out byte[] bytes);
            return bytes;
        }

        public static byte[] GrayPng(byte gray, int width, int height, Action<Mat>? draw = null)
        {
            using var mat = new Mat(height, width, MatType.CV_8UC1, Scalar.All(gray));
            draw?.Invoke(mat);
            Cv2.ImEncode(".png", mat, out byte[] bytes);
            return bytes;
        }

        private static string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        public static string IntrinsicsJson(
            int width = 1280, int height = 720,
            double fx = 869.12, double fy = 869.12, double cx = 640.0, double cy = 360.0,
            bool includeOptionalFields = false)
        {
            string optional = includeOptionalFields
                ? ",\"model\":\"virtual-cam-12mm-1/2.8in\",\"focalLengthMm\":12,\"workingDistanceMm\":800"
                : string.Empty;
            return $"{{\"width\":{width},\"height\":{height},\"fx\":{N(fx)},\"fy\":{N(fy)},\"cx\":{N(cx)},\"cy\":{N(cy)}," +
                   "\"near\":0.1,\"far\":1000.0,\"depthUnit\":\"mm\",\"depthScale\":1.0," +
                   "\"camera\":{\"position\":[0.0,2.2,-6.2],\"front\":[0.0,-0.33,0.94],\"right\":[1.0,0.0,0.0],\"up\":[0.0,0.94,0.33]}" +
                   optional + "}";
        }
    }

    /// <summary>Polling helper for asynchronous manager/stream tests.</summary>
    internal static class TestWait
    {
        public static bool Until(Func<bool> condition, int timeoutMs = 5000, int pollMs = 10)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try { if (condition()) return true; } catch { /* keep polling */ }
                Thread.Sleep(pollMs);
            }
            try { return condition(); } catch { return false; }
        }
    }
}
