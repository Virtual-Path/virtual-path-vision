using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.Integration;

namespace VirtualPathVision.Tests
{
    internal static class IntegrationTests
    {
        private static int _passed;
        private static int _failed;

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

        private static InspectionResultEvent SampleEvent(string sn = "SN-2026-001", long? workOrderId = 42)
            => new(
                EventId: Guid.NewGuid().ToString("N"),
                TimestampUtc: new DateTimeOffset(2026, 12, 20, 8, 30, 15, TimeSpan.Zero),
                SchemaVersion: InspectionResultSchema.Version,
                DeviceId: "line-vision-01",
                Source: "production-line",
                Sn: sn,
                Passed: true,
                Verdict: "PASS",
                StableFrames: 3,
                Confidence: 0.97,
                DefectType: null,
                DefectDesc: null,
                PassedCount: 10,
                FailedCount: 2,
                YieldRate: 10.0 / 12.0,
                WorkOrderId: workOrderId);

        public static int Run()
        {
            Console.WriteLine("=== integration interface tests ===");
            _passed = 0;
            _failed = 0;

            Store_BoundedAndNewestFirst();
            Store_LiveSubscriptionReceivesAndUnsubscribes();
            LocalApi_HealthOpenApiAndAuth();
            LocalApi_ResultsAndSseStream();
            Webhook_AndHub_FanOut();
            Mqtt_ConnectPacketCarriesCredentials();
            Mqtt_TopicsAndSparkplugPayload();
            Mqtt_PublishesToBroker();
            AuditLog_WritesJsonLines();

            Console.WriteLine($"=== integration tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        private static void Store_BoundedAndNewestFirst()
        {
            var store = new InspectionResultStore(capacity: 2);
            store.Add(SampleEvent("A"));
            store.Add(SampleEvent("B"));
            store.Add(SampleEvent("C"));

            Check("store: capacity bounded", store.Count == 2, $"count={store.Count}");
            Check("store: latest is newest", store.Latest?.Sn == "C", store.Latest?.Sn ?? "<null>");
            var recent = store.GetRecent(10);
            Check("store: recent is newest first", recent.Count == 2 && recent[0].Sn == "C" && recent[1].Sn == "B",
                string.Join(",", recent.Select(r => r.Sn)));
        }

        private static void Store_LiveSubscriptionReceivesAndUnsubscribes()
        {
            var store = new InspectionResultStore();
            var sub = store.Subscribe();
            store.Add(SampleEvent("LIVE-1"));
            bool got1 = sub.Reader.TryRead(out var first);
            Check("store: subscription receives live event", got1 && first?.Sn == "LIVE-1", first?.Sn ?? "<none>");
            sub.Dispose();
            store.Add(SampleEvent("LIVE-2"));
            bool gotAfter = sub.Reader.TryRead(out _);
            Check("store: disposed subscription receives nothing", !gotAfter);
        }

        private static void LocalApi_HealthOpenApiAndAuth()
        {
            var store = new InspectionResultStore();
            using var server = new LocalApiServer(store, port: 0, token: "api-secret");
            using var http = new HttpClient { BaseAddress = new Uri(server.BaseUrl), Timeout = TimeSpan.FromSeconds(5) };

            var health = http.GetAsync("/api/v1/health").GetAwaiter().GetResult();
            string healthBody = health.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            Check("api: health is public 200", health.StatusCode == HttpStatusCode.OK, health.StatusCode.ToString());
            Check("api: health advertises schema/version",
                healthBody.Contains("\"schemaVersion\":\"1.0\"") && healthBody.Contains("\"status\":\"ok\""), healthBody);

            var openapi = http.GetAsync("/openapi.json").GetAwaiter().GetResult();
            string openapiBody = openapi.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            Check("api: openapi is public 200", openapi.StatusCode == HttpStatusCode.OK, openapi.StatusCode.ToString());
            using (var doc = JsonDocument.Parse(openapiBody))
            {
                bool hasTitle = doc.RootElement.TryGetProperty("info", out var info) &&
                                info.TryGetProperty("title", out _);
                bool hasEvents = openapiBody.Contains("/api/v1/events") && openapiBody.Contains("InspectionResultEvent");
                Check("api: openapi 3 document includes paths and schema",
                    hasTitle && hasEvents && openapiBody.Contains("\"openapi\":\"3.0.3\""),
                    $"title={hasTitle} events={hasEvents}");
            }

            var unauthorized = http.GetAsync("/api/v1/status").GetAwaiter().GetResult();
            Check("api: protected route rejects missing token with 401",
                unauthorized.StatusCode == HttpStatusCode.Unauthorized, unauthorized.StatusCode.ToString());

            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/status");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "api-secret");
            var status = http.SendAsync(request).GetAwaiter().GetResult();
            string statusBody = status.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            Check("api: protected route accepts bearer token",
                status.StatusCode == HttpStatusCode.OK && statusBody.Contains("\"resultCount\":0"),
                $"{status.StatusCode} {statusBody}");

            using var unknownReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/nope");
            unknownReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "api-secret");
            var missing = http.SendAsync(unknownReq).GetAwaiter().GetResult();
            Check("api: unknown route returns 404 after auth", missing.StatusCode == HttpStatusCode.NotFound,
                missing.StatusCode.ToString());

            var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/results");
            var options = http.SendAsync(preflight).GetAwaiter().GetResult();
            Check("api: OPTIONS preflight returns 204", options.StatusCode == HttpStatusCode.NoContent,
                options.StatusCode.ToString());
        }

        private static void LocalApi_ResultsAndSseStream()
        {
            var store = new InspectionResultStore();
            using var server = new LocalApiServer(store, port: 0, token: "t1");
            using var http = new HttpClient { BaseAddress = new Uri(server.BaseUrl), Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "t1");

            var empty = http.GetAsync("/api/v1/results/latest").GetAwaiter().GetResult();
            Check("api: latest returns 404 before any result",
                empty.StatusCode == HttpStatusCode.NotFound, empty.StatusCode.ToString());

            var evt = SampleEvent("SN-API", 77);
            store.Add(evt);

            var latest = http.GetAsync("/api/v1/results/latest").GetAwaiter().GetResult();
            string latestBody = latest.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using (var doc = JsonDocument.Parse(latestBody))
            {
                var root = doc.RootElement;
                bool fieldsOk =
                    root.GetProperty("schemaVersion").GetString() == "1.0" &&
                    root.GetProperty("sn").GetString() == "SN-API" &&
                    root.GetProperty("passed").GetBoolean() &&
                    root.GetProperty("workOrderId").GetInt64() == 77 &&
                    root.GetProperty("deviceId").GetString() == "line-vision-01" &&
                    root.GetProperty("eventId").GetString() == evt.EventId;
                bool timestampOk = root.TryGetProperty("timestampUtc", out var ts) &&
                                   DateTimeOffset.TryParse(ts.GetString(), out _);
                Check("api: latest returns camelCase schema event", latest.StatusCode == HttpStatusCode.OK && fieldsOk,
                    latestBody);
                Check("api: timestamp is ISO-8601", timestampOk, root.GetProperty("timestampUtc").GetString() ?? "");
            }

            store.Add(SampleEvent("SN-API-2", null));
            var recent = http.GetAsync("/api/v1/results?limit=1").GetAwaiter().GetResult();
            string recentBody = recent.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using (var doc = JsonDocument.Parse(recentBody))
            {
                var root = doc.RootElement;
                bool ok = root.GetProperty("count").GetInt32() == 1 &&
                          root.GetProperty("items")[0].GetProperty("sn").GetString() == "SN-API-2";
                Check("api: recent respects limit and returns newest first", ok, recentBody);
            }

            // SSE stream: subscribe first, then publish a new event over the store.
            using var sseHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            using var sseReq = new HttpRequestMessage(HttpMethod.Get, server.BaseUrl + "/api/v1/events");
            sseReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "t1");
            using var sseResp = sseHttp.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead)
                .GetAwaiter().GetResult();
            Check("api: SSE returns text/event-stream",
                sseResp.StatusCode == HttpStatusCode.OK &&
                sseResp.Content.Headers.ContentType?.MediaType == "text/event-stream",
                sseResp.Content.Headers.ContentType?.ToString() ?? "<none>");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var sseStream = sseResp.Content.ReadAsStreamAsync(cts.Token).GetAwaiter().GetResult();
            store.Add(SampleEvent("EVT-SSE", 9));
            var sb = new StringBuilder();
            byte[] buffer = new byte[2048];
            while (!sb.ToString().Contains("EVT-SSE") && !cts.IsCancellationRequested)
            {
                int read;
                try { read = sseStream.ReadAsync(buffer, cts.Token).AsTask().GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { break; }
                if (read <= 0) break;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
            string streamed = sb.ToString();
            Check("api: SSE pushes new result with event/id framing",
                streamed.Contains("event: result") && streamed.Contains("data: ") && streamed.Contains("\"sn\":\"EVT-SSE\""),
                streamed.Length > 200 ? streamed[..200] : streamed);
        }

        private static void Webhook_AndHub_FanOut()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var captureTask = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using var stream = client.GetStream();
                var data = new MemoryStream();
                byte[] buf = new byte[4096];
                int contentLength = -1;
                int headerEnd = -1;
                while (true)
                {
                    int read = await stream.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                    if (read <= 0) break;
                    data.Write(buf, 0, read);
                    byte[] current = data.ToArray();
                    if (headerEnd < 0)
                    {
                        string text = Encoding.ASCII.GetString(current);
                        headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (headerEnd >= 0)
                        {
                            foreach (string line in text[..headerEnd].Split("\r\n"))
                            {
                                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                    int.TryParse(line["Content-Length:".Length..].Trim(), out contentLength);
                            }
                        }
                    }
                    if (headerEnd >= 0 && contentLength >= 0 && current.Length >= headerEnd + 4 + contentLength)
                        break;
                }
                byte[] all = data.ToArray();
                string head = Encoding.ASCII.GetString(all, 0, Math.Max(0, headerEnd));
                string body = headerEnd >= 0
                    ? Encoding.UTF8.GetString(all, headerEnd + 4, Math.Max(0, all.Length - headerEnd - 4))
                    : "";
                byte[] response = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");
                await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
                return (Head: head, Body: body);
            });

