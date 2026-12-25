# System integration guide

Virtual Path Vision exposes inspection results to plant systems through four interfaces that share
one event schema:

```mermaid
flowchart LR
    LINE["ProductionLineService<br/>settled piece (PASS / FAIL)"] --> HUB["IntegrationHub"]
    HUB --> STORE["InspectionResultStore<br/>ring buffer (200)"]
    STORE --> API["Loopback REST + OpenAPI + SSE<br/>127.0.0.1:8099"]
    STORE --> SSE["SSE subscribers"]
    HUB --> HOOK["HTTP Webhook<br/>per event"]
    HUB --> MQTT["MQTT 3.1.1<br/>JSON or Sparkplug B DDATA"]
    LOG["AppLogger"] --> AUDIT["Audit log (JSONL)<br/>background writer"]
```

Nothing in this layer requires a cloud account, broker, or extra NuGet package. Delivery is
**best-effort**: the local REST/SSE store always records the event synchronously, while webhook and
MQTT delivery happen on a background task with one attempt per event. Failures are surfaced through
`IntegrationHub.OnError`, `IntegrationHub.LastError` and the application log; there is no persistent
outbox or retry queue.

---

## 1. Quick start

1. Start the app. With the default configuration the loopback API is listening on
   `http://127.0.0.1:8099`.
2. Check health and the OpenAPI document:

   ```bash
   curl http://127.0.0.1:8099/api/v1/health
   curl http://127.0.0.1:8099/openapi.json
   ```

3. Enable the Production Line card in **Industrial**, configure a source and trigger inspections.
   Every settled piece (after the stability filter) emits one event.
4. Read results:

   ```bash
   curl http://127.0.0.1:8099/api/v1/results/latest
   curl "http://127.0.0.1:8099/api/v1/results?limit=20"
   ```

5. Stream live results:

   ```bash
   curl -N http://127.0.0.1:8099/api/v1/events
   ```

   Example SSE frame:

   ```text
   id: b5cdfdbf0a1b4bdeaefbf6ec1b26924b
   event: result
   data: {"eventId":"b5cdfdbf0a1b4bdeaefbf6ec1b26924b","timestampUtc":"2026-12-20T08:30:15+00:00",...}
   ```

---

## 2. Configuration (`appsettings.json` → `Integration`)

`appsettings.json` is read once at startup; restart the app after edits.

| Key | Default | Description |
|---|---|---|
| `DeviceId` | `""` → machine name | Stable device identifier placed in every event's `deviceId` field |
| `Api.Enabled` | `true` | Start the loopback REST/OpenAPI/SSE server |
| `Api.Port` | `8099` | TCP port on `127.0.0.1`; `0` lets the OS pick a free port (useful for tests) |
| `Api.Token` | `""` | Optional bearer token; when set, all routes except `/api/v1/health` and `/openapi.json` require `Authorization: Bearer <token>` |
| `Webhook.Url` | `""` | Absolute `http://` or `https://` URL; empty disables the webhook |
| `Webhook.Token` | `""` | Optional bearer token sent to the webhook |
| `Mqtt.Enabled` | `false` | Enable the MQTT publisher (also requires a non-empty `Mqtt.Host`) |
| `Mqtt.Host`, `Mqtt.Port` | `""`, `1883` | Broker address/port |
| `Mqtt.UseTls` | `false` | Wrap the connection in TLS with OS certificate validation and SNI |
| `Mqtt.Username`, `Mqtt.Password` | `""` | MQTT credentials; sent only in the CONNECT packet, never logged |
| `Mqtt.ClientId` | `virtual-path-vision` | MQTT client identifier |
| `Mqtt.TopicPrefix` | `factory/vision` | JSON-mode topic prefix |
| `Mqtt.Protocol` | `json` | `json` or `sparkplug_b` |
| `Mqtt.GroupId`, `Mqtt.EdgeNodeId`, `Mqtt.DeviceId` | `VirtualPath`, `Vision`, `Line1` | Sparkplug B identifiers |
| `Mqtt.TimeoutMilliseconds` | `3000` | Connect/read/write timeout per event |
| `Audit.Enabled` | `true` | Write application logs as JSON Lines |
| `Audit.Path` | `%LOCALAPPDATA%/VirtualPathVision/audit.jsonl` | Audit file path; `%ENV%` variables are expanded and parent folders are created |
| `Feasibility.ArtifactsRoot` | `artifacts/feasibility` | Evidence + `feasibility-report.json` output root for `POST /api/v1/feasibility` (relative to the working directory); empty disables artifact files |
| `Feasibility.DefaultSampleCount` | `30` | Synthetic sample count when a feasibility request omits `sampleCount` |

