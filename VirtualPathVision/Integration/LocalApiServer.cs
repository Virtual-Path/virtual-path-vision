using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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
/// </list>
/// All routes except health and OpenAPI require <c>Authorization: Bearer &lt;token&gt;</c>
/// when a non-empty <c>Integration.Api.Token</c> is configured.
/// </summary>
public sealed class LocalApiServer : IDisposable
{
    private const int MaxRequestHeaderBytes = 16 * 1024;
    private static readonly string OpenApiDocument = BuildOpenApiDocument();
    private readonly TcpListener _listener;
    private readonly InspectionResultStore _store;
    private readonly string? _token;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptTask;
    private int _disposed;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public LocalApiServer(InspectionResultStore store, int port, string? token = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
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
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string name = lines[i][..colon].Trim();
                    if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                    {
                        authorization = lines[i][(colon + 1)..].Trim();
                        break;
                    }
                }

                if (method == "OPTIONS")
                {
                    await WriteResponseAsync(stream, 204, "No Content", "", ct).ConfigureAwait(false);
                    return;
                }

                if (method != "GET")
                {
                    await WriteJsonAsync(stream, 405, new { error = "method_not_allowed" }, ct).ConfigureAwait(false);
                    return;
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

                if (path.Equals("/openapi.json", StringComparison.OrdinalIgnoreCase) ||
                    path.Equals("/api/v1/openapi.json", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteRawJsonAsync(stream, 200, OpenApiDocument, ct).ConfigureAwait(false);
                    return;
                }

                string version = typeof(LocalApiServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

                if (path.Equals("/api/v1/health", StringComparison.OrdinalIgnoreCase))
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

    private static Task WriteRawJsonAsync(NetworkStream stream, int status, string json, CancellationToken ct)
    {
        string reason = status == 200 ? "OK" : "Error";
        return WriteResponseAsync(stream, status, reason, json, ct);
    }

    private static Task WriteJsonAsync(NetworkStream stream, int status, object payload, CancellationToken ct)
    {
        string body = JsonSerializer.Serialize(payload, IntegrationJson.Options);
        string reason = status switch
        {
            200 => "OK",
            204 => "No Content",
            401 => "Unauthorized",
            404 => "Not Found",
            405 => "Method Not Allowed",
            _ => "OK"
        };
        return WriteResponseAsync(stream, status, reason, body, ct);
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream, int status, string reason, string body, CancellationToken ct)
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string headers =
            $"HTTP/1.1 {status} {reason}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Headers: Authorization, Content-Type\r\n" +
            "Access-Control-Allow-Methods: GET, OPTIONS\r\n" +
            "Connection: close\r\n\r\n";
        byte[] head = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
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
