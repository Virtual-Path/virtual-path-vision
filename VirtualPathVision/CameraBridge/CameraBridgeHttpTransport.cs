using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.CameraBridge;

/// <summary>Raw HTTP response returned by <see cref="CameraBridgeHttpTransport"/>.</summary>
internal sealed class RawHttpResponse
{
    public int StatusCode { get; init; }
    public byte[] Body { get; init; } = Array.Empty<byte>();
    public bool Complete { get; init; }
    public bool NoResponse { get; init; }
    public string? Failure { get; init; }
}

/// <summary>
/// Minimal HTTP/1.0 GET transport for the CameraBridge one-shot endpoints
/// (<c>/cam1/intrinsics</c>, <c>/cam1/depth</c>, <c>/cam1/rgb</c>).
///
/// <para><b>Why not <see cref="HttpClient"/> for these?</b> Virtual-Path-Core's headless
/// CameraBridge uses a hand-rolled <c>TcpListener</c> server (<c>MjpegServer</c>) that reads only
/// the first request line, writes the response and immediately closes the socket while the rest
/// of the HTTP request headers are still unread. On Windows, closing a socket with unread receive
/// data sends a TCP RST, which can discard the still-buffered response body — .NET's
/// <c>SocketsHttpHandler</c> then fails with "Error while copying content to a stream" on most
/// depth/RGB requests. A request that consists of only <c>GET &lt;path&gt; HTTP/1.0\r\n</c> leaves
/// nothing unread, so the server closes with a clean FIN and the response arrives intact.</para>
///
/// <para><b>Compatibility:</b> a compliant HTTP server (including the in-process fake bridge used
/// by the tests, Kestrel, nginx, …) waits for the end of the request headers, so the transport
/// first sends a regular HTTP/1.0 request with <c>Host</c>/<c>Connection: close</c>. Only when
/// that request returns truncated/incomplete (the early-close signature) does it retry with the
/// bare request line, and it remembers that preference for subsequent calls on the same client.
/// While the preference is active it sends the bare request line first, waiting a short window
/// for the first response byte; a server that stays silent (standard HTTP server) makes the
/// transport fall back to the full request without failing.</para>
/// </summary>
internal sealed class CameraBridgeHttpTransport
{
    private const int MaxHeaderBytes = 64 * 1024;
    private static readonly TimeSpan RequestLineProbeWindow = TimeSpan.FromMilliseconds(400);
    private int _preferRequestLineOnly;

    /// <summary>True once the endpoint has been observed to answer/truncate like Core's request-line-only server.</summary>
    public bool PrefersRequestLineOnly
    {
        get => Volatile.Read(ref _preferRequestLineOnly) != 0;
        set => Volatile.Write(ref _preferRequestLineOnly, value ? 1 : 0);
    }

    /// <summary>
    /// Issues <c>GET &lt;target&gt;</c> to <paramref name="host"/>:<paramref name="port"/> and returns the
    /// parsed response. <paramref name="ct"/> must carry the caller's timeout (linked with disposal);
    /// cancellation surfaces as <see cref="OperationCanceledException"/>.
    /// </summary>
    /// <exception cref="OperationCanceledException">The overall request token was cancelled/timed out.</exception>
    /// <exception cref="IOException">No complete response could be obtained (transient transport failure).</exception>
    public async Task<RawHttpResponse> GetAsync(
        string host,
        int port,
        string target,
        string hostHeader,
        CancellationToken ct)
    {
        if (Volatile.Read(ref _preferRequestLineOnly) != 0)
        {
            RawHttpResponse probe = await SendOnceAsync(host, port, target, hostHeader, requestLineOnly: true, RequestLineProbeWindow, ct)
                .ConfigureAwait(false);
            if (probe.Complete) return probe;
            if (!probe.NoResponse && probe.StatusCode == 0)
            {
                // The bare request line connected but produced no usable response: fall through to
                // the regular request below rather than failing outright.
            }
            Volatile.Write(ref _preferRequestLineOnly, 0);
        }

        RawHttpResponse standard = await SendOnceAsync(host, port, target, hostHeader, requestLineOnly: false, firstByteWindow: null, ct)
            .ConfigureAwait(false);
        if (standard.Complete) return standard;

        // Standard request was answered incompletely (headers arrived, body truncated by an
        // early close / RST) or produced nothing: retry with the bare request line.
        RawHttpResponse bare = await SendOnceAsync(host, port, target, hostHeader, requestLineOnly: true, firstByteWindow: null, ct)
            .ConfigureAwait(false);
        if (bare.Complete)
        {
            Volatile.Write(ref _preferRequestLineOnly, 1);
            return bare;
        }

        string detail = bare.Failure ?? standard.Failure ?? "no response";
        throw new IOException("CameraBridge HTTP request failed: " + detail);
    }

    private static async Task<RawHttpResponse> SendOnceAsync(
        string host,
        int port,
        string target,
        string hostHeader,
        bool requestLineOnly,
        TimeSpan? firstByteWindow,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
            return new RawHttpResponse { Failure = $"connect to {host}:{port} failed: {ex.Message}" };
        }