If the API port cannot be bound, the hub records an error and continues with webhook/MQTT/audit.
Invalid webhook URLs or MQTT settings disable only that individual interface.

---

## 3. Event schema (`schemaVersion: "1.0"`)

All transports carry the same camelCase JSON object (`InspectionResultEvent`):

| Field | Type | Notes |
|---|---|---|
| `eventId` | string | New GUID (32 hex chars) per event |
| `timestampUtc` | string | UTC ISO-8601 (`DateTimeOffset`), e.g. `2026-12-20T08:30:15+00:00` |
| `schemaVersion` | string | `"1.0"` |
| `deviceId` | string | `Integration.DeviceId`, fallback machine name |
| `source` | string | Currently `"production-line"` |
| `sn` | string | Workpiece identifier / tracking signature |
| `passed` | boolean | `true` for PASS, `false` for FAIL |
| `verdict` | string | `"PASS"` or `"FAIL"` |
| `stableFrames` | integer | Consecutive agreeing frames required by the stability filter |
| `confidence` | number | Detection confidence (0..1) |
| `defectType` | string \| null | `"visual-nc"` for failed pieces, `null` for passed pieces |
| `defectDesc` | string \| null | Human-readable NG reason for failed pieces |
| `passedCount` | integer | Line passed counter after this piece |
| `failedCount` | integer | Line failed counter after this piece |
| `yieldRate` | number | `passedCount / (passedCount + failedCount)`, 0..1 |
| `workOrderId` | integer \| null | Configured MES work order id (included when MES settings are complete) |

Example:

```json
{
  "eventId": "b5cdfdbf0a1b4bdeaefbf6ec1b26924b",
  "timestampUtc": "2026-12-20T08:30:15+00:00",
  "schemaVersion": "1.0",
  "deviceId": "LINE-VISION-01",
  "source": "production-line",
  "sn": "SN-2026-001",
  "passed": true,
  "verdict": "PASS",
  "stableFrames": 3,
  "confidence": 0.97,
  "defectType": null,
  "defectDesc": null,
  "passedCount": 10,
  "failedCount": 2,
  "yieldRate": 0.8333333333333334,
  "workOrderId": 42
}
```

---

## 4. Loopback REST / OpenAPI / SSE

- Bind address: `127.0.0.1` only (no LAN exposure), no URL ACL or administrator rights needed.
- `GET`, `POST` (feasibility route only) and `OPTIONS` are supported. `OPTIONS` always returns `204`
  with CORS headers (`Access-Control-Allow-Origin: *`, `Access-Control-Allow-Headers: Authorization, Content-Type`,
  `Access-Control-Allow-Methods: GET, POST, OPTIONS`).
- Unknown/unauthenticated routes return JSON error objects: `{ "error": "..." }`.
- Query limits larger than 200 are clamped; recent results are returned newest first.

