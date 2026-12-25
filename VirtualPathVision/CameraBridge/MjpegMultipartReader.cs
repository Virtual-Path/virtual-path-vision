using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.CameraBridge;

/// <summary>
/// Incremental parser for <c>multipart/x-mixed-replace</c> MJPEG streams (the format served by
/// Virtual-Path-Core at <c>GET /cam1</c>: <c>--boundary CRLF headers CRLF CRLF JPEG CRLF</c>).
/// Handles both <c>Content-Length</c>-delimited parts and boundary-delimited parts, quoted or
/// unquoted boundary parameters, CRLF or LF line endings and a closing <c>--boundary--</c>.
/// </summary>
public static class MjpegMultipartReader
{
    /// <summary>Extracts the boundary token from a <c>Content-Type</c> header value, or null.</summary>
    public static string? ParseBoundary(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return null;
        foreach (string segment in contentType.Split(';'))
        {
            string trimmed = segment.Trim();
            if (!trimmed.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase)) continue;
            string value = trimmed["boundary=".Length..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];
            return value.Length > 0 ? value : null;
        }
        return null;
    }

    /// <summary>
    /// Reads successive JPEG frames from an MJPEG response body until the stream ends, the closing
    /// boundary is seen, or <paramref name="cancellationToken"/> is cancelled. Each individual
    /// read is bounded by <paramref name="readTimeout"/> (a stall raises <see cref="TimeoutException"/>).
    /// </summary>
    public static async IAsyncEnumerable<byte[]> ReadFramesAsync(
        Stream stream,
        string boundary,
        TimeSpan readTimeout,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        if (string.IsNullOrWhiteSpace(boundary)) throw new ArgumentException("Multipart boundary is required.", nameof(boundary));
        if (readTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(readTimeout));

        string token = "--" + boundary.Trim();
        byte[] initialBoundary = Encoding.ASCII.GetBytes(token);
        // Boundary-delimited parts (no Content-Length) are terminated by LF + boundary; a preceding
        // CR is stripped from the payload, so CRLF and LF-only streams are both supported.
        byte[] nextBoundary = Encoding.ASCII.GetBytes("\n" + token);
        var reader = new BufferedReader(stream, readTimeout);

        int first = await reader.IndexOfAsync(initialBoundary, cancellationToken).ConfigureAwait(false);
        if (first < 0) yield break;
        reader.ConsumeUpTo(first + initialBoundary.Length);

        string? rest = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (rest == null || rest.StartsWith("--", StringComparison.Ordinal)) yield break;

        bool pendingBoundaryLine = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (pendingBoundaryLine)
            {
                // Content-Length body was yielded; confirm the next boundary (or closing delimiter)
                // only when the caller asks for another frame.
                bool closing = false;
                while (true)
                {
                    string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line == null) yield break;
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (IsBoundaryLine(line, token))
                    {
                        closing = line.StartsWith(token + "--", StringComparison.Ordinal);
                        break;
                    }
                    throw new InvalidDataException(
                        $"Malformed MJPEG stream: expected multipart boundary after part, got '{Truncate(line, 48)}'.");
                }
                if (closing) yield break;
                pendingBoundaryLine = false;
            }

            int? contentLength = null;
            while (true)
            {
                string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null) yield break;
                if (line.Length == 0) break;
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(line["Content-Length:".Length..].Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int parsed) && parsed >= 0)
                {
                    contentLength = parsed;
                }
            }

            if (contentLength.HasValue)
            {
                byte[]? body = await reader.ReadExactAsync(contentLength.Value, cancellationToken).ConfigureAwait(false);
                if (body == null) yield break;
                pendingBoundaryLine = true;
                if (body.Length > 0) yield return body;
            }
            else
            {
                int next = await reader.IndexOfAsync(nextBoundary, cancellationToken).ConfigureAwait(false);
                if (next < 0) yield break;
                byte[] payload = reader.Slice(reader.Start, next);
                if (payload.Length > 0 && payload[^1] == (byte)'\r')
                    Array.Resize(ref payload, payload.Length - 1);
                reader.ConsumeUpTo(next + nextBoundary.Length);

                string? boundaryRest = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                bool closing = boundaryRest != null && boundaryRest.TrimStart().StartsWith("--", StringComparison.Ordinal);
                if (payload.Length > 0) yield return payload;
                if (boundaryRest == null || closing) yield break;
            }
        }
    }

    private static bool IsBoundaryLine(string line, string token)
    {
        if (!line.StartsWith(token, StringComparison.Ordinal)) return false;
        string tail = line[token.Length..].Trim();
        return tail.Length == 0 || tail.StartsWith("--", StringComparison.Ordinal);
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max] + "...";

    /// <summary>Grow-only buffered reader; consumed prefixes are compacted between parts.</summary>
    private sealed class BufferedReader
    {
        private readonly Stream _stream;
        private readonly TimeSpan _readTimeout;
        private byte[] _buffer = new byte[16 * 1024];
        private int _start;
        private int _end;

        public BufferedReader(Stream stream, TimeSpan readTimeout)
        {
            _stream = stream;
            _readTimeout = readTimeout;
        }

        public int Start => _start;

        /// <summary>Returns a copy of the buffered bytes in [<paramref name="from"/>, <paramref name="toExclusive"/>).</summary>
        public byte[] Slice(int from, int toExclusive)
        {
            int length = toExclusive - from;
            if (length <= 0) return Array.Empty<byte>();
            var copy = new byte[length];
            Buffer.BlockCopy(_buffer, from, copy, 0, length);
            return copy;
        }

        public void ConsumeUpTo(int localIndex)
        {
            if (localIndex < _start) localIndex = _start;
            if (localIndex > _end) localIndex = _end;
            _start = localIndex;
            Compact();
        }

        public async Task<int> IndexOfAsync(byte[] needle, CancellationToken ct)
        {
            int searchFrom = _start;
            while (true)
            {
                int limit = _end - needle.Length;
                for (int i = searchFrom; i <= limit; i++)
                {
                    if (_buffer[i] != needle[0]) continue;
                    bool match = true;
                    for (int j = 1; j < needle.Length; j++)
                    {
                        if (_buffer[i + j] != needle[j]) { match = false; break; }
                    }
                    if (match) return i;
                }

                searchFrom = Math.Max(_start, _end - needle.Length + 1);
                if (!await FillAsync(ct).ConfigureAwait(false)) return -1;
            }
        }

        public async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            var text = new StringBuilder();
            while (true)
            {
                int newline = -1;
                for (int i = _start; i < _end; i++)
                {
                    if (_buffer[i] == (byte)'\n') { newline = i; break; }
                }

                if (newline >= 0)
                {
                    int length = newline - _start;
                    if (length > 0 && _buffer[_start + length - 1] == (byte)'\r') length--;
                    if (length > 0) text.Append(Encoding.UTF8.GetString(_buffer, _start, length));
                    _start = newline + 1;
                    Compact();
                    return text.ToString();
                }

                if (_end > _start)
                {
                    text.Append(Encoding.UTF8.GetString(_buffer, _start, _end - _start));
                    _start = _end;
                }

                if (!await FillAsync(ct).ConfigureAwait(false))
                    return text.Length > 0 ? text.ToString() : null;
            }
        }

        public async Task<byte[]?> ReadExactAsync(int count, CancellationToken ct)
        {
            while (_end - _start < count)
            {
                if (!await FillAsync(ct).ConfigureAwait(false)) return null;
            }
            var result = new byte[count];
            if (count > 0) Buffer.BlockCopy(_buffer, _start, result, 0, count);
            _start += count;
            Compact();
            return result;
        }

        private async ValueTask<bool> FillAsync(CancellationToken ct)
        {
            if (_end == _buffer.Length)
                Array.Resize(ref _buffer, _buffer.Length * 2);

            int read;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_readTimeout);
            try
            {
                read = await _stream.ReadAsync(_buffer.AsMemory(_end, _buffer.Length - _end), timeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"MJPEG stream stalled: no data received within {_readTimeout.TotalMilliseconds:F0} ms.");
            }

            if (read <= 0) return false;
            _end += read;
            return true;
        }

        private void Compact()
        {
            if (_start == 0) return;
            int remaining = _end - _start;
            if (remaining > 0) Buffer.BlockCopy(_buffer, _start, _buffer, 0, remaining);
            _end = remaining;
            _start = 0;
        }
    }
}