        using NetworkStream stream = tcp.GetStream();
        string request = requestLineOnly
            ? string.Create(CultureInfo.InvariantCulture, $"GET {target} HTTP/1.0\r\n")
            : string.Create(CultureInfo.InvariantCulture,
                $"GET {target} HTTP/1.0\r\nHost: {hostHeader}\r\nAccept: */*\r\nConnection: close\r\n\r\n");
        byte[] requestBytes = Encoding.ASCII.GetBytes(request);
        try
        {
            await stream.WriteAsync(requestBytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
            return new RawHttpResponse { Failure = "sending request failed: " + ex.Message };
        }

        var buffer = new byte[8192];
        int filled = 0;
        int headerLength = -1;
        int bodyStart = -1;

        // ── response headers ──
        while (headerLength < 0)
        {
            if (filled == buffer.Length)
            {
                if (buffer.Length >= MaxHeaderBytes)
                    return new RawHttpResponse { Complete = false, Failure = "response headers exceed 64 KB" };
                Array.Resize(ref buffer, Math.Min(MaxHeaderBytes, buffer.Length * 2));
            }

            int read;
            try
            {
                read = await ReadAsync(stream, buffer, filled, buffer.Length - filled, firstByteWindow, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
                return new RawHttpResponse
                {
                    Complete = false,
                    Failure = filled == 0 ? "no response: " + ex.Message : $"connection reset inside response headers: {ex.Message}"
                };
            }

            if (read == 0)
            {
                return new RawHttpResponse
                {
                    Complete = false,
                    Failure = filled == 0
                        ? (firstByteWindow.HasValue ? "no response within request-line window" : "connection closed before response")
                        : "connection closed inside response headers"
                };
            }
            if (read < 0)
            {
                // Short probe window elapsed without a response byte (standard server waiting for headers).
                return new RawHttpResponse { Complete = false, NoResponse = true, Failure = "no response within request-line window" };
            }

            filled += read;
            (headerLength, bodyStart) = FindHeaderEnd(buffer, filled);
        }

        // Parse the status line and headers from the header block.
        string headerText = Encoding.ASCII.GetString(buffer, 0, headerLength);
        string[] lines = headerText.Split('\n');
        int statusCode = 0;
        long contentLength = -1;
        bool chunked = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (i == 0)
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !parts[0].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase) ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out statusCode))
                {
                    return new RawHttpResponse { Complete = false, Failure = "malformed HTTP status line" };
                }
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string name = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) && parsed >= 0)
            {
                contentLength = parsed;
            }
            else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
                     value.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            {
                chunked = true;
            }
        }

        // Error statuses are reported as soon as the headers are known (the body is not used).
        if (statusCode < 200 || statusCode >= 300)
            return new RawHttpResponse { StatusCode = statusCode, Complete = true };

        if (chunked)
            return new RawHttpResponse { StatusCode = statusCode, Complete = false, Failure = "chunked responses are not supported" };

        // ── response body ──
        int leftover = filled - bodyStart;
        using var body = new MemoryStream(contentLength > 0 && contentLength < int.MaxValue ? (int)Math.Min(contentLength, 16 * 1024 * 1024) : 8192);

        if (contentLength >= 0)
        {
            int take = (int)Math.Min(leftover, contentLength);
            if (take > 0) body.Write(buffer, bodyStart, take);
            while (body.Length < contentLength)
            {
                int want = (int)Math.Min(buffer.Length, contentLength - body.Length);
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is SocketException or IOException)
                {
                    if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
                    return new RawHttpResponse
                    {
                        StatusCode = statusCode,
                        Complete = false,
                        Failure = $"connection reset after {body.Length} of {contentLength} body bytes: {ex.Message}"
                    };
                }
                if (read == 0)
                {
                    return new RawHttpResponse
                    {
                        StatusCode = statusCode,
                        Complete = false,
                        Failure = $"connection closed after {body.Length} of {contentLength} body bytes"
                    };
                }
                body.Write(buffer, 0, read);
            }
            return new RawHttpResponse { StatusCode = statusCode, Body = body.ToArray(), Complete = true };
        }

        // No Content-Length: the body ends when the server closes the connection cleanly (FIN).
        if (leftover > 0) body.Write(buffer, bodyStart, leftover);
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
                return new RawHttpResponse
                {
                    StatusCode = statusCode,
                    Complete = false,
                    Failure = $"connection reset after {body.Length} body bytes (no Content-Length): {ex.Message}"
                };
            }
            if (read == 0) break;
            body.Write(buffer, 0, read);
        }
        return new RawHttpResponse { StatusCode = statusCode, Body = body.ToArray(), Complete = true };
    }

    private static async Task<int> ReadAsync(NetworkStream stream, byte[] buffer, int offset, int count, TimeSpan? firstByteWindow, CancellationToken ct)
    {
        if (firstByteWindow is TimeSpan window && window > TimeSpan.Zero)
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(window);
            try
            {
                return await stream.ReadAsync(buffer.AsMemory(offset, count), probeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return -1;
            }
        }
        return await stream.ReadAsync(buffer.AsMemory(offset, count), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Locates the blank line terminating the response headers. Returns the header block length and
    /// the index of the first body byte, or (-1, -1) when the terminator has not arrived yet.
    /// </summary>
    private static (int HeaderLength, int BodyStart) FindHeaderEnd(byte[] buffer, int length)
    {
        for (int i = 0; i < length; i++)
        {
            if (buffer[i] != (byte)'\n') continue;
            // "\r\n\r\n"
            if (i >= 3 && buffer[i - 1] == (byte)'\r' && buffer[i - 2] == (byte)'\n' && buffer[i - 3] == (byte)'\r')
                return (i - 3, i + 1);
            // "\n\n" (LF-only terminator)
            if (i >= 1 && buffer[i - 1] == (byte)'\n')
                return (i - 1, i + 1);
        }
        return (-1, -1);
    }
}