| Method & path | Auth | Success response |
|---|---|---|
| `GET /api/v1/health` | Public | `{status:"ok", service, version, schemaVersion, timestampUtc}` |
| `GET /openapi.json` or `/api/v1/openapi.json` | Public | OpenAPI 3.0.3 document including the `InspectionResultEvent` schema |
| `GET /api/v1/status` | Bearer if token set | `{status, version, schemaVersion, resultCount, latestEventId, timestampUtc}` |
| `GET /api/v1/results/latest` | Bearer if token set | Latest event object; `404 {"error":"no_results"}` before the first event |
| `GET /api/v1/results?limit=N` | Bearer if token set | `{count, items:[...]}` (default 20, clamped 1..200) |
| `GET /api/v1/events` | Bearer if token set | SSE stream (`text/event-stream`) |
| `POST /api/v1/feasibility` | Bearer if token set | Run quality feasibility validation from a `FeasibilityRequest` body; `200` + `FeasibilityReport` v1 JSON, `X-Feasibility-Id` and `Location` headers; `400`/`413`/`502` JSON errors |
| `GET /api/v1/feasibility?limit=N` | Bearer if token set | `{count, items:[{id, storedAtUtc, report}]}` newest first (default 20, clamped 1..50) |
| `GET /api/v1/feasibility/{id}` | Bearer if token set | Stored `FeasibilityReport` v1 JSON; `404 {"error":"not_found"}` when unknown |

The feasibility endpoints validate synthetic, dataset-folder or live CameraBridge samples and
return reports matching `virtual-path-sim`'s `feasibility-report.v1` contract; request fields,
report semantics, PLC result binding and the multi-camera registry are documented in
[`FEASIBILITY.md`](FEASIBILITY.md). `POST` requests are bounded to 1 MB and the request body is
consumed before auth/route checks so `401`/`405`/`413` responses reach the client cleanly.
Feasibility evidence and `feasibility-report.json` files are written under
`Integration.Feasibility.ArtifactsRoot` (default `artifacts/feasibility`). The WPF **Feasibility**
page shares the same `FeasibilityRunService` (`IntegrationHub.Feasibility`), so runs started from
the UI also show up in `GET /api/v1/feasibility`; if the loopback API is disabled the page uses
an equivalent standalone service built from the same configuration.

SSE details:

- Sends `: connected` immediately, then one `event: result` frame per newly published event with
  `id: <eventId>` and `data: <event JSON>`.
- Sends `: ping` every 15 seconds so intermediaries and clients can detect dead connections.
- Only events published **after** the client subscribes are streamed; use `/api/v1/results` for
  history.
- Slow subscribers have a 64-event bounded buffer that drops the oldest events.
- The endpoint has no TLS and is loopback-only; put a reverse proxy in front if remote access is
  needed.

---

## 5. HTTP webhook

- `POST <Webhook.Url>`, `Content-Type: application/json`, `Accept: application/json`.
- Optional header: `Authorization: Bearer <Webhook.Token>`.
- Body: the event JSON from §3, one request per settled piece.
- Per-request timeout: 5 seconds. Any 2xx response counts as success; non-2xx or network errors are
  logged and recorded in `LastError`.

Example receiver (Python `http.server`):

```python
from http.server import BaseHTTPRequestHandler, HTTPServer
import json

class Handler(BaseHTTPRequestHandler):
    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"]))
        event = json.loads(body)
        print(event["sn"], event["verdict"], event.get("workOrderId"))
        self.send_response(200)
        self.end_headers()

HTTPServer(("127.0.0.1", 9000), Handler).serve_forever()
```

---

## 6. MQTT 3.1.1 and Sparkplug B DDATA

The publisher is implemented directly over TCP/TLS (`MqttPublisher`) and opens one connection per
event:

- CONNECT: protocol level 4 (MQTT 3.1.1), clean session, keep-alive 60 s, optional username/password.
- PUBLISH: QoS 0, no retain. After publishing it sends DISCONNECT and closes the socket.
- The broker must reply with a successful CONNACK (`return code 0`).
- TLS uses the OS trust store and validates the broker hostname; there is no option to skip
  certificate validation.
- Subscriptions, QoS 1/2, retained messages and reconnect backoff are not implemented.

### JSON mode (`Protocol: "json"`)

- Topic: `{TopicPrefix}/{event.deviceId}/result` (slashes and spaces in IDs are replaced with `_`).
- Payload: the complete event JSON from §3, UTF-8.

### Sparkplug B mode (`Protocol: "sparkplug_b"`)

- Topic: `spBv1.0/{GroupId}/DDATA/{EdgeNodeId}/{DeviceId}`.
- Payload: protobuf Sparkplug `Payload` with `timestamp` (event time, Unix milliseconds),
  `seq` (per-publisher counter starting at 1) and `metrics`.