            string auditPath = Path.Combine(Path.GetTempPath(), "vpv-tests", $"audit-{Guid.NewGuid():N}.jsonl");
            var config = new IntegrationConfig
            {
                DeviceId = "hub-device",
                Api = new ApiConfig { Enabled = true, Port = 0, Token = "hub-token" },
                Webhook = new WebhookConfig
                {
                    Url = $"http://127.0.0.1:{port}/inspect",
                    Token = "wh-secret"
                },
                Mqtt = new MqttConfig { Enabled = false },
                Audit = new AuditConfig { Enabled = true, Path = auditPath }
            };
            using var hub = new IntegrationHub(config);
            var evt = SampleEvent("SN-HOOK", 55) with { DeviceId = "hub-device" };
            hub.PublishAsync(evt).GetAwaiter().GetResult();
            hub.WriteAudit("INFO", "hub audit event");

            (string Head, string Body) captured;
            try { captured = captureTask.GetAwaiter().GetResult(); }
            finally { listener.Stop(); }

            Check("webhook: receives POST with bearer token",
                captured.Head.StartsWith("POST /inspect ", StringComparison.Ordinal) &&
                captured.Head.Contains("Authorization: Bearer wh-secret", StringComparison.OrdinalIgnoreCase),
                captured.Head.Split('\n')[0]);
            Check("webhook: body is the inspection event JSON",
                captured.Body.Contains("\"sn\":\"SN-HOOK\"") && captured.Body.Contains("\"workOrderId\":55"),
                captured.Body);

