using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.Feasibility;

namespace VirtualPathVision.Integration;

/// <summary>
/// Minimal loopback HTTP/1.1 JSON API served with a raw <see cref="TcpListener"/>
/// (no URL ACL / administrator rights required). Routes:
/// <list type="bullet">
/// <item><c>GET /api/v1/health</c> — liveness (no token required)</item>
/// <item><c>GET /openapi.json</c> — OpenAPI 3.0 description (no token required)</item>
/// <item><c>GET /api/v1/status</c> — service metadata and result count</item>
/// <item><c>GET /api/v1/results/latest</c> — newest inspection result</item>
/// <item><c>GET /api/v1/results?limit=N</c> — recent results, newest first (1..200)</item>
/// <item><c>GET /api/v1/events</c> — Server-Sent Events stream of new results</item>
/// <item><c>POST /api/v1/feasibility</c> — run quality feasibility validation, returns the FeasibilityReport JSON</item>
/// <item><c>GET /api/v1/feasibility?limit=N</c> — recent feasibility runs <c>{count, items:[{id, storedAtUtc, report}]}</c></item>
/// <item><c>GET /api/v1/feasibility/{id}</c> — stored FeasibilityReport JSON for a run id</item>
/// </list>
/// All routes except health and OpenAPI require <c>Authorization: Bearer &lt;token&gt;</c>
/// when a non-empty <c>Integration.Api.Token</c> is configured.
/// </summary>
public sealed class LocalApiServer : IDisposable
{
    private const int MaxRequestHeaderBytes = 16 * 1024;
    private const int MaxRequestBodyBytes = 1024 * 1024;
    private static readonly string OpenApiDocument = BuildOpenApiDocument();
    private readonly TcpListener _listener;
    private readonly InspectionResultStore _store;
    private readonly FeasibilityRunService _feasibility;
    private readonly string? _token;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptTask;
    private int _disposed;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public LocalApiServer(
        InspectionResultStore store,
        int port,
        string? token = null,
        FeasibilityRunService? feasibility = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        _feasibility = feasibility ?? new FeasibilityRunService();
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                NetworkStream stream = client.GetStream();
                string? head = await ReadHeaderAsync(stream, ct).ConfigureAwait(false);
                if (head == null) return;

                var lines = head.Split("\r\n", StringSplitOptions.None);
                if (lines.Length == 0) return;
                var requestParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (requestParts.Length < 2) return;

                string method = requestParts[0].ToUpperInvariant();
                string rawTarget = requestParts[1];
                string path = rawTarget;
                string query = "";
                int queryIndex = rawTarget.IndexOf('?');
                if (queryIndex >= 0)
                {
                    path = rawTarget[..queryIndex];
                    query = rawTarget[(queryIndex + 1)..];
                }

                string? authorization = null;
                int contentLength = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string headerName = lines[i][..colon].Trim();
                    string headerValue = lines[i][(colon + 1)..].Trim();
                    if (headerName.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                        authorization = headerValue;
                    else if (headerName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(headerValue, out contentLength);
                }

                if (method == "OPTIONS")
                {
                    await WriteResponseAsync(stream, 204, "No Content", "", ct).ConfigureAwait(false);
                    return;
                }

                if (method != "GET" && method != "POST")
                {
                    await WriteJsonAsync(stream, 405, new { error = "method_not_allowed" }, ct).ConfigureAwait(false);
                    return;
                }

                // Consume the request body up front (bounded) so early 401/405/413 responses never
                // close the socket while the client is still writing its payload.
                byte[]? requestBody = null;
                bool bodyTooLarge = false;
                if (method == "POST" && contentLength > 0)
                {
                    if (contentLength <= MaxRequestBodyBytes)
                    {
                        requestBody = await ReadBodyAsync(stream, contentLength, ct).ConfigureAwait(false);
                        if (requestBody == null) return;
                    }
                    else
                    {
                        bodyTooLarge = true;
                        if (contentLength <= 4 * MaxRequestBodyBytes)
                            await DrainBodyAsync(stream, contentLength, ct).ConfigureAwait(false);
                    }
                }

                bool publicRoute =
                    path.Equals("/api/v1/health", StringComparison.OrdinalIgnoreCase) ||
                    path.Equals("/openapi.json", StringComparison.OrdinalIgnoreCase) ||
                    path.Equals("/api/v1/openapi.json", StringComparison.OrdinalIgnoreCase);

                if (!publicRoute && _token != null && authorization != "Bearer " + _token)
                {
                    await WriteJsonAsync(stream, 401, new { error = "unauthorized" }, ct).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" &&
                    (path.Equals("/openapi.json", StringComparison.OrdinalIgnoreCase) ||
                     path.Equals("/api/v1/openapi.json", StringComparison.OrdinalIgnoreCase)))
                {
                    await WriteRawJsonAsync(stream, 200, OpenApiDocument, ct).ConfigureAwait(false);
                    return;
                }

                string version = typeof(LocalApiServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

                if (method == "GET" && path.Equals("/api/v1/health", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteJsonAsync(stream, 200, new
                    {
                        status = "ok",
                        service = "VirtualPathVision",
                        version,
                        schemaVersion = InspectionResultSchema.Version,
                        timestampUtc = DateTimeOffset.UtcNow
                    }, ct).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/api/v1/feasibility", StringComparison.OrdinalIgnoreCase))
                {
                    if (method == "POST")
                    {
                        await HandleFeasibilityPostAsync(stream, requestBody, bodyTooLarge, ct).ConfigureAwait(false);
                        return;
                    }

                    int limit = 20;
                    foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int eq = pair.IndexOf('=');
                        if (eq <= 0) continue;
                        if (!pair[..eq].Equals("limit", StringComparison.OrdinalIgnoreCase)) continue;
                        if (int.TryParse(Uri.UnescapeDataString(pair[(eq + 1)..]), out int parsed))
                            limit = Math.Clamp(parsed, 1, FeasibilityReportStore.DefaultCapacity);
                    }

                    var records = _feasibility.Store.GetRecent(limit);
                    var items = new List<Dictionary<string, object?>>(records.Count);
                    foreach (FeasibilityRecord record in records)
                    {
                        items.Add(new Dictionary<string, object?>
                        {
                            ["id"] = record.Id,
                            ["storedAtUtc"] = record.StoredAtUtc,
                            ["report"] = record.Report
                        });
                    }
                    string body = JsonSerializer.Serialize(new Dictionary<string, object?>
                    {
                        ["count"] = items.Count,
                        ["items"] = items
                    }, FeasibilityJson.Options);
                    await WriteRawJsonAsync(stream, 200, body, ct).ConfigureAwait(false);
                    return;
                }

                if (path.StartsWith("/api/v1/feasibility/", StringComparison.OrdinalIgnoreCase))
                {
                    if (method == "POST")
                    {
                        await WriteJsonAsync(stream, 405, new { error = "method_not_allowed" }, ct).ConfigureAwait(false);
                        return;
                    }

                    string id = path["/api/v1/feasibility/".Length..].Trim('/');
                    FeasibilityRecord? record = id.Length == 0 || id.Contains('/')
                        ? null
                        : _feasibility.Store.Get(Uri.UnescapeDataString(id));
                    if (record == null)
                        await WriteJsonAsync(stream, 404, new { error = "not_found" }, ct).ConfigureAwait(false);
                    else
                        await WriteRawJsonAsync(stream, 200, FeasibilityJson.SerializeReport(record.Report), ct).ConfigureAwait(false);
                    return;
                }

                if (method == "POST")
                {
                    await WriteJsonAsync(stream, 405, new { error = "method_not_allowed" }, ct).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/api/v1/status", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteJsonAsync(stream, 200, new
                    {
                        status = "ok",
                        version,
                        schemaVersion = InspectionResultSchema.Version,
                        resultCount = _store.Count,
                        latestEventId = _store.Latest?.EventId,
                        timestampUtc = DateTimeOffset.UtcNow
                    }, ct).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/api/v1/results/latest", StringComparison.OrdinalIgnoreCase))
                {
                    var latest = _store.Latest;
                    if (latest == null)
                        await WriteJsonAsync(stream, 404, new { error = "no_results" }, ct).ConfigureAwait(false);
                    else
                        await WriteJsonAsync(stream, 200, latest, ct).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/api/v1/results", StringComparison.OrdinalIgnoreCase))
                {
                    int limit = 20;
                    foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int eq = pair.IndexOf('=');
                        if (eq <= 0) continue;
                        if (!pair[..eq].Equals("limit", StringComparison.OrdinalIgnoreCase)) continue;
                        if (int.TryParse(Uri.UnescapeDataString(pair[(eq + 1)..]), out int parsed))
                            limit = Math.Clamp(parsed, 1, 200);
                    }
                    var items = _store.GetRecent(limit);
                    await WriteJsonAsync(stream, 200, new { count = items.Count, items }, ct).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/api/v1/events", StringComparison.OrdinalIgnoreCase))
                {
                    await StreamEventsAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                await WriteJsonAsync(stream, 404, new { error = "not_found" }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[LocalApiServer] request failed: {ex.Message}");
            }
        }
    }

    private async Task StreamEventsAsync(NetworkStream stream, CancellationToken ct)
    {
        using var subscription = _store.Subscribe();

        string headers =
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: text/event-stream; charset=utf-8\r\n" +
            "Cache-Control: no-cache\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "X-Accel-Buffering: no\r\n" +
            "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), ct).ConfigureAwait(false);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(": connected\n\n"), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waitCts.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                if (!await subscription.Reader.WaitToReadAsync(waitCts.Token).ConfigureAwait(false))
                    break;
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(": ping\n\n"), ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }
                catch { break; }
                continue;
            }

            while (subscription.Reader.TryRead(out var result))
            {
                string json = JsonSerializer.Serialize(result, IntegrationJson.Options);
                string frame = $"id: {result.EventId}\nevent: result\ndata: {json}\n\n";
                try
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(frame), ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }
                catch { return; }
            }
        }
    }