- Metric fields: `name` (1), `timestamp` (3), `datatype` (4), and one value field.

| Metric name | Sparkplug datatype | Value field |
|---|---|---|
| `eventId` | String (12) | `string_value` (15) |
| `deviceId` | String (12) | `string_value` (15) |
| `source` | String (12) | `string_value` (15) |
| `sn` | String (12) | `string_value` (15) |
| `passed` | Boolean (11) | `boolean_value` (14) |
| `verdict` | String (12) | `string_value` (15) |
| `stableFrames` | UInt32 (7) | `int_value` (10) |
| `confidence` | Double (10) | `double_value` (13) |
| `defectType` | String (12), omitted if null | `string_value` (15) |
| `defectDesc` | String (12), omitted if null | `string_value` (15) |
| `passedCount` | UInt32 (7) | `int_value` (10) |
| `failedCount` | UInt32 (7) | `int_value` (10) |
| `yieldRate` | Double (10) | `double_value` (13) |
| `workOrderId` | Int64 (4), omitted if null | `long_value` (11) |

**Scope limitation:** this is a DDATA data-message publisher only. Sparkplug NBIRTH/DBIRTH birth
certificates, DBIRTH/DDATA lifecycle, `bdSeq`, STATE topics and rebirth/command handling are **not**
implemented. If a host application requires full Sparkplug B edge-node compliance, use a gateway or
extend `MqttPublisher`.

---

## 7. Audit log (JSON Lines)

- Source: `AppLogger` entries (the same entries shown in the **Log** panel, including startup,
  connection, MES and integration messages).
- Format: one JSON object per line, UTF-8, appended on a single background writer:

  ```json
  {"timestampUtc":"2026-12-20T07:23:55.7046933+00:00","level":"INFO","message":"..."}
  ```

- Default file: `%LOCALAPPDATA%/VirtualPathVision/audit.jsonl` (override with `Integration.Audit.Path`).
- Disable with `"Audit": { "Enabled": false }`. Rotation/retention is not built in; manage the file
  externally if needed.

---

## 8. MES gateway contract (summary)