            Check("hub: api server started and exposes URL",
                hub.ApiBaseUrl != null && hub.ApiBaseUrl.StartsWith("http://127.0.0.1:", StringComparison.Ordinal),
                hub.ApiBaseUrl ?? "<null>");
            Check("hub: store holds published result", hub.Store.Latest?.EventId == evt.EventId);
            Check("hub: audit writer active", hub.AuditEnabled && hub.AuditPath == auditPath);

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "hub-token");
            var apiResp = http.GetAsync(hub.ApiBaseUrl + "/api/v1/results/latest").GetAwaiter().GetResult();
            string apiBody = apiResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            Check("hub: api serves the published result",
                apiResp.StatusCode == HttpStatusCode.OK && apiBody.Contains("\"sn\":\"SN-HOOK\""), apiBody);

            hub.Dispose();
            Check("audit: JSONL file written", File.Exists(auditPath), auditPath);
            if (File.Exists(auditPath))
            {
                string[] lines = File.ReadAllLines(auditPath);
                Check("audit: one JSON line per entry", lines.Length >= 1, $"lines={lines.Length}");
                bool parsed = lines.Length >= 1;
                foreach (string line in lines)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        parsed &= doc.RootElement.TryGetProperty("timestampUtc", out _) &&
                                  doc.RootElement.TryGetProperty("level", out _) &&
                                  doc.RootElement.TryGetProperty("message", out _);
                    }
                    catch { parsed = false; }
                }
                Check("audit: each line has timestampUtc/level/message", parsed, lines.FirstOrDefault() ?? "");
                File.Delete(auditPath);
            }
        }

        private static void Mqtt_ConnectPacketCarriesCredentials()
        {
            var config = new MqttConfig
            {
                Host = "broker.local",
                Port = 1883,
                Username = "mqtt-user",
                Password = "mqtt-pass",
                ClientId = "vpv-client"
            };
            byte[] packet = MqttPublisher.BuildConnectPacket(config);
            int pos = 1;
            while (packet[pos] >= 0x80) pos++;
            int body = pos + 1;
            bool protocolOk =
                packet[0] == 0x10 && packet[body] == 0x00 && packet[body + 1] == 0x04 &&
                Encoding.ASCII.GetString(packet, body + 2, 4) == "MQTT" &&
                packet[body + 6] == 0x04;
            Check("mqtt: CONNECT packet type and protocol", protocolOk, $"len={packet.Length}");
            Check("mqtt: CONNECT flags clean-session + username + password",
                packet[body + 7] == 0xC2, $"0x{packet[body + 7]:X2}");
            string text = Encoding.UTF8.GetString(packet);
            Check("mqtt: CONNECT carries client id, username and password",
                text.Contains("vpv-client") && text.Contains("mqtt-user") && text.Contains("mqtt-pass"));

            var anon = new MqttConfig { Host = "h", ClientId = "c" };
            byte[] anonPacket = MqttPublisher.BuildConnectPacket(anon);
            int apos = 1;
            while (anonPacket[apos] >= 0x80) apos++;
            int abody = apos + 1;
            Check("mqtt: anonymous CONNECT uses clean-session only",
                anonPacket[abody + 7] == 0x02, $"0x{anonPacket[abody + 7]:X2}");
        }

        private static void Mqtt_TopicsAndSparkplugPayload()
        {
            var jsonCfg = new MqttConfig { Host = "broker.local", TopicPrefix = "factory/line-a", Protocol = "json" };
            var sparkCfg = new MqttConfig
            {
                Host = "broker.local",
                Protocol = "sparkplug_b", GroupId = "Plant1", EdgeNodeId = "VisionEdge", DeviceId = "Cam1"
            };
            var evt = SampleEvent("EVT-MQTT", 42);
            var jsonPub = new MqttPublisher(jsonCfg);
            var sparkPub = new MqttPublisher(sparkCfg);

            Check("mqtt: JSON topic uses prefix/device/result",
                jsonPub.TopicFor(evt) == "factory/line-a/line-vision-01/result", jsonPub.TopicFor(evt));
            Check("mqtt: Sparkplug topic uses spBv1.0/group/DDATA/edge/device",
                sparkPub.TopicFor(evt) == "spBv1.0/Plant1/DDATA/VisionEdge/Cam1", sparkPub.TopicFor(evt));

            byte[] payload = MqttPublisher.EncodeSparkplugPayload(evt, 7);
            var fields = ParseProtobuf(payload);
            bool tsOk = fields.TryGetValue(1, out var tsList) &&
                        tsList[0] is ulong ts && ts == (ulong)evt.TimestampUtc.ToUnixTimeMilliseconds();
            bool seqOk = fields.TryGetValue(3, out var seqList) && seqList[0] is ulong seq && seq == 7;
            Check("sparkplug: payload timestamp is epoch ms", tsOk);
            Check("sparkplug: payload seq field matches", seqOk);

            var metrics = (fields.TryGetValue(2, out var metricObj) ? metricObj : new List<object>())
                .Cast<byte[]>().Select(ParseProtobuf).ToList();
            string? SnValue(Dictionary<int, List<object>> m) =>
                m.TryGetValue(15, out var v) ? Encoding.UTF8.GetString((byte[])v[0]) : null;
            string? MetricName(Dictionary<int, List<object>> m) =>
                m.TryGetValue(1, out var v) ? Encoding.UTF8.GetString((byte[])v[0]) : null;
            var snMetric = metrics.FirstOrDefault(m => MetricName(m) == "sn");
            var passedMetric = metrics.FirstOrDefault(m => MetricName(m) == "passed");
            var woMetric = metrics.FirstOrDefault(m => MetricName(m) == "workOrderId");
            Check("sparkplug: sn metric is a string", snMetric != null && SnValue(snMetric) == "EVT-MQTT",
                snMetric != null ? SnValue(snMetric) ?? "" : "<missing>");
            Check("sparkplug: passed metric is boolean true",
                passedMetric != null && passedMetric.TryGetValue(14, out var pv) && pv[0] is ulong p && p == 1);
            Check("sparkplug: workOrderId metric is int64 42",
                woMetric != null && woMetric.TryGetValue(11, out var wv) && wv[0] is ulong w && w == 42);
        }

        private static void Mqtt_PublishesToBroker()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var brokerTask = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using var stream = client.GetStream();
                var connect = ReadMqttPacket(stream);
                byte[] connack = { 0x20, 0x02, 0x00, 0x00 };
                await stream.WriteAsync(connack, 0, connack.Length).ConfigureAwait(false);
                var publish = ReadMqttPacket(stream);
                return (Connect: connect, Publish: publish);
            });

            var cfg = new MqttConfig
            {
                Enabled = true,
                Host = "127.0.0.1",
                Port = port,
                Username = "u1",
                Password = "p1",
                ClientId = "vpv-e2e",
                Protocol = "sparkplug_b",
                GroupId = "G1",
                EdgeNodeId = "E1",
                DeviceId = "D1",
                TimeoutMilliseconds = 3000
            };
            var evt = SampleEvent("EVT-MQTT-E2E", 123);
            using var publisher = new MqttPublisher(cfg);
            bool ok = publisher.PublishAsync(evt).GetAwaiter().GetResult();
            var result = brokerTask.GetAwaiter().GetResult();
            listener.Stop();

            Check("mqtt e2e: publish returns true", ok, publisher.LastError ?? "");
            Check("mqtt e2e: first packet is CONNECT", result.Connect.Header == 0x10,
                $"0x{result.Connect.Header:X2}");
            Check("mqtt e2e: second packet is PUBLISH QoS0", result.Publish.Header == 0x30,
                $"0x{result.Publish.Header:X2}");

            byte[] pub = result.Publish.Payload;
            int topicLen = (pub[0] << 8) | pub[1];
            string topic = Encoding.UTF8.GetString(pub, 2, topicLen);
            byte[] payload = pub.Skip(2 + topicLen).ToArray();
            Check("mqtt e2e: sparkplug topic delivered", topic == "spBv1.0/G1/DDATA/E1/D1", topic);

            var fields = ParseProtobuf(payload);
            var metrics = fields.TryGetValue(2, out var m) ? m.Cast<byte[]>().Select(ParseProtobuf).ToList() : new();
            bool hasSn = metrics.Any(metric =>
                metric.TryGetValue(1, out var n) && Encoding.UTF8.GetString((byte[])n[0]) == "sn" &&
                metric.TryGetValue(15, out var v) && Encoding.UTF8.GetString((byte[])v[0]) == "EVT-MQTT-E2E");
            Check("mqtt e2e: sparkplug payload carries sn metric", hasSn, $"metrics={metrics.Count}");
            Check("mqtt e2e: seq increments on first publish",
                fields.TryGetValue(3, out var seq) && seq[0] is ulong s && s >= 1);
        }

        private static void AuditLog_WritesJsonLines()
        {
            string path = Path.Combine(Path.GetTempPath(), "vpv-tests", $"audit-{Guid.NewGuid():N}.jsonl");
            using (var writer = new AuditLogWriter(path))
            {
                Check("audit: path expanded and reported", writer.FilePath == path, writer.FilePath);
                writer.Write("INFO", "first line");
                writer.Write("WARN", "second line");
            }
            try
            {
                string[] lines = File.ReadAllLines(path);
                Check("audit: two entries written", lines.Length == 2, $"lines={lines.Length}");
                using var first = JsonDocument.Parse(lines[0]);
                Check("audit: entry fields and order",
                    first.RootElement.GetProperty("level").GetString() == "INFO" &&
                    first.RootElement.GetProperty("message").GetString() == "first line" &&
                    DateTimeOffset.TryParse(first.RootElement.GetProperty("timestampUtc").GetString(), out _),
                    lines[0]);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        // ---- Protocol helpers used by the tests ---------------------------

        private static Dictionary<int, List<object>> ParseProtobuf(byte[] data)
        {
            var result = new Dictionary<int, List<object>>();
            int pos = 0;
            while (pos < data.Length)
            {
                ulong tag = ReadVarint(data, ref pos);
                int field = (int)(tag >> 3);
                int wire = (int)(tag & 7);
                object value;
                switch (wire)
                {
                    case 0:
                        value = ReadVarint(data, ref pos);
                        break;
                    case 1:
                        ulong fixed64 = 0;
                        for (int i = 0; i < 8; i++) fixed64 |= (ulong)data[pos + i] << (8 * i);
                        pos += 8;
                        value = fixed64;
                        break;
                    case 2:
                        int length = (int)ReadVarint(data, ref pos);
                        value = data.Skip(pos).Take(length).ToArray();
                        pos += length;
                        break;
                    case 5:
                        pos += 4;
                        value = 0UL;
                        break;
                    default:
                        throw new InvalidDataException($"Unsupported protobuf wire type {wire}");
                }
                if (!result.TryGetValue(field, out var list))
                    result[field] = list = new List<object>();
                list.Add(value);
            }
            return result;
        }

        private static ulong ReadVarint(byte[] data, ref int pos)
        {
            ulong value = 0;
            int shift = 0;
            while (pos < data.Length)
            {
                byte b = data[pos++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            return value;
        }

        private static (byte Header, byte[] Payload) ReadMqttPacket(NetworkStream stream)
        {
            int first = stream.ReadByte();
            if (first < 0) throw new EndOfStreamException();
            int multiplier = 1;
            int length = 0;
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0) throw new EndOfStreamException();
                length += (b & 0x7F) * multiplier;
                if ((b & 0x80) == 0) break;
                multiplier *= 128;
            }
            byte[] payload = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(payload, offset, length - offset);
                if (read <= 0) throw new EndOfStreamException();
                offset += read;
            }
            return ((byte)first, payload);
        }
    }
}