    private static async Task<byte[]?> ReadBodyAsync(NetworkStream stream, int contentLength, CancellationToken ct)
    {
        byte[] body = new byte[contentLength];
        int offset = 0;
        while (offset < contentLength)
        {
            int read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
            if (read <= 0) return null;
            offset += read;
        }
        return body;
    }

    private static async Task DrainBodyAsync(NetworkStream stream, int contentLength, CancellationToken ct)
    {
        byte[] discard = new byte[16 * 1024];
        int remaining = contentLength;
        while (remaining > 0)
        {
            int read = await stream.ReadAsync(discard.AsMemory(0, Math.Min(discard.Length, remaining)), ct).ConfigureAwait(false);
            if (read <= 0) break;
            remaining -= read;
        }
    }

    private static async Task<string?> ReadHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[1];
        var text = new StringBuilder();
        while (text.Length < MaxRequestHeaderBytes)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (read == 0) return null;
            text.Append((char)buffer[0]);
            if (text.Length >= 4 && text.ToString(text.Length - 4, 4) == "\r\n\r\n")
                return text.ToString(0, text.Length - 4);
        }
        return null;
    }

    private static Task WriteRawJsonAsync(
        NetworkStream stream,
        int status,
        string json,
        CancellationToken ct,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
        => WriteResponseAsync(stream, status, ReasonPhrase(status), json, ct, extraHeaders);

    private static Task WriteJsonAsync(NetworkStream stream, int status, object payload, CancellationToken ct)
    {
        string body = JsonSerializer.Serialize(payload, IntegrationJson.Options);
        return WriteResponseAsync(stream, status, ReasonPhrase(status), body, ct);
    }

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Payload Too Large",
        500 => "Internal Server Error",
        502 => "Bad Gateway",
        _ => "OK"
    };

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        int status,
        string reason,
        string body,
        CancellationToken ct,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        var headerBuilder = new StringBuilder();
        headerBuilder.Append($"HTTP/1.1 {status} {reason}\r\n");
        headerBuilder.Append("Content-Type: application/json; charset=utf-8\r\n");
        headerBuilder.Append($"Content-Length: {bodyBytes.Length}\r\n");
        headerBuilder.Append("Cache-Control: no-store\r\n");
        headerBuilder.Append("Access-Control-Allow-Origin: *\r\n");
        headerBuilder.Append("Access-Control-Allow-Headers: Authorization, Content-Type\r\n");
        headerBuilder.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
        headerBuilder.Append("Access-Control-Expose-Headers: Location, X-Feasibility-Id\r\n");
        if (extraHeaders != null)
        {
            foreach (KeyValuePair<string, string> header in extraHeaders)
                headerBuilder.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }
        headerBuilder.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(headerBuilder.ToString());
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task HandleFeasibilityPostAsync(
        NetworkStream stream,
        byte[]? bodyBytes,
        bool bodyTooLarge,
        CancellationToken ct)
    {
        if (bodyTooLarge)
        {
            await WriteJsonAsync(stream, 413,
                new { error = "payload_too_large", message = $"request body exceeds {MaxRequestBodyBytes} bytes" }, ct).ConfigureAwait(false);
            return;
        }
        if (bodyBytes == null || bodyBytes.Length == 0)
        {
            await WriteJsonAsync(stream, 400, new { error = "invalid_request", message = "request body is required" }, ct).ConfigureAwait(false);
            return;
        }

        FeasibilityRequest? request;
        try
        {
            string body = Encoding.UTF8.GetString(bodyBytes);
            if (string.IsNullOrWhiteSpace(body))
            {
                await WriteJsonAsync(stream, 400, new { error = "invalid_request", message = "request body is required" }, ct).ConfigureAwait(false);
                return;
            }
            request = FeasibilityJson.DeserializeRequest(body);
        }
        catch (JsonException ex)
        {
            await WriteJsonAsync(stream, 400, new { error = "invalid_json", message = ex.Message }, ct).ConfigureAwait(false);
            return;
        }

        if (request == null)
        {
            await WriteJsonAsync(stream, 400, new { error = "invalid_request", message = "request body must be a JSON object" }, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            FeasibilityRecord record = await _feasibility.RunAsync(request, ct).ConfigureAwait(false);
            string json = FeasibilityJson.SerializeReport(record.Report);
            await WriteRawJsonAsync(stream, 200, json, ct, new Dictionary<string, string>
            {
                ["X-Feasibility-Id"] = record.Id,
                ["Location"] = $"/api/v1/feasibility/{record.Id}"
            }).ConfigureAwait(false);
        }
        catch (FeasibilityValidationException ex)
        {
            int status = ex.Code == "camera_bridge_error" ? 502 : 400;
            await WriteJsonAsync(stream, status, new { error = ex.Code, message = ex.Message }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            await WriteJsonAsync(stream, 500, new { error = "feasibility_failed", message = ex.Message }, ct).ConfigureAwait(false);
        }
    }

    private static string BuildOpenApiDocument()
    {
        var doc = new Dictionary<string, object?>
        {
            ["openapi"] = "3.0.3",
            ["info"] = new Dictionary<string, object?>
            {
                ["title"] = "Virtual Path Vision Integration API",
                ["version"] = "1.0.0",
                ["description"] = "Loopback REST + Server-Sent Events API for inspection results."
            },
            ["servers"] = new object[]
            {
                new Dictionary<string, object?> { ["url"] = "http://127.0.0.1:8099" }
            },
            ["components"] = new Dictionary<string, object?>
            {
                ["securitySchemes"] = new Dictionary<string, object?>
                {
                    ["bearerAuth"] = new Dictionary<string, object?>
                    {
                        ["type"] = "http",
                        ["scheme"] = "bearer"
                    }
                },
                ["schemas"] = new Dictionary<string, object?>
                {
                    ["InspectionResultEvent"] = new Dictionary<string, object?>
                    {
                        ["type"] = "object",
                        ["required"] = new[]
                        {
                            "eventId", "timestampUtc", "schemaVersion", "deviceId", "source",
                            "sn", "passed", "verdict", "stableFrames", "confidence",
                            "passedCount", "failedCount", "yieldRate"
                        },
                        ["properties"] = new Dictionary<string, object?>
                        {
                            ["schemaVersion"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["eventId"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["timestampUtc"] = new Dictionary<string, object?> { ["type"] = "string", ["format"] = "date-time" },
                            ["deviceId"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["source"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["sn"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["passed"] = new Dictionary<string, object?> { ["type"] = "boolean" },
                            ["verdict"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "PASS", "FAIL" } },
                            ["stableFrames"] = new Dictionary<string, object?> { ["type"] = "integer" },
                            ["confidence"] = new Dictionary<string, object?> { ["type"] = "number" },
                            ["defectType"] = new Dictionary<string, object?> { ["type"] = "string", ["nullable"] = true },
                            ["defectDesc"] = new Dictionary<string, object?> { ["type"] = "string", ["nullable"] = true },
                            ["passedCount"] = new Dictionary<string, object?> { ["type"] = "integer" },
                            ["failedCount"] = new Dictionary<string, object?> { ["type"] = "integer" },
                            ["yieldRate"] = new Dictionary<string, object?> { ["type"] = "number" },
                            ["workOrderId"] = new Dictionary<string, object?> { ["type"] = "integer", ["format"] = "int64", ["nullable"] = true }
                        }
                    },
                    ["FeasibilityReport"] = new Dictionary<string, object?>
                    {
                        ["type"] = "object",
                        ["description"] = "Quality feasibility report v1 (mirrors virtual-path-sim feasibility-report.v1.schema.json).",
                        ["required"] = new[] { "schemaVersion", "feasible", "sampleCount", "defectTypeBreakdown", "algorithmProfile", "generatedAt" },
                        ["properties"] = new Dictionary<string, object?>
                        {
                            ["schemaVersion"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "1.0" } },
                            ["feasible"] = new Dictionary<string, object?> { ["type"] = "boolean" },
                            ["scenarioId"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["productId"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["sampleCount"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 0 },
                            ["detectionRate"] = new Dictionary<string, object?> { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["nullable"] = true },
                            ["falsePositiveRate"] = new Dictionary<string, object?> { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["nullable"] = true },
                            ["minDefectSizeMm"] = new Dictionary<string, object?> { ["type"] = "number", ["minimum"] = 0, ["nullable"] = true },
                            ["defectTypeBreakdown"] = new Dictionary<string, object?>
                            {
                                ["type"] = "array",
                                ["items"] = new Dictionary<string, object?>
                                {
                                    ["type"] = "object",
                                    ["required"] = new[] { "defectType", "total", "detected" },
                                    ["properties"] = new Dictionary<string, object?>
                                    {
                                        ["defectType"] = new Dictionary<string, object?> { ["type"] = "string" },
                                        ["total"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 0 },
                                        ["detected"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 0 }
                                    }
                                }
                            },
                            ["algorithmProfile"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["cameraSpec"] = new Dictionary<string, object?>
                            {
                                ["type"] = "object",
                                ["properties"] = new Dictionary<string, object?>
                                {
                                    ["model"] = new Dictionary<string, object?> { ["type"] = "string" },
                                    ["focalLengthMm"] = new Dictionary<string, object?> { ["type"] = "number" },
                                    ["workingDistanceMm"] = new Dictionary<string, object?> { ["type"] = "number" },
                                    ["resolution"] = new Dictionary<string, object?> { ["type"] = "array", ["items"] = new Dictionary<string, object?> { ["type"] = "integer" } }
                                }
                            },
                            ["evidenceRefs"] = new Dictionary<string, object?> { ["type"] = "array", ["items"] = new Dictionary<string, object?> { ["type"] = "string" } },
                            ["notes"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["generatedAt"] = new Dictionary<string, object?> { ["type"] = "string", ["format"] = "date-time" }
                        }
                    },
                    ["FeasibilityRequest"] = new Dictionary<string, object?>
                    {
                        ["type"] = "object",
                        ["properties"] = new Dictionary<string, object?>
                        {
                            ["scenarioId"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["productId"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["defectSpec"] = new Dictionary<string, object?>
                            {
                                ["type"] = "object",
                                ["properties"] = new Dictionary<string, object?>
                                {
                                    ["defectTypes"] = new Dictionary<string, object?> { ["type"] = "array", ["items"] = new Dictionary<string, object?> { ["type"] = "string" } },
                                    ["minSizeMm"] = new Dictionary<string, object?> { ["type"] = "number" },
                                    ["maxSizeMm"] = new Dictionary<string, object?> { ["type"] = "number" }
                                }
                            },
                            ["algorithmProfile"] = new Dictionary<string, object?> { ["type"] = "string" },
                            ["sampleCount"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 0 },
                            ["seed"] = new Dictionary<string, object?> { ["type"] = "integer" },
                            ["cameraSource"] = new Dictionary<string, object?>
                            {
                                ["type"] = "object",
                                ["properties"] = new Dictionary<string, object?>
                                {
                                    ["type"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "synthetic", "dataset", "cameraBridge" } },
                                    ["baseUrl"] = new Dictionary<string, object?> { ["type"] = "string" },
                                    ["datasetDir"] = new Dictionary<string, object?> { ["type"] = "string" },
                                    ["frameCount"] = new Dictionary<string, object?> { ["type"] = "integer" },
                                    ["labels"] = new Dictionary<string, object?> { ["type"] = "array", ["items"] = new Dictionary<string, object?> { ["type"] = "string" } }
                                }
                            },
                            ["minDetectionRate"] = new Dictionary<string, object?> { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                            ["maxFalsePositiveRate"] = new Dictionary<string, object?> { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 }
                        }
                    }
                }
            },
            ["paths"] = new Dictionary<string, object?>
            {
                ["/api/v1/health"] = new Dictionary<string, object?>
                {
                    ["get"] = new Dictionary<string, object?>
                    {
                        ["summary"] = "Liveness probe (no auth)",
                        ["responses"] = new Dictionary<string, object?> { ["200"] = new Dictionary<string, object?> { ["description"] = "OK" } }
                    }
                },
                ["/api/v1/status"] = new Dictionary<string, object?>
                {
                    ["get"] = new Dictionary<string, object?>
                    {
                        ["summary"] = "Service status and result count",
                        ["security"] = new object[] { new Dictionary<string, object?> { ["bearerAuth"] = Array.Empty<string>() } },
                        ["responses"] = new Dictionary<string, object?> { ["200"] = new Dictionary<string, object?> { ["description"] = "OK" } }
                    }
                },
                ["/api/v1/results/latest"] = new Dictionary<string, object?>
                {
                    ["get"] = new Dictionary<string, object?>
                    {
                        ["summary"] = "Newest inspection result",
                        ["security"] = new object[] { new Dictionary<string, object?> { ["bearerAuth"] = Array.Empty<string>() } },
                        ["responses"] = new Dictionary<string, object?>
                        {
                            ["200"] = new Dictionary<string, object?>
                            {
                                ["description"] = "Newest result",
                                ["content"] = new Dictionary<string, object?>
                                {
                                    ["application/json"] = new Dictionary<string, object?>
                                    {
                                        ["schema"] = new Dictionary<string, object?> { ["$ref"] = "#/components/schemas/InspectionResultEvent" }
                                    }
                                }
                            },
                            ["404"] = new Dictionary<string, object?> { ["description"] = "No results yet" }
                        }
                    }
                },
                ["/api/v1/results"] = new Dictionary<string, object?>
                {
                    ["get"] = new Dictionary<string, object?>
                    {
                        ["summary"] = "Recent inspection results, newest first",
                        ["security"] = new object[] { new Dictionary<string, object?> { ["bearerAuth"] = Array.Empty<string>() } },
                        ["parameters"] = new object[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["name"] = "limit",
                                ["in"] = "query",
                                ["schema"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 200, ["default"] = 20 }
                            }
                        },
                        ["responses"] = new Dictionary<string, object?> { ["200"] = new Dictionary<string, object?> { ["description"] = "OK" } }
                    }
                },
                ["/api/v1/events"] = new Dictionary<string, object?>
                {
                    ["get"] = new Dictionary<string, object?>
                    {
                        ["summary"] = "Server-Sent Events stream of inspection results",
                        ["security"] = new object[] { new Dictionary<string, object?> { ["bearerAuth"] = Array.Empty<string>() } },
                        ["responses"] = new Dictionary<string, object?>
                        {
                            ["200"] = new Dictionary<string, object?>
                            {
                                ["description"] = "text/event-stream with 'result' events",
                                ["content"] = new Dictionary<string, object?>
                                {
                                    ["text/event-stream"] = new Dictionary<string, object?>
                                    {
                                        ["schema"] = new Dictionary<string, object?> { ["type"] = "string" }
                                    }
                                }
                            }
                        }
                    }
                },
                ["/api/v1/feasibility"] = new Dictionary<string, object?>
                {
                    ["get"] = new Dictionary<string, object?>
                    {
                        ["summary"] = "Recent feasibility runs, newest first",
                        ["security"] = new object[] { new Dictionary<string, object?> { ["bearerAuth"] = Array.Empty<string>() } },
                        ["parameters"] = new object[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["name"] = "limit",
                                ["in"] = "query",
                                ["schema"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50, ["default"] = 20 }
                            }
                        },
                        ["responses"] = new Dictionary<string, object?> { ["200"] = new Dictionary<string, object?> { ["description"] = "OK" } }
                    },
                    ["post"] = new Dictionary<string, object?>
                    {
                        ["summary"] = "Run quality feasibility validation and return the v1 report",
                        ["security"] = new object[] { new Dictionary<string, object?> { ["bearerAuth"] = Array.Empty<string>() } },
                        ["requestBody"] = new Dictionary<string, object?>
                        {
                            ["required"] = true,
                            ["content"] = new Dictionary<string, object?>
                            {
                                ["application/json"] = new Dictionary<string, object?>
                                {
                                    ["schema"] = new Dictionary<string, object?> { ["$ref"] = "#/components/schemas/FeasibilityRequest" }
                                }
                            }
                        },
                        ["responses"] = new Dictionary<string, object?>
                        {
                            ["200"] = new Dictionary<string, object?>
                            {
                                ["description"] = "FeasibilityReport v1 (run id in X-Feasibility-Id / Location headers)",
                                ["content"] = new Dictionary<string, object?>
                                {
                                    ["application/json"] = new Dictionary<string, object?>
                                    {
                                        ["schema"] = new Dictionary<string, object?> { ["$ref"] = "#/components/schemas/FeasibilityReport" }
                                    }
                                }
                            },
                            ["400"] = new Dictionary<string, object?> { ["description"] = "Invalid request or dataset" },
                            ["401"] = new Dictionary<string, object?> { ["description"] = "Unauthorized" },
                            ["502"] = new Dictionary<string, object?> { ["description"] = "CameraBridge source unreachable" }
                        }
                    }
                },
                ["/api/v1/feasibility/{id}"] = new Dictionary<string, object?>
                {
                    ["get"] = new Dictionary<string, object?>
                    {
                        ["summary"] = "Stored FeasibilityReport v1 for a run id",
                        ["security"] = new object[] { new Dictionary<string, object?> { ["bearerAuth"] = Array.Empty<string>() } },
                        ["parameters"] = new object[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["name"] = "id",
                                ["in"] = "path",
                                ["required"] = true,
                                ["schema"] = new Dictionary<string, object?> { ["type"] = "string" }
                            }
                        },
                        ["responses"] = new Dictionary<string, object?>
                        {
                            ["200"] = new Dictionary<string, object?>
                            {
                                ["description"] = "FeasibilityReport v1",
                                ["content"] = new Dictionary<string, object?>
                                {
                                    ["application/json"] = new Dictionary<string, object?>
                                    {
                                        ["schema"] = new Dictionary<string, object?> { ["$ref"] = "#/components/schemas/FeasibilityReport" }
                                    }
                                }
                            },
                            ["404"] = new Dictionary<string, object?> { ["description"] = "Unknown run id" }
                        }
                    }
                }
            }
        };

        return JsonSerializer.Serialize(doc, new JsonSerializerOptions(IntegrationJson.Options) { WriteIndented = false });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _acceptTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
        _cts.Dispose();
    }
}