The Production Line card also reports each settled piece directly to
[virtual-path-mes](https://github.com/Virtual-Path/virtual-path-mes) when gateway URL, work order
ID, username and password are all filled in.

| Step | Request |
|---|---|
| Login | `POST /api/auth/login` with `{"username","password"}` → `Result<Map>` where `data.token` is the JWT; cached in memory and sent as `Authorization: Bearer <JWT>` |
| Expiry | On `401`, the client logs in again once and replays the request; a second `401` is rejected without looping |
| Rate limit | Failed login (4xx) starts a 15-second cooldown to avoid the gateway's 5/min/IP login limit |
| Create record | `POST /api/quality/record` with `CreateQualityRecordDTO` fields (`sn`, required `workOrderId`, `checkType` default `IPQC`, `checkResult` `PASSED`/`FAILED`, optional `defectType`/`defectDesc`/`workOrderNo`/`remark`); returns `Result<Long>` record id |
| Finish | `POST /api/quality/record/{id}/pass` or `POST /api/quality/record/{id}/fail?reason=...` |

- `workOrderId` is mandatory (`@NotNull` in the MES DTO); leaving it empty keeps reporting local.
- `checkType` must be one of `IPQC|FQC|OQC|巡检|首检|终检`.
- Business failures return HTTP 200 with `code != 200`; these are rejected without retry. Only 5xx
  and network failures enter the retry queue.
- Passwords and JWTs live in memory only and are never written to `appsettings.json`, audit logs or
  application logs. The MES demo accounts (`admin/admin123`, `wangwu/admin123`) must be changed in
  production; the account needs `quality:create`.

End-to-end connectivity against a running MES stack has not been verified in CI; the flow is
covered by headless tests with a fake gateway.

---

## 9. Security notes

- The local API binds `127.0.0.1` only and has no TLS. Set `Api.Token` if other local users or
  processes share the machine and should not read results.
- The API token, webhook token and MQTT password are read from `appsettings.json` if configured
  there; restrict file permissions on shared machines. MES credentials are entered in the UI and
  stay in memory.
- Webhook/MQTT failures and HTTP responses are logged without secrets; the MQTT publisher's
  `LastError` contains only network/protocol error text.
- Audit logs contain application messages, which may include file paths, workpiece IDs and gateway
  response bodies. Treat the audit file as production data.

---

## 10. Compatibility matrix

| Area | Implemented | Not implemented |
|---|---|---|
| Results API | Loopback REST, OpenAPI 3.0.3, SSE, optional bearer token | TLS, remote binding, WebSocket, write/command endpoints |
| Event delivery | Webhook, MQTT 3.1.1 QoS 0 JSON, Sparkplug B DDATA protobuf | Retry/outbox persistence, QoS 1/2, Sparkplug NBIRTH/DBIRTH/STATE |
| Audit | JSON Lines file via background writer | Rotation, Windows Event Log, Syslog, OpenTelemetry |
| MES | Login/JWT refresh, workOrderId, create/pass/fail | Live end-to-end verification against running MES stack |
| OPC UA | Client username/password, security policy/mode, batch read, subscription | OPC UA **Server** (requires `OPCFoundation.NetStandard.Opc.Ua.Server`, not referenced) |
| PLC / Modbus | Modbus TCP U16/U32/F32 + 4 byte orders + batch; Modbus RTU; `ModbusTcpPlcClient` (`IPlcClient`) for recipe/alarm/result-binding over Modbus TCP with a real NModbus slave loopback test; S7 (CPU selectable) | EtherNet/IP, PROFINET, MC Protocol, FINS, ADS, SECS/GEM; live hardware / serial RTU validation |
| Cameras | UVC/OpenCV index, RTSP/RTMP/HTTP URL, image-sequence replay | GenICam/GigE Vision/USB3 Vision, ONVIF, RealSense/OpenNI |
| AI / 3D | ONNX YOLO with sidecar manifest + OpenCV backend/target; PLY/PCD/OBJ/STL import, PLY/PCD/OBJ/STL export, OpenCV/ROS camera_info YAML | TensorRT/Triton serving (local), glTF, ROS 2 native transport |
| Cloud services | Multi-provider object storage (AWS S3 / Aliyun OSS / Tencent COS / Huawei OBS / R2 / B2 / Spaces / Wasabi / GCS S3 / MinIO / Azure Blob SAS), alert push (DingTalk/WeCom/Feishu/Slack/Teams/generic), KServe v2/Triton + generic JSON inference | Live provider verification in CI; built-in detection/segmentation output decoding (classification top-1 only) |

### Verification status

- Covered by headless tests (`IntegrationTests`, `InteropTests`, `CloudTests`, `ProductionLineTests`): REST routes,
  auth, OpenAPI, SSE framing, webhook delivery, MQTT CONNECT/PUBLISH wire format, Sparkplug B
  decoding, audit JSONL, stream URL parsing, image sequence, recording codec order, Modbus 32-bit
  order round-trips, OPC UA security config validation, AI manifest parsing, PLY/PCD/OBJ/STL
  round-trips, calibration YAML, cloud storage catalog/Azure upload-list-health, alert push
  payloads/signatures and KServe v2 / generic JSON inference parsing.
- Also loopback-verified: `ModbusLoopbackTests` (37 assertions) runs `ModbusTcpPlcClient`/`PlcResultPublisher`
  and `ModbusTcpDriver` against an in-process NModbus TCP slave over a real loopback TCP socket
  (verdict coils, ready latch, order/SN holding registers, recipe/alarm coexistence); `CameraBridgeLoadTests`
  and `UiSmokeTests` cover soak/load and off-screen WPF runtime respectively. See
  [`FEASIBILITY.md`](FEASIBILITY.md) and [`PLC_PROTOCOL.md`](PLC_PROTOCOL.md).
- Not exercised against real deployments in CI: live MQTT brokers, secure OPC UA servers, real MES
  stack, real cameras/PLC hardware, and live cloud storage / alert / inference providers (see
  [`CLOUD.md`](CLOUD.md)).
