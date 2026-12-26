using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.Vision3D;

namespace VirtualPathVision.CameraBridge;

/// <summary>
/// Live source adapter for Virtual-Path-Core's CameraBridge HTTP API:
/// <list type="bullet">
/// <item><c>GET /cam1/intrinsics</c> — pinhole intrinsics JSON</item>
/// <item><c>GET /cam1/depth</c> — 16-bit greyscale PNG, millimetres</item>
/// <item><c>GET /cam1/rgb</c> — aligned JPEG colour frame</item>
/// <item><c>GET /cam1</c> — continuous <c>multipart/x-mixed-replace</c> MJPEG stream</item>
/// </list>
/// One-shot calls retry transient failures with exponential backoff; the MJPEG stream reconnects
/// on drops/stalls and pairs every RGB frame with a fresh depth PNG and cached intrinsics to yield
/// a <see cref="CameraFrame"/>. <see cref="Status"/> tracks Connected / Reconnecting / Error,
/// the last frame time and retry counters. Thread-safe for concurrent calls; dispose cancels
/// in-flight work.
/// </summary>
public sealed class CameraBridgeClient : IDisposable, IAsyncDisposable
{
    private readonly CameraBridgeOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly CameraBridgeHttpTransport? _rawTransport;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly object _statusGate = new();
    private CameraBridgeStatus _status = CameraBridgeStatus.Initial;
    private long _sequence;
    private int _disposed;

    public string CameraId { get; }

    /// <summary>Normalized bridge base URL (no trailing slash, no camera path segment).</summary>
    public string BaseUrl { get; }

    public CameraBridgeStatus Status
    {
        get { lock (_statusGate) return _status; }
    }

    public CameraBridgeConnectionState State => Status.State;

    /// <summary>Raised outside the internal lock whenever the immutable status snapshot changes.</summary>
    public event Action<CameraBridgeStatus>? StatusChanged;

    public CameraBridgeClient(CameraBridgeOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ValidateOptions(_options);

        (BaseUrl, CameraId) = Normalize(options.BaseUrl, options.CameraId);

        if (httpClient != null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttp = true;
        }

        // One-shot GETs on plain http use the raw transport: it tolerates Core's hand-rolled
        // MjpegServer, which closes the socket with the request headers still unread (a TCP RST on
        // Windows that truncates HttpClient responses). Injected HttpClients and https keep using
        // HttpClient. The MJPEG stream always uses HttpClient.
        _rawTransport = _ownsHttp && new Uri(BaseUrl).Scheme == Uri.UriSchemeHttp
            ? new CameraBridgeHttpTransport()
            : null;
    }

    /// <summary>Convenience constructor for a bridge base URL with default options.</summary>
    public CameraBridgeClient(string baseUrl, string cameraId = "cam1")
        : this(new CameraBridgeOptions { BaseUrl = baseUrl, CameraId = cameraId })
    {
    }

    // ───────────────────────────── one-shot endpoints ─────────────────────────────

    /// <summary>Fetches and validates <c>/cam1/intrinsics</c>.</summary>
    public Task<CameraBridgeIntrinsics> GetIntrinsicsAsync(CancellationToken cancellationToken = default)
        => ExecuteWithRetryAsync("intrinsics", async token =>
        {
            byte[] payload = await GetBytesAsync(Url("/intrinsics"), "intrinsics", token).ConfigureAwait(false);
            try
            {
                return CameraBridgeIntrinsics.Parse(Encoding.UTF8.GetString(payload));
            }
            catch (CameraBridgeException ex) when (!ex.IsTransient)
            {
                // A bridge that has just bound its port can still answer with an empty / not-yet-populated
                // intrinsics document until its first frame is rendered; retry instead of failing fast.
                throw new CameraBridgeException(ex.Message, transient: true, ex.StatusCode, ex);
            }
        }, cancellationToken);

    /// <summary>Fetches the raw 16-bit greyscale depth PNG bytes from <c>/cam1/depth</c>.</summary>
    public Task<byte[]> GetDepthPngAsync(CancellationToken cancellationToken = default)
        => ExecuteWithRetryAsync("depth",
            token => GetBytesAsync(Url("/depth"), "depth", token), cancellationToken);

    /// <summary>Fetches <c>/cam1/depth</c> and decodes the 16-bit PNG into millimetre depth values.</summary>
    public async Task<DepthFrame> GetDepthAsync(CancellationToken cancellationToken = default)
    {
        byte[] png = await GetDepthPngAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return CameraBridgeImageCodec.DecodeDepthPng(png);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            var error = new CameraBridgeException("Invalid depth PNG from CameraBridge: " + ex.Message, false, null, ex);
            SetError(error.Message);
            throw error;
        }
    }

    /// <summary>Fetches the raw JPEG bytes from <c>/cam1/rgb</c>.</summary>
    public Task<byte[]> GetRgbJpegAsync(CancellationToken cancellationToken = default)
        => ExecuteWithRetryAsync("rgb",
            token => GetBytesAsync(Url("/rgb"), "rgb", token), cancellationToken);

    /// <summary>Fetches and decodes <c>/cam1/rgb</c> into an RGB <see cref="ColorFrame"/>.</summary>
    public async Task<ColorFrame> GetRgbAsync(CancellationToken cancellationToken = default)
    {
        byte[] jpeg = await GetRgbJpegAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return CameraBridgeImageCodec.DecodeColor(jpeg);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            var error = new CameraBridgeException("Invalid RGB image from CameraBridge: " + ex.Message, false, null, ex);
            SetError(error.Message);
            throw error;
        }
    }

    /// <summary>
    /// Captures one paired frame: intrinsics, depth (16-bit PNG → mm) and optionally RGB.
    /// The bridge serves <c>/rgb</c> and <c>/depth</c> from the same rendered frame, so the
    /// sequential requests are geometrically aligned.
    /// </summary>
    public async Task<CameraFrame> CaptureFrameAsync(
        bool includeRgb = true,
        bool decodeRgb = true,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        CameraBridgeIntrinsics intrinsics = await GetIntrinsicsAsync(cancellationToken).ConfigureAwait(false);
        DepthFrame depth = await GetDepthAsync(cancellationToken).ConfigureAwait(false);

        byte[] rgbJpeg = Array.Empty<byte>();
        ColorFrame? color = null;
        if (includeRgb)
        {
            rgbJpeg = await GetRgbJpegAsync(cancellationToken).ConfigureAwait(false);
            if (decodeRgb)
            {
                try
                {
                    color = CameraBridgeImageCodec.DecodeColor(rgbJpeg);
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
                {
                    var error = new CameraBridgeException("Invalid RGB JPEG from CameraBridge: " + ex.Message, false, null, ex);
                    SetError(error.Message);
                    throw error;
                }
            }
        }

        var frame = new CameraFrame(
            CameraId,
            Interlocked.Increment(ref _sequence),
            DateTimeOffset.UtcNow,
            rgbJpeg,
            depth,
            intrinsics,
            color);
        RecordFrame();
        return frame;
    }

    // ───────────────────────────── MJPEG stream ─────────────────────────────

    /// <summary>
    /// Opens <c>GET /cam1</c> and yields paired frames from the MJPEG multipart stream. Drops,
    /// stalls and retryable HTTP errors trigger reconnect with exponential backoff up to
    /// <see cref="CameraBridgeOptions.MaxStreamReconnects"/> consecutive failures (then the
    /// status becomes <see cref="CameraBridgeConnectionState.Error"/> and the sequence ends).
    /// Cancellation stops promptly; cancellation of a single enumeration does not dispose the client.
    /// </summary>
    public async IAsyncEnumerable<CameraFrame> OpenMjpegStreamAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeCts.Token);

        int consecutiveFailures = 0;
        long sequence = 0;

        while (!lifetime.IsCancellationRequested)
        {
            string? failure = null;
            bool transient = true;
            bool cancelled = false;
            IAsyncEnumerator<CameraFrame>? enumerator = null;

            try
            {
                enumerator = StreamAttemptAsync(lifetime.Token).GetAsyncEnumerator(lifetime.Token);
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        failure = ex.Message;
                        transient = IsTransient(ex);
                        break;
                    }

                    if (!moved)
                    {
                        failure = "MJPEG stream ended";
                        break;
                    }

                    consecutiveFailures = 0;
                    sequence++;
                    RecordFrame();
                    yield return enumerator.Current with { Sequence = sequence };
                }
            }
            finally
            {
                if (enumerator != null)
                    await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            if (cancelled || lifetime.IsCancellationRequested)
                yield break;

            consecutiveFailures++;
            if (!transient || consecutiveFailures > _options.MaxStreamReconnects)
            {
                SetError(failure ?? "MJPEG stream failed");
                yield break;
            }

            SetReconnecting(failure ?? "MJPEG stream ended");
            try
            {
                await DelayBackoffAsync(consecutiveFailures, lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    private async IAsyncEnumerable<CameraFrame> StreamAttemptAsync([EnumeratorCancellation] CancellationToken ct)
    {
        string url = Url("");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "multipart/x-mixed-replace, image/jpeg");

        // Waiting for response headers is bounded by RequestTimeout; body reads use StreamReadTimeout.
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(_options.RequestTimeout);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CameraBridgeException(
                $"GET {url} timed out after {_options.RequestTimeout.TotalMilliseconds:F0} ms waiting for stream headers.",
                true);
        }
        catch (HttpRequestException ex)
        {
            throw new CameraBridgeException($"GET {url} failed: {ex.Message}", true, ex.StatusCode, ex);
        }

        using HttpResponseMessage ownedResponse = response;

        if (!response.IsSuccessStatusCode)
        {
            HttpStatusCode status = response.StatusCode;
            throw new CameraBridgeException(
                $"GET {url} returned HTTP {(int)status} {status}.", IsTransientStatus(status), status);
        }

        string? boundary = MjpegMultipartReader.ParseBoundary(response.Content.Headers.ContentType?.ToString());
        if (string.IsNullOrWhiteSpace(boundary))
            throw new CameraBridgeException("MJPEG response is missing a multipart boundary.", transient: false);

        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        MarkConnected();

        CameraBridgeIntrinsics? intrinsics = null;
        int intrinsicsAge = int.MaxValue;

        await foreach (byte[] jpeg in MjpegMultipartReader
                           .ReadFramesAsync(stream, boundary, _options.StreamReadTimeout, ct)
                           .ConfigureAwait(false))
        {
            if (intrinsics == null ||
                (_options.IntrinsicsRefreshInterval > 0 && intrinsicsAge >= _options.IntrinsicsRefreshInterval))
            {
                intrinsics = await GetIntrinsicsAsync(ct).ConfigureAwait(false);
                intrinsicsAge = 0;
            }
            intrinsicsAge++;

            DepthFrame? depth = null;
            if (_options.PairDepthOnStream)
                depth = await GetDepthAsync(ct).ConfigureAwait(false);

            ColorFrame? color = null;
            if (_options.DecodeRgbOnStream)
            {
                try
                {
                    color = CameraBridgeImageCodec.DecodeColor(jpeg);
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
                {
                    throw new CameraBridgeException("Invalid MJPEG frame: " + ex.Message, false, null, ex);
                }
            }

            yield return new CameraFrame(CameraId, 0, DateTimeOffset.UtcNow, jpeg, depth, intrinsics, color);
        }
    }

    // ───────────────────────────── transport / retry ─────────────────────────────

    private string Url(string suffix) => $"{BaseUrl}/{CameraId}{suffix}";

    private async Task<byte[]> GetBytesAsync(string url, string operation, CancellationToken ct)
    {
        ThrowIfDisposed();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
        timeoutCts.CancelAfter(_options.RequestTimeout);

        if (_rawTransport != null && _rawTransport.PrefersRequestLineOnly)
            return await GetBytesRawAsync(url, operation, timeoutCts.Token, ct).ConfigureAwait(false);

        try
        {
            return await GetBytesHttpAsync(url, operation, timeoutCts.Token, ct).ConfigureAwait(false);
        }
        catch (CameraBridgeException ex) when (_rawTransport != null && IsTruncatedHttpResponse(ex))
        {
            // Virtual-Path-Core's hand-rolled MjpegServer reads only the first request line and sends
            // the response while the rest of the HTTP request headers are still unread; closing the
            // socket then emits a TCP RST on Windows that truncates HttpClient responses. Retry the
            // same GET with bare request-line framing and remember the preference for later calls.
            // Standard HTTP servers never hit this path: their HttpClient responses are complete.
            try
            {
                byte[] body = await GetBytesRawAsync(url, operation, timeoutCts.Token, ct).ConfigureAwait(false);
                _rawTransport!.PrefersRequestLineOnly = true;
                return body;
            }
            catch (CameraBridgeException)
            {
                throw ex; // keep the original HttpClient failure; the retry loop decides what happens next
            }
        }
    }

    /// <summary>
    /// True when an HttpClient GET failed after the response started (reset / truncated body) rather
    /// than while connecting — the signature of an early socket close with unread request headers.
    /// </summary>
    private static bool IsTruncatedHttpResponse(CameraBridgeException error)
        => error.IsTransient && error.InnerException is HttpRequestException requestError &&
           requestError.HttpRequestError != HttpRequestError.ConnectionError;

    private async Task<byte[]> GetBytesHttpAsync(string url, string operation, CancellationToken linkedToken, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                HttpStatusCode status = response.StatusCode;
                throw new CameraBridgeException(
                    $"GET {url} returned HTTP {(int)status} {status}.",
                    IsTransientStatus(status), status);
            }

            return await response.Content.ReadAsByteArrayAsync(linkedToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
            throw new OperationCanceledException("CameraBridgeClient was disposed.", ct);
        }
        catch (OperationCanceledException ex)
        {
            throw new CameraBridgeException(
                $"GET {operation} timed out after {_options.RequestTimeout.TotalMilliseconds:F0} ms.", true, null, ex);
        }
        catch (CameraBridgeException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            throw new CameraBridgeException($"GET {operation} failed: {ex.Message}", true, ex.StatusCode, ex);
        }
        catch (IOException ex)
        {
            throw new CameraBridgeException($"GET {operation} failed: {ex.Message}", true, null, ex);
        }
    }

    private async Task<byte[]> GetBytesRawAsync(string url, string operation, CancellationToken linkedToken, CancellationToken ct)
    {
        try
        {
            Uri target = new(url, UriKind.Absolute);
            RawHttpResponse response = await _rawTransport!
                .GetAsync(target.Host, target.Port, target.PathAndQuery, target.Authority, linkedToken)
                .ConfigureAwait(false);
            if (response.StatusCode < 200 || response.StatusCode >= 300)
            {
                HttpStatusCode status = (HttpStatusCode)response.StatusCode;
                throw new CameraBridgeException(
                    $"GET {url} returned HTTP {response.StatusCode} {status}.", IsTransientStatus(status), status);
            }
            return response.Body;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
            throw new OperationCanceledException("CameraBridgeClient was disposed.", ct);
        }
        catch (OperationCanceledException ex)
        {
            throw new CameraBridgeException(
                $"GET {operation} timed out after {_options.RequestTimeout.TotalMilliseconds:F0} ms.", true, null, ex);
        }
        catch (CameraBridgeException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            throw new CameraBridgeException($"GET {operation} failed: {ex.Message}", true, null, ex);
        }
    }

    private async Task<T> ExecuteWithRetryAsync<T>(
        string operation,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        int maxRetries = Math.Max(0, _options.MaxRetries);
        Exception? last = null;

        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            if (attempt == 0)
            {
                if (State == CameraBridgeConnectionState.Disconnected)
                {
                    UpdateStatus(s => s with
                    {
                        State = CameraBridgeConnectionState.Connecting,
                        LastError = null
                    });
                }
            }
            else
            {
                SetReconnecting(last?.Message);
                await DelayBackoffAsync(attempt, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                T result = await action(cancellationToken).ConfigureAwait(false);
                MarkConnected();
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _lifetimeCts.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                last = ex;
                if (attempt == maxRetries)
                    break;
            }
            catch (Exception ex)
            {
                SetError(ex.Message);
                throw;
            }
        }

        string message = last?.Message ?? "unknown error";
        SetError(message);
        throw new CameraBridgeException(
            $"CameraBridge {operation} failed after {maxRetries + 1} attempt(s): {message}",
            transient: false,
            (last as CameraBridgeException)?.StatusCode,
            last);
    }

    private Task DelayBackoffAsync(int retryNumber, CancellationToken ct)
    {
        TimeSpan baseDelay = _options.RetryBaseDelay;
        if (baseDelay <= TimeSpan.Zero) return Task.CompletedTask;

        double factor = Math.Max(1.0, _options.RetryBackoffFactor);
        double milliseconds = baseDelay.TotalMilliseconds * Math.Pow(factor, Math.Max(0, retryNumber - 1));
        double cap = Math.Max(0, _options.MaxRetryDelay.TotalMilliseconds);
        milliseconds = Math.Min(milliseconds, cap);
        if (milliseconds <= 0) return Task.CompletedTask;
        return Task.Delay(TimeSpan.FromMilliseconds(milliseconds), ct);
    }

    private static bool IsTransient(Exception ex)
        => ex is CameraBridgeException cbe
            ? cbe.IsTransient
            : ex is HttpRequestException or IOException or TimeoutException;

    private static bool IsTransientStatus(HttpStatusCode status)
    {
        int code = (int)status;
        return status == HttpStatusCode.RequestTimeout ||
               code == 425 || // Too Early
               code == 429 || // Too Many Requests
               code >= 500;
    }

    // ───────────────────────────── status ─────────────────────────────

    private void UpdateStatus(Func<CameraBridgeStatus, CameraBridgeStatus> mutate)
    {
        CameraBridgeStatus next;
        lock (_statusGate)
        {
            next = mutate(_status);
            if (next == _status) return;
            _status = next;
        }
        try { StatusChanged?.Invoke(next); } catch { /* observer failures must not break capture */ }
    }

    private void MarkConnected()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        UpdateStatus(s => s with
        {
            State = CameraBridgeConnectionState.Connected,
            LastConnectedUtc = s.State == CameraBridgeConnectionState.Connected && s.LastConnectedUtc.HasValue
                ? s.LastConnectedUtc
                : now,
            LastError = null
        });
    }

    private void RecordFrame()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        UpdateStatus(s => s with { FramesReceived = s.FramesReceived + 1, LastFrameUtc = now });
    }

    private void SetReconnecting(string? error)
    {
        UpdateStatus(s => s with
        {
            State = CameraBridgeConnectionState.Reconnecting,
            Retries = s.Retries + 1,
            LastError = error
        });
    }

    private void SetError(string error)
    {
        UpdateStatus(s => s with
        {
            State = CameraBridgeConnectionState.Error,
            LastError = error
        });
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(CameraBridgeClient));
    }

    // ───────────────────────────── validation / disposal ─────────────────────────────

    private static void ValidateOptions(CameraBridgeOptions options)
    {
        if (options.RequestTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "RequestTimeout must be positive.");
        if (options.StreamReadTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "StreamReadTimeout must be positive.");
        if (options.MaxRetries < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxRetries must be >= 0.");
        if (options.MaxStreamReconnects < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxStreamReconnects must be >= 0.");
        if (options.RetryBaseDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "RetryBaseDelay must be >= 0.");
        if (options.MaxRetryDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxRetryDelay must be >= 0.");
        if (options.RetryBackoffFactor < 1.0)
            throw new ArgumentOutOfRangeException(nameof(options), "RetryBackoffFactor must be >= 1.");
    }

    private static (string BaseUrl, string CameraId) Normalize(string? baseUrl, string? cameraId)
    {
        string raw = (baseUrl ?? string.Empty).Trim();
        if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("BaseUrl must be an absolute http:// or https:// URL.", nameof(baseUrl));
        }

        string id = string.IsNullOrWhiteSpace(cameraId) ? "cam1" : cameraId.Trim().Trim('/');
        if (id.Length == 0 || id.Contains('/') || id.Contains('?') || id.Contains('#'))
            throw new ArgumentException("CameraId must be a single URL path segment.", nameof(cameraId));

        string path = uri.AbsolutePath.TrimEnd('/');
        string suffix = "/" + id;
        if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            path = path[..^suffix.Length];

        string normalized = (uri.GetLeftPart(UriPartial.Authority) + path).TrimEnd('/');
        return (normalized, id);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _lifetimeCts.Cancel(); } catch { }
        if (_ownsHttp) _http.Dispose();
        try { _lifetimeCts.Dispose(); } catch { }
        UpdateStatus(s => s with { State = CameraBridgeConnectionState.Disconnected });
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
