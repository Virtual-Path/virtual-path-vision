# Feasibility validation, CameraBridge adapter, PLC result binding and multi-camera registry

This guide covers the M7 layer of VirtualPathVision: a live CameraBridge HTTP adapter,
quality feasibility validation against the shared `feasibility-report.v1` contract,
inspection-verdict binding to PLC points, multi-camera registration/routing, and the WPF
panels that expose them (`质量可行性` / `多相机` / PLC result-binding dialog). The core
logic is headless-testable and verified against local fake HTTP/TCP endpoints and the
in-memory PLC simulator, plus a **real in-process NModbus TCP slave loopback** for PLC result
binding; the adapter and live feasibility path are additionally validated against the **real**
`VirtualPathCore.CameraBridge --serve` process from the sibling `virtual-path-core` repository
(`LiveCameraBridgeTests`, `CameraBridgeLoadTests`, `scripts/verify-live-camerabridge.ps1`,
`scripts/verify-camerabridge-load.ps1`), and the WPF panels/dialogs/`MainWindow` are exercised
off-screen on an STA thread with the real `App.xaml` resources and theme (`UiSmokeTests`).
No NuGet additions (NModbus was already referenced), no hardware, no broker.

```mermaid
flowchart LR
    CORE["Virtual-Path-Core<br/>CameraBridge /cam1/*"] --> CLIENT["CameraBridgeClient<br/>intrinsics · depth PNG · JPEG · MJPEG"]
    CLIENT --> MANAGER["MultiCameraManager<br/>CameraRegistry (JSON persistence)"]
    CLIENT --> VALIDATOR["FeasibilityValidator<br/>synthetic / dataset / live samples"]
    DATA["VirtualPathVision.Inspection<br/>DefectDetector · InspectionAgent<br/>SyntheticDataset"] --> VALIDATOR
    VALIDATOR --> REPORT["FeasibilityReport v1<br/>+ evidence + feasibility-report.json"]
    REPORT --> API["LocalApiServer<br/>POST/GET /api/v1/feasibility"]
    VERDICT["PASS / NG / RECHECK"] --> PUB["PlcResultPublisher<br/>InspectionPlcBinding"]
    PUB --> PLC["IPlcClient<br/>InMemory / S7 / Modbus RTU / Modbus TCP"]
```

| Area | Code | Test suite |
|---|---|---|
| CameraBridge adapter | `VirtualPathVision/CameraBridge/` | `CameraBridgeTests` (102 assertions) |
| Feasibility validation + REST | `VirtualPathVision/Feasibility/`, `Integration/LocalApiServer.cs` | `FeasibilityTests` (139 assertions) |
| PLC result binding | `VirtualPathVision/Industrial/Plc/InspectionPlcBinding.cs`, `PlcResultPublisher.cs` | `PlcResultBindingTests` (48 assertions) |
| PLC result binding over Modbus TCP (real loopback) | `Industrial/Plc/ModbusPlcMapping.cs`, `ModbusTcpPlcClient.cs`, `ModbusRtuPlcClient.cs` | `ModbusLoopbackTests` (37 assertions; in-process NModbus TCP slave over a real TCP socket) |
| Multi-camera management | `VirtualPathVision/MultiCamera/` | `MultiCameraTests` (64 assertions) |
| Live Core CameraBridge validation | real `VirtualPathCore.CameraBridge --serve` child process | `LiveCameraBridgeTests` (20 assertions; skip-style passes when Core/GL is unavailable) |
| CameraBridge sustain / multi-camera load | `CameraBridgeClient` + `MultiCameraManager` | `CameraBridgeLoadTests` (17 assertions: real Core soak default 45 s + 4 fake cameras × 20 s; soak skip-style when Core/GL is unavailable) |
| WPF panel logic (view-models) | `FeasibilityPanelController`, `PlcResultBindingController`, `MultiCameraPanelController` | `UiControllersTests` (58 assertions) |
| WPF views (STA runtime smoke) | `FeasibilityPanel`, `MultiCameraPanel`, `PlcResultBindingWindow`, `MainWindow` with real `App.xaml` resources/theme | `UiSmokeTests` (20 assertions; off-screen windows, EN + 中文, real button handlers; skip-style pass only if WPF cannot initialize) |

---

## 1. CameraBridge live source adapter

Virtual-Path-Core's `VirtualPathCore.CameraBridge` serves one virtual camera on
`127.0.0.1:8080` by default (see the Core `docs/camerabridge-api.md`):

| Endpoint | Content-Type | Meaning |
|---|---|---|
| `GET /cam1` | `multipart/x-mixed-replace; boundary=vpframe` | Continuous MJPEG stream; each part is a JPEG with `Content-Length` |
| `GET /cam1/rgb` | `image/jpeg` | One-shot JPEG frame aligned with `/cam1/depth` |
| `GET /cam1/depth` | `image/png` | One-shot 16-bit greyscale PNG, row-major, pixel = camera-space Z in **mm** (`0` = invalid/background) |
| `GET /cam1/intrinsics` | `application/json` | `width, height, fx, fy, cx, cy, near, far, depthUnit:"mm", depthScale, camera{position,front,right,up}` |

`CameraBridgeClient` wraps these endpoints with `System.Net.Http` and `System.Text.Json`
only:

```csharp
using VirtualPathVision.CameraBridge;

using var client = new CameraBridgeClient(new CameraBridgeOptions
{
    BaseUrl = "http://127.0.0.1:8080",
    CameraId = "cam1",
    RequestTimeout = TimeSpan.FromSeconds(5),
    MaxRetries = 3,
    RetryBaseDelay = TimeSpan.FromMilliseconds(200),   // exponential: 200, 400, 800 ms
    MaxRetryDelay = TimeSpan.FromSeconds(5),
    MaxStreamReconnects = 3,
    PairDepthOnStream = true
});
client.StatusChanged += s => Console.WriteLine($"{s.State} frames={s.FramesReceived} retries={s.Retries} error={s.LastError}");

CameraBridgeIntrinsics intr = await client.GetIntrinsicsAsync();      // validates the JSON contract
DepthFrame depth = await client.GetDepthAsync();                     // 16-bit PNG -> mm floats
byte[] jpeg = await client.GetRgbJpegAsync();
CameraFrame frame = await client.CaptureFrameAsync();                // intrinsics + depth + RGB + ColorFrame

await foreach (CameraFrame live in client.OpenMjpegStreamAsync(ct))  // MJPEG -> paired CameraFrame
{
    // live.RgbJpeg, live.Depth (mm), live.Intrinsics, optional live.Color, live.Sequence, live.TimestampUtc
}
```

### Behaviour

- **Intrinsics** — `CameraBridgeIntrinsics.Parse` requires positive integer `width`/`height`,
  positive `fx`/`fy`, numeric `cx`/`cy`, `depthUnit = "mm"` and positive `depthScale`; it maps
  `camera.{position,front,right,up}` and tolerates the optional `model`, `focalLengthMm`,
  `workingDistanceMm` fields when a bridge/fixture supplies them. `ToCameraIntrinsics()`
  returns the Vision3D pinhole struct.
- **Depth PNG** — `CameraBridgeImageCodec.DecodeDepthPng` accepts only 16-bit single-channel
  PNGs (`CV_16UC1`) and converts them to a Vision3D `DepthFrame` in millimetres; 8-bit or
  undecodable payloads fail immediately with a non-transient `CameraBridgeException`.
- **RGB** — `DecodeColor` returns tightly packed RGB bytes in a Vision3D `ColorFrame`.
- **MJPEG parsing** — `MjpegMultipartReader` is an incremental parser for
  `multipart/x-mixed-replace`: boundary parameter (quoted or not), preamble, CRLF/LF line
  endings, `Content-Length`-delimited parts (yielded as soon as the body is read) and
  boundary-delimited parts, closing `--boundary--`. `ParseBoundary` extracts the token.
- **Pairing** — `CaptureFrameAsync` requests intrinsics, depth and (optionally) RGB from the
  same rendered frame; `OpenMjpegStreamAsync` pairs every streamed JPEG with a fresh depth PNG
  (`PairDepthOnStream`), caches intrinsics and refreshes them every
  `IntrinsicsRefreshInterval` frames (`0` = only on connect), and optionally decodes RGB
  (`DecodeRgbOnStream`). Each frame carries `CameraId`, per-enumeration `Sequence`,
  `TimestampUtc`, `RgbJpeg`, `Depth`, `Intrinsics` and `Color`.
- **Retry / backoff** — one-shot calls retry transient failures (network errors, timeouts,
  HTTP 408/425/429/5xx) with exponential backoff `RetryBaseDelay * factor^(n-1)` capped at
  `MaxRetryDelay`; other 4xx and payload-contract errors are not retried. The stream reconnects
  on drop, stall (`StreamReadTimeout` without data) or retryable HTTP status up to
  `MaxStreamReconnects` consecutive failures, after which the enumeration ends.
- **Status** — `Status` is an immutable snapshot `{ State, LastFrameUtc, LastConnectedUtc,
  FramesReceived, Retries, LastError }`; `State` is `Disconnected` → `Connecting` →
  `Connected` ↔ `Reconnecting` → `Error`. `StatusChanged` fires on every transition.
  `OpenMjpegStreamAsync` ending in `Error` leaves the reason in `LastError`; cancellation and
  disposal end it quietly.
- **Cancellation / disposal** — caller tokens cancel promptly (no further retry); `Dispose`
  cancels in-flight streams/requests, disposes an owned `HttpClient`, sets `Disconnected`, and
  later calls throw `ObjectDisposedException`.
- **Base URL** — `http://host:port`, `http://host:port/` and `http://host:port/cam1` all
  normalize to the same base; `CameraId` must be a single path segment.
- **Transport compatibility with Core's hand-rolled server** — `VirtualPathCore.CameraBridge`'s
  `MjpegServer` is a minimal `TcpListener` server that reads only the first request line, writes
  the response and closes the socket while the rest of the HTTP request headers are still unread.
  On Windows that close sends a TCP RST which can discard the still-buffered body, so .NET's
  `HttpClient` fails with "Error while copying content to a stream" on most `/cam1/depth` and
  `/cam1/rgb` requests (curl usually wins the race; .NET does not). `CameraBridgeClient` therefore
  detects a truncated/aborted `HttpClient` response (an `HttpRequestException` that is not a
  connect error), retries the same GET with a bare request line (`GET <path> HTTP/1.0\r\n`, which
  leaves nothing unread so the server closes with a clean FIN) and remembers that preference for
  later one-shot calls (`CameraBridgeHttpTransport`, in `CameraBridge/CameraBridgeHttpTransport.cs`).
  Standard HTTP servers (the fake bridge in tests, Kestrel, nginx, …) keep using the normal
  `HttpClient` path and never enter the fallback; injected `HttpClient`s and `https` URLs are
  unchanged. The MJPEG stream always uses `HttpClient` (the connection stays open while streaming,
  so the early close does not apply).

---

## 2. Quality feasibility validation

`FeasibilityValidator.ValidateAsync(FeasibilityRequest)` evaluates a labelled sample set with
the surface-defect inspection pipeline and produces a `FeasibilityReport` matching
`virtual-path-sim/contracts/schemas/feasibility-report.v1.schema.json` exactly. The schema and
example fixture are copied into `VirtualPathVision.Tests/contracts/` (source noted in its
`README.md`) and every generated report is validated against the copied schema in tests.

### 2.1 Request (`FeasibilityRequest`, camelCase JSON)

| Field | Type | Default | Meaning |
|---|---|---|---|
| `scenarioId` | string? | — | Scenario identifier (≤ 128 chars) |
| `productId` | string? | — | Product identifier (≤ 128 chars) |
| `defectSpec.defectTypes` | string[]? | `scratch, spot, stain` | Defect matrix; synthetic names map to shapes (scratch/crack/line, stain/smudge/blob, otherwise spot) |
| `defectSpec.minSizeMm` / `maxSizeMm` | number? | `0.5` / `2.0` | Physical size range; synthetic defects cycle through `{min, (min+max)/2, max}` size classes |
| `algorithmProfile` | string? | `surface-defect-v1+agentic-recheck` | Recorded in the report; contains `agentic` → run `InspectionAgent` (Reject/Quarantine = detected), otherwise `DefectDetector` (NG = detected) |
| `sampleCount` | integer? | synthetic `30`, dataset all, live `10` | Synthetic: number to generate. Dataset: evaluate only the first N labels. Live: frames to capture. `0` evaluates nothing |
| `seed` | integer? | `42` | Deterministic synthetic generator / sample seeds |
| `cameraSource.type` | string? | inferred | `synthetic`, `dataset` or `cameraBridge` (case-insensitive aliases accepted); inferred from `datasetDir`/`baseUrl`, else synthetic |
| `cameraSource.baseUrl` | string? | — | CameraBridge base URL for live capture (alias: top-level `cameraBaseUrl`) |
| `cameraSource.datasetDir` | string? | — | Labelled dataset folder (alias: top-level `syntheticDatasetDir`) |
| `cameraSource.frameCount` | integer? | `sampleCount` or `10` | Live frames to capture |
| `cameraSource.labels` | string[]? | — | Ground truth per live frame index (`good` or a defect type); empty/missing entries are unlabelled |
| `minDetectionRate` | number? | `0.9` | Acceptance threshold (0..1) |
| `maxFalsePositiveRate` | number? | `0.05` | Acceptance threshold (0..1) |
| `cameraSpec` | object? | — | Optional `{model, focalLengthMm, workingDistanceMm, resolution}` merged into the report (live intrinsics supply missing fields) |

Request validation errors raise `FeasibilityValidationException` with a machine-readable
`Code` (`invalid_request`, `dataset_not_found`, `dataset_labels_missing`,
`dataset_labels_invalid`, `camera_bridge_error`), mapped to HTTP 400 (502 for CameraBridge
errors) by the REST API.

### 2.2 Report (`FeasibilityReport`, contract v1)

Required fields: `schemaVersion` (`"1.0"`), `feasible`, `sampleCount`, `defectTypeBreakdown[]`
(`defectType`, `total`, `detected`), `algorithmProfile`, `generatedAt` (UTC ISO-8601 ending in
`Z`). Optional fields (omitted from JSON when null): `scenarioId`, `productId`,
`detectionRate` (0..1), `falsePositiveRate` (0..1), `minDefectSizeMm` (≥ 0), `cameraSpec`
(`model`, `focalLengthMm`, `workingDistanceMm`, `resolution[2]`), `evidenceRefs[]`, `notes`.
No additional properties are emitted.

Example (`artifacts/feasibility/<run>/feasibility-report.json`):

```json
{
  "schemaVersion": "1.0",
  "feasible": true,
  "scenarioId": "scn_inspection_line",
  "productId": "p_A",
  "sampleCount": 40,
  "detectionRate": 1,
  "falsePositiveRate": 0,
  "minDefectSizeMm": 0.5,
  "defectTypeBreakdown": [
    { "defectType": "scratch", "total": 10, "detected": 10 },
    { "defectType": "spot", "total": 10, "detected": 10 },
    { "defectType": "stain", "total": 10, "detected": 10 }
  ],
  "algorithmProfile": "surface-defect-v1",
  "cameraSpec": { "resolution": [640, 480] },
  "evidenceRefs": ["artifacts/feasibility/scn_inspection_line-20261225-080000-a1b2c3/samples/0001-scratch.png"],
  "notes": "Synthetic samples generated deterministically (seed=123, 20 px/mm, 40 requested). Evaluated 40 sample(s): 30 defect, 10 clean; acceptance minDetectionRate=0.9, maxFalsePositiveRate=0.05.",
  "generatedAt": "2026-12-25T08:00:00Z"
}
```

### 2.3 Metrics and decisions

| Metric | Definition |
|---|---|
| `sampleCount` | Labelled samples actually evaluated (unlabelled live frames and skipped missing files excluded) |
| `detectionRate` | detected defect samples / all defect samples; `null` (omitted) when there are no defect samples. Defect = any finding (`IsNg`; agentic profiles count Reject + Quarantine, not Pass/Escalate) |
| `falsePositiveRate` | flagged clean samples / all clean samples; `null` when there are no clean samples |
| `defectTypeBreakdown` | per declared/encountered defect type totals and detections. Explicit `defectTypes` keep their order and include zero-total types once samples exist; otherwise only encountered types are listed |
| `minDefectSizeMm` | smallest size class (rounded to 4 decimals) whose per-class detection rate reaches `minDetectionRate`; `null` when no class qualifies or samples carry no `sizeMm` |
| `feasible` | `true` only if at least one defect **and** one clean sample were evaluated, `detectionRate >= minDetectionRate` and `falsePositiveRate <= maxFalsePositiveRate` (inclusive, 1e-12 tolerance) |

Rates are rounded to 6 decimals in the report; feasibility uses the raw ratios. Empty,
defect-only or clean-only sample sets are **not errors**: they yield `feasible=false`, null
rates where unmeasured, and explanatory `notes`.

### 2.4 Sample sources

1. **Synthetic (default)** — `SyntheticFeasibilityGenerator` renders deterministic 640×480
   grayscale images (bright 400×300 workpiece on a dark background, deterministic sensor noise
   σ=3.5, seeded jitter). A plan allocates ~25 % clean samples and spreads the rest over the
   defect types and the size classes `{min, mid, max}` (round-robin: 5 per type per class for
   30 defects / 2 types). Defects are drawn dark at `sizeMm × PixelsPerMm` pixels (default
   `20 px/mm`): scratch = 3-px line, spot = filled circle, stain = blurred ellipse. The same
   request yields pixel-identical images. With real detector profiles, default-sized samples
   (0.5–2.0 mm) are detected with zero false positives on clean parts.
2. **Dataset folder (`dataset`)** — the same layout used by `SyntheticDataset` and
   `EvaluationRunner`, extended with two optional label fields:

   ```text
   <datasetDir>/
     labels.jsonl         one JSON object per line:
                          { "file": "images/0000.png", "label": "scratch",
                            "bbox": [x,y,w,h]?, "seed": 42?,
                            "defectType": "scratch"?, "sizeMm": 1.2? }   // defectSizeMm accepted as alias
     images/0000.png ...  8-bit PNG/JPEG (read as grayscale)
     manifest.json?       optional { "width", "height" } fallback for cameraSpec.resolution
   ```

   `label = "good"` (case-insensitive) is clean; anything else is a defect whose type is
   `defectType` if present, else `label`. `sizeMm` is optional (feeds `minDefectSizeMm`).
   Labels without `sizeMm`/`defectType` — e.g. folders produced by `SyntheticDataset.Generate`
   — work unchanged. Missing/unreadable images are skipped and counted in `notes`.
   `sampleCount` limits evaluation to the first N labels.
3. **Live CameraBridge (`cameraBridge`)** — `FeasibilityValidator` creates a
   `CameraBridgeClient` (or uses the injected factory), reads `/cam1/intrinsics`, then for each
   frame fetches `/cam1/depth` + `/cam1/rgb` and saves the JPEG as evidence. `cameraSource.labels[i]`
   labels frame `i`; unlabelled frames are captured as evidence but excluded from metrics.
   `cameraSpec` is filled from the intrinsics (`model`, `focalLengthMm`,
   `workingDistanceMm`, `resolution`). If no labels are supplied the report has
   `sampleCount = 0`, `feasible = false` and a note explaining that ground truth is required.
   Unreachable bridges raise `camera_bridge_error`.

### 2.5 Artifacts and evidence

When `FeasibilityOptions.ArtifactsRoot` is non-empty (default `artifacts/feasibility`,
configurable in `Integration.Feasibility.ArtifactsRoot`), each run creates
`<ArtifactsRoot>/<runId>-<yyyyMMdd-HHmmss>-<6 hex>/` containing:

- `samples/NNNN-<label>.png|jpg` — evaluated sample images (dataset/synthetic PNG, live RGB
  JPEG), capped at `MaxEvidenceRefs` (200); listed in `evidenceRefs` (relative to the process
  working directory when inside it, otherwise absolute, forward slashes);
- `feasibility-report.json` — indented UTF-8 report JSON identical to the returned report.

Empty `ArtifactsRoot` disables files and leaves `evidenceRefs` empty.

### 2.6 Detector hooks

The default detector is `VirtualPathVision.Inspection.DefectDetector` (or `InspectionAgent`
when the profile contains `agentic`). Tests inject a `FeasibilityDetector` delegate
`(Mat frame, FeasibilitySampleDescriptor sample) -> FeasibilityDetection(Detected,
DefectClass, Score)` to verify aggregation and threshold mathematics deterministically
without depending on pixel content.

---

## 3. REST API

The loopback server (`LocalApiServer`, default `http://127.0.0.1:8099`, optional bearer token
`Integration.Api.Token`) now accepts `POST` in addition to `GET`/`OPTIONS`. All feasibility
routes require the bearer token when one is configured.

| Method & path | Response |
|---|---|
| `POST /api/v1/feasibility` | Body = `FeasibilityRequest` JSON (≤ 1 MB). `200` + `FeasibilityReport` JSON, `X-Feasibility-Id: <id>` and `Location: /api/v1/feasibility/<id>` headers. `400 {"error":"invalid_json"\|"invalid_request"\|"dataset_not_found"\|"dataset_labels_missing"\|"dataset_labels_invalid","message":...}`, `401`, `413`, `502 {"error":"camera_bridge_error"}` |
| `GET /api/v1/feasibility?limit=N` | `{ "count": n, "items": [ { "id", "storedAtUtc", "report": FeasibilityReport } ] }`, newest first; `limit` default 20, clamped 1..50 |
| `GET /api/v1/feasibility/{id}` | Stored `FeasibilityReport` JSON unchanged, or `404 {"error":"not_found"}` |

The run id is server-assigned (`Guid` 32 hex) and never added to the report body, so the
stored and returned report stays strictly contract-v1. The in-memory `FeasibilityReportStore`
keeps the newest 50 runs. `POST` consumes/bounds the request body before auth/route checks so
early `401`/`405`/`413` responses are delivered cleanly to the client. `OPTIONS` still returns
`204` with `Access-Control-Allow-Methods: GET, POST, OPTIONS` and exposes `Location` /
`X-Feasibility-Id`.

Configuration (`appsettings.json` → `Integration.Feasibility`):

| Key | Default | Meaning |
|---|---|---|
| `ArtifactsRoot` | `artifacts/feasibility` | Evidence/report output root passed to `FeasibilityValidator` (relative to the process working directory); empty disables artifacts |
| `DefaultSampleCount` | `30` | Synthetic sample count when a request omits `sampleCount` |

```bash
curl -s -X POST http://127.0.0.1:8099/api/v1/feasibility \
  -H "Content-Type: application/json" \
  -d '{"scenarioId":"scn_inspection_line","productId":"p_A","defectSpec":{"defectTypes":["scratch","spot","stain"],"minSizeMm":0.5,"maxSizeMm":2.0},"algorithmProfile":"surface-defect-v1","sampleCount":40,"seed":123,"minDetectionRate":0.9,"maxFalsePositiveRate":0.05}'

curl -s http://127.0.0.1:8099/api/v1/feasibility?limit=5
curl -s http://127.0.0.1:8099/api/v1/feasibility/<id>
```

`/openapi.json` documents `/api/v1/feasibility`, `/api/v1/feasibility/{id}` and the
`FeasibilityRequest` / `FeasibilityReport` schemas. `IntegrationHub` creates the
`FeasibilityRunService` automatically when the API is enabled (`hub.Feasibility`).

---

## 4. PLC result binding

`InspectionPlcBinding` maps an `InspectionVerdict` (`Pass`, `Ng`, `Recheck`) to PLC points
and optionally carries order id / SN words. `PlcPoint` is a protocol-neutral address usable
with any `IPlcClient` (in-memory simulator, S7, Modbus RTU):

- `PlcPoint.Bit(byteOffset, bitOffset)` → `M<byte>.<bit>` (e.g. `PlcPoint.Bit(20, 2)` = M20.2)
- `PlcPoint.Word(block, wordIndex)` → `DB<block>.DBW<index>` (e.g. `PlcPoint.Word(3, 0)`)

### Default memory map (disjoint from the DB1/DB2/M10 handshake)

| Signal | Point | Notes |
|---|---|---|
| PASS | M20.0 | exactly one verdict bit is active after a publish |
| NG | M20.1 | |
| RECHECK | M20.2 | |
| Result ready latch | M20.3 | cleared before writing, set after all points are stable (`ResultReadyBit = null` to disable) |
| Order id low/high | unset by default | optional `OrderIdLowWord` / `OrderIdHighWord` (`PlcPoint.Word`), 16 or 32 bits |
| SN words | unset by default | optional `SnWordStart` + `SnWordCount` (default 8 → up to 16 ASCII chars) |

`PlcResultPublisher.Publish(verdict, orderId?, sn?)` / `PublishAsync(...)`:

1. auto-connects the client if disconnected;
2. clears the ready latch (if configured);
3. writes the three verdict bits so exactly the matching one is `1`;
4. writes order id words (low, high) and the SN word range — zeroed when absent, so stale
   values never survive; SN is packed two ASCII characters per word (high byte first, zero
   padded, truncated to capacity, non-ASCII → `?`);
5. sets the ready latch and reads everything back, returning
   `PlcPublishedResult { Verdict, OrderId, Sn, WriteOperations, Readback: PlcResultReadback
   { Verdict?, PassBit, NgBit, RecheckBit, Ready, OrderId?, Sn? }, WrittenAtUtc }`.

`ReadResult()` returns the same readback without writing (`Ready` is `true` when no latch bit
is configured). Calls are serialised by a single-flight gate, so concurrent publishes always
leave exactly one verdict bit active. `InspectionVerdictExtensions` converts to/from wire
strings (`PASS`/`NG`/`RECHECK`, aliases `ok`, `fail`, `reject`, `review`, `quarantine`).

```csharp
using var plc = new InMemoryPlcClient();
plc.SeedBlock(3, new ushort[16]);                 // DB3 must exist on the PLC / simulator
var binding = new InspectionPlcBinding
{
    OrderIdLowWord = PlcPoint.Word(3, 0),
    OrderIdHighWord = PlcPoint.Word(3, 1),
    SnWordStart = PlcPoint.Word(3, 2),
    SnWordCount = 8
};
var publisher = new PlcResultPublisher(plc, binding);
PlcPublishedResult result = publisher.Publish(InspectionVerdict.Ng, orderId: 42, sn: "SN-2026-001");
// result.Readback.Verdict == Ng, OrderId == 42, Sn == "SN-2026-001", Ready == true
```

Binding validation rejects duplicate or non-bit verdict points, non-word order/SN points,
an `OrderIdHighWord` without `OrderIdLowWord`, overlapping order/SN ranges and
`SnWordCount` outside 1..64. The binding uses only memory bytes ≥ 20 and optional DB blocks,
so it coexists with `PlcRecipeController` (DB1 recipe, DB2 alarms, M10 handshake) on the same
client.

### 4.1 Modbus address mapping, Modbus TCP adapter and real loopback test

`ModbusPlcMapping` (shared by `ModbusRtuPlcClient` and `ModbusTcpPlcClient`) converts the
protocol-neutral `IPlcClient` blocks/bits to Modbus addresses:

| PLC point | Modbus area | Default address |
|---|---|---|
| DB1 recipe words (`Word(1, start)`) | holding registers | `RecipeRegisterBase + start` → 0..15 |
| DB2 alarm words (`Word(2, start)`) | holding registers | `AlarmRegisterBase + start` → 100..107 |
| DB3+ data blocks (`Word(3+, start)` — e.g. order-id / SN words) | holding registers | `DataBlockRegisterBase + (block - 3) * DataBlockRegisterStride + start` → DB3 at 200+, stride 100 |
| memory bits (`Bit(byte, bit)`, e.g. M20.0) | coils | `CoilBase + byte * 8 + bit` → 1000.. (M20.0 = 1160) |

`ModbusTcpPlcClient : IPlcClient` (`Industrial/Plc/ModbusTcpPlcClient.cs`, options
`ModbusTcpPlcClientOptions { Ip, Port, UnitId, TimeoutMilliseconds, RecipeRegisterBase,
AlarmRegisterBase, DataBlockRegisterBase, DataBlockRegisterStride, CoilBase }`) is an NModbus TCP
master over a real `TcpClient`: connect is bounded by `TimeoutMilliseconds` (returns `false` +
`State = Failed` + `OnError` on failure, never throws except caller cancellation), NModbus
transport read/write timeouts are set explicitly (NModbus defaults to infinite), every read/write
is serialised under one lock, and it implements the same `ReadBlock` / `WriteBlock` / `ReadBit` /
`WriteBit` contract as the other adapters. It plugs directly into `PlcResultPublisher` and
`PlcRecipeController`.

`ModbusLoopbackTests` (37 assertions) starts a **real in-process NModbus TCP slave**
(`ModbusFactory.CreateSlaveNetwork(TcpListener)` + `CreateSlave(unitId, DefaultSlaveDataStore)`
on `127.0.0.1:0`) and verifies over the wire:

- PASS / NG / RECHECK verdict coils (1160–1162), the ready latch (1163), 16/32-bit order-id words
  (registers 200/201) and the SN word range (202–209) both in the slave data store (independent
  of the publisher) and through `PlcResultPublisher`'s readback, including zeroing of stale words
  when order/SN are absent, a second connection reading the same state, and raw block/bit writes;
- a real 16-word recipe download through `PlcRecipeController` (DB1 holding registers + M10
  coil handshake driven by a small PLC-side ladder task against the slave store), DB2 alarm
  decoding, M10.4 heartbeat and a subsequent result publish without touching recipe/alarm words;
- the Industrial-page `ModbusTcpDriver` (FC03/FC05/FC06/FC16, 32-bit word orders, float32,
  batch reads, disconnect guards) against the same slave;
- the in-memory PLC binding path parity (`InMemoryPlcClient` + `PlcResultPublisher` with the
  same order/SN binding) and graceful failure when connecting to a closed port.

**Modbus RTU limitation:** `ModbusRtuPlcClient` opens a real `System.IO.Ports.SerialPort` by
port name (`COMx`), so it needs two paired virtual COM ports (e.g. com0com) or serial hardware
to loop back. This machine has neither; the RTU adapter shares `ModbusPlcMapping` and the same
`IPlcClient` surface with the TCP adapter but is not loopback-tested (documented under
limitations). S7 hardware likewise remains untested.

---

## 5. Multi-camera registry and manager

### 5.1 `CameraRegistry`

Thread-safe (`lock`-guarded) registry of camera registrations plus runtime state:

| Field | Persisted | Notes |
|---|---|---|
| `id` | yes | unique (`[A-Za-z0-9][A-Za-z0-9_.-]*`, ≤ 64, case-insensitive lookups) |
| `name` | yes | display name (defaults to id) |
| `station`, `line` | yes | optional placement labels |
| `endpointUrl` | yes | CameraBridge base URL (`http://`/`https://`, trailing slash trimmed) |
| `deviceIndex` | yes | local device index (alternative to `endpointUrl`) |
| `enabled` | yes | disabled cameras are persisted but never started |
| `intrinsics` | yes (cache) | last `CameraBridgeIntrinsics` (`fx`, `fy`, `cx`, `cy`, `camera`, …) |
| `status` | no | `Offline`, `Online`, `Reconnecting`, `Error` — resets to `Offline` on load |
| `lastFrameUtc`, `fps`, `errorMessage`, `updatedAtUtc` | no | runtime state |

Operations: `Register` (throws `InvalidOperationException` on duplicate, `ArgumentException`
on invalid data), `Update` (preserves status and cache; clears the intrinsics cache when the
endpoint/device changes), `Remove`, `Get`/`TryGet`, `List` (ordered by id),
`UpdateStatus(id, status, error)`, `RecordFrame(id, timestampUtc, fps, intrinsics?)` (sets
Online, clears error, updates cache), `UpdateIntrinsics`, `ToJson`, `Save(path)` (atomic
write, creates folders), `Load(path)` (empty registry if missing), `LoadFrom(path)`.

Persisted document (`CameraRegistry.Save`):

```json
{
  "schemaVersion": "1.0",
  "cameras": [
    {
      "id": "cam-a",
      "name": "Station A",
      "station": "ST-10",
      "line": "Line 1",
      "endpointUrl": "http://127.0.0.1:8080",
      "enabled": true,
      "intrinsics": { "width": 1280, "height": 720, "fx": 869.12, "fy": 869.12, "cx": 640, "cy": 360, "near": 0.1, "far": 1000, "depthUnit": "mm", "depthScale": 1, "camera": { "position": [0, 2.2, -6.2], "front": [0, -0.33, 0.94], "right": [1, 0, 0], "up": [0, 0.94, 0.33] } }
    },
    { "id": "cam-local", "name": "USB 0", "deviceIndex": 0, "enabled": true }
  ]
}
```

Loading rejects malformed JSON, unknown `schemaVersion`, duplicate ids and invalid entries
(`InvalidDataException` / `ArgumentException`).

### 5.2 `MultiCameraManager`

`MultiCameraManager(registry, options?, restartDelay?, clientFactory?)` runs one supervised
`CameraBridgeClient` session per enabled camera that has an `endpointUrl`:

```csharp
var registry = CameraRegistry.Load("cameras.json");
using var manager = new MultiCameraManager(registry, new CameraBridgeOptions { MaxStreamReconnects = 0 });
manager.FrameReceived += (cameraId, frame) => Route(cameraId, frame);   // all cameras
manager.SetFrameHandler("cam-a", frame => InspectLineA(frame));         // per-camera callback
manager.StatusChanged += (cameraId, status, error) => Log(cameraId, status, error);
await manager.StartAsync();
// AddCameraAsync / UpdateCameraAsync / RemoveCameraAsync while running
await manager.StopAsync();
```

- **Routing** — each captured `CameraFrame` (paired RGB JPEG + depth + intrinsics) is written
  to the registry (`Online`, `LastFrameUtc`, EWMA `Fps`, cached `Intrinsics`, error cleared),
  delivered to the camera's handler (if set) and then raised on `FrameReceived(cameraId, frame)`.
  Handler exceptions are swallowed so one bad callback cannot kill a capture loop.
- **Failure isolation and recovery** — a dropped/stalled/erroring stream marks that camera
  `Error` (with the reason) after the client's stream retry budget; the session waits
  `restartDelay` (default 1 s), marks the camera `Reconnecting` and retries. Other cameras
  keep streaming unaffected. Camera sessions run on separate tasks; `StatusChanged` reports
  transitions.
- **Local device cameras** — a registration without `endpointUrl` stays `Offline` with the
  message `"Local device capture is not managed by the camera-bridge manager (configure
  endpointUrl)."`; OpenCV device capture remains in the WPF capture component.
- **Lifecycle** — `StartAsync` is idempotent; `StopAsync` cancels sessions, waits for tasks,
  disposes clients and marks cameras `Offline`; `AddCameraAsync` registers and starts a
  session when running; `UpdateCameraAsync` restarts the session (disable → `Offline`, endpoint
  change → new session); `RemoveCameraAsync` stops the session, drops the handler and removes
  the registration; `Dispose`/`DisposeAsync` are idempotent.

The multi-camera panel (`多相机`) exposes the registry and manager; see section 6.

---

## 6. WPF UI layer (M7)

Three UI entry points are wired into the existing WPF shell. Each panel is code-behind + XAML
using the existing theme resources (`GlassCard`, `GlassTextBox`, `GlassButton`, `AccentButton`,
…), localized through `TranslationService` + `Strings.resx` / `Strings.en.resx`, and delegates
all logic to a WPF-free controller so it can be unit-tested headlessly.

### 6.1 Sidebar entries

The workspace group gains two navigation items (Segoe MDL2 icons `E73E` and `E714`):

| Sidebar label (EN / ZH) | Tag | Panel |
|---|---|---|
| Feasibility / 可行性 | `Feasibility` | `Views/FeasibilityPanel.xaml` |
| Cameras / 多相机 | `MultiCamera` | `Views/MultiCameraPanel.xaml` |

Both panels start collapsed, keep working when nothing is configured (empty registry, default
form values), and refresh their texts on language switch (`RefreshAllTexts`).

### 6.2 Quality feasibility panel (`FeasibilityPanel` + `FeasibilityPanelController`)

Form fields (all strings in the controller, parsed invariant-first with friendly errors):

| Field | Default | Notes |
|---|---|---|
| Source | Synthetic / CameraBridge live / Dataset folder | switches the visible URL/labels vs folder row |
| CameraBridge URL | `http://127.0.0.1:8080` | must be an absolute `http(s)` URL |
| Live frame labels | empty | comma-separated positional labels (`good` or a defect type); empty = frames are evidence only |
| Dataset folder | empty | `Browse…` uses `OpenFolderDialog`; must contain `labels.jsonl` (checked by the validator) |
| Algorithm profile | empty = validator default | 128 char limit |
| Defect types | `scratch, spot, stain` | comma/semicolon separated, lower-cased, de-duplicated |
| Min / Max defect size (mm) | `0.4` / `2.0` | positive, max ≥ min |
| Sample / frame count | `30` | synthetic count, dataset limit or live `frameCount` |
| Random seed | `42` | |
| Min detection rate / Max false-positive rate | `0.9` / `0.05` | 0..1 |
| Scenario ID / Product ID | empty | optional, ≤ 128 chars |

- **Run / Cancel** — `RunAsync` executes `FeasibilityRunService.RunAsync` on a worker thread
  (synthetic/dataset validation is CPU-bound), exposes `IsBusy`, and `Cancel()` triggers the
  cancellation token checked between samples. The panel disables Run while busy, enables Cancel
  only while busy, and shows a localized status line (running / completed / cancelled / failed
  with the error message).
- **Result summary** — feasible badge (`FEASIBLE` / `NOT FEASIBLE` / `NO RUN YET`), samples
  evaluated, detection rate, false-positive rate, min detectable size, algorithm profile, camera
  resolution/model, generated-at, defect-type breakdown table (type / total / detected / rate),
  notes and evidence file list.
- **Evidence** — every row has an **Open** button that launches the file with the shell
  (`Process.Start(UseShellExecute=true)`); missing files report an error instead of throwing.
- **Save report JSON** — `SaveFileDialog` → `FeasibilityPanelController.SaveReport` writes
  indented contract-v1 JSON (`feasibility-report-<timestamp>.json`).
- The panel shares `IntegrationHub.Feasibility` (attached from `MainWindow`), so runs started in
  the UI are also visible through `GET /api/v1/feasibility`; when the local API is disabled it
  falls back to an equivalent standalone `FeasibilityRunService` built from
  `Integration.Feasibility` config.
- `FeasibilityPanelController` is covered by `UiControllersTests`: form → request for all three
  source modes, 12 invalid-input cases, run with a deterministic fake detector through the real
  `FeasibilityRunService` (report, store, busy events, evidence files), domain errors, cancel
  (stops early, sets `LastRunCancelled`), and report saving/round-trip.

### 6.3 PLC result binding dialog (`PlcResultBindingWindow` + `PlcResultBindingController`)

Opened from the new **Result binding… / 结果绑定…** button in the Industrial page's PLC card
(`IndustrialPanel.PlcResultBindingRequested`). `MainWindow` passes the currently connected
`IPlcClient` (InMemory / S7 / Modbus RTU) and its display name when one exists; otherwise the
dialog creates its own private `InMemoryPlcClient` simulator, so the panel works with nothing
configured.

- **Editable binding grid** — rows for PASS, NG, RECHECK (bit points, default `M20.0`–`M20.2`),
  Result ready latch (`M20.3`, empty disables), Order ID low / high words, SN start word
  (defaults empty → disabled) and SN word count (`8`, 1..64); Type and Value columns show
  `Bit`/`Word` and the meaning of each point. Address parsing accepts `M20.0` (case-insensitive)
  and `DB3.DBW0` / `DB3.0` / `DB3.DW0`.
- **Publish result** — Verdict dropdown (PASS / NG / RECHECK), optional Order ID and SN inputs →
  `PlcResultBindingController.PublishAsync` → `PlcResultPublisher.PublishAsync` (validates the
  binding, auto-connects, writes ready latch → verdict bits → order/SN words → ready latch and
  reads everything back). The output box shows the formatted result + read-back.
- **Read back** — `ReadBackAsync` (auto-connects) → `PlcResultPublisher.ReadResult()`; warns when
  the verdict bits are not one-hot.
- With the in-memory simulator, word blocks referenced by the binding (e.g. `DB3` for order/SN)
  are created on demand (`SeedBlock(64)`), so optional word bindings work out of the box.
- Validation errors, connect failures and invalid order-id text are displayed in the output box
  (never crash the dialog). Disposing the dialog disposes only a controller-owned simulator,
  never a PLC client borrowed from `MainWindow`.

### 6.4 Multi-camera panel (`MultiCameraPanel` + `MultiCameraPanelController`)

- **Registry path** — `%LOCALAPPDATA%\VirtualPathVision\cameras.json` (override with the
  `VPV_CAMERA_REGISTRY_PATH` environment variable; persisted with `CameraRegistry.Save`, loaded
  on startup; a missing file = empty registry, malformed JSON or unsupported schema version is
  reported in an inline error banner instead of throwing).
- **Editor** — ID, name, station, line, endpoint URL (CameraBridge) or local device index
  (either one is required; both may be filled), enabled checkbox. **Save camera** adds a new
  camera or updates the existing id in place (registry validation errors are shown inline),
  **New** clears the editor, **Remove** deletes the selected camera. Every mutation persists
  the JSON registry immediately.
- **Start all / Stop all** — `MultiCameraPanelController.StartAsync` / `StopAsync`; stopping
  persists the intrinsics cache refreshed while running. **Reload** re-reads the file (refused
  while running), **Save registry** writes the current registry on demand.
- **Live list** — refreshed every 500 ms while the panel is visible: name, id, station/line,
  endpoint or `device #n`, status dot + text (`Offline` / `Online` / `Reconnecting` / `Error`),
  FPS, last frame time (local time `HH:mm:ss.fff`) and error message. Selecting a row loads it
  into the editor. A disabled or local-device camera shows the explanatory message from
  `MultiCameraManager` in the error column.
- `UiControllersTests` covers editor validation, add/update/remove + JSON persistence, reload
  refusal while running, malformed/unsupported/writable-path resilience, and a full run against
  four fake CameraBridge servers (two streaming, one disabled, one local-device) including
  disable/re-enable, stop, and intrinsics restored by a fresh controller.

---

## 7. Contract fixtures and tests

- `VirtualPathVision.Tests/contracts/feasibility-report.v1.schema.json` and
  `contracts/examples/feasibility-report.json` are **copies** from
  `virtual-path-sim/contracts/` (see `contracts/README.md`); the sim repo is not modified.
- `FeasibilityTests` validates the copied example against the copied schema (Draft 2020-12
  subset: `type`, `const`, `required`, `additionalProperties:false`, `properties`, `items`,
  `minItems`/`maxItems`, `minLength`/`maxLength`, `pattern`, `format`, `minimum`/`maximum`,
  `exclusiveMinimum`, `enum`), round-trips the example through `FeasibilityReport`, validates
  every generated/returned report, and covers synthetic/dataset/live sources, real detectors
  (direct + agentic), fake-detector aggregation/threshold math, min-size classes, empty and
  insufficient samples, validation errors, run store and all REST endpoints.
- Fake CameraBridge servers in tests use a raw `TcpListener` on `127.0.0.1:0` (not
  `HttpListener`) because Windows rejects loopback `HttpListener` prefixes without an URL ACL
  for non-admin users; the wire format mirrors Core's `MjpegServer`
  (`multipart/x-mixed-replace; boundary=vpframe`, `Content-Length` per part) and supports
  transient failures, delays, stream errors, abrupt closes, stalls and restart on the same port.

- `LiveCameraBridgeTests` (20 assertions) launches the **real**
  `VirtualPathCore.CameraBridge --serve --scene inspection-line` process from the sibling Core
  repository on a free loopback port (640×480, 20 fps), waits for `/cam1/intrinsics` and checks:
  intrinsics (resolution, positive/centred fx/fy/cx/cy, mm depth unit, near/far, pose), depth PNG
  signature + decoded mm array (intrinsics-sized, finite, real scene geometry), RGB JPEG
  signature + decoded colour frame with content, `CaptureFrameAsync` pairing, the MJPEG stream
  (≥ 3 paired frames within 15 s, increasing sequence numbers, `Connected` status), a reconnect
  scenario (bridge killed, client retries, second bridge started on the same port, client
  recovers with `Retries > 0`), `FeasibilityRunService` with labelled **and** unlabelled live
  frames (evidence-only note, metrics excluded), and `POST /api/v1/feasibility` through
  `LocalApiServer` with `cameraSource = { type: "cameraBridge", baseUrl, frameCount, labels }`
  returning a feasible contract-v1 report with the live bridge resolution and saved evidence.
  The suite is self-discovering: `VIRTUAL_PATH_CORE_CAMERABRIDGE_EXE`, `VIRTUAL_PATH_CORE_REPO`,
  or the sibling `..\virtual-path-core` folder; if no binary exists it runs
  `dotnet build VirtualPathCore.CameraBridge` once; binaries are looked up under
  `bin/{Release,Debug}/net8.0{,-windows}[/win-x64]`. When the Core repo, the binary or a
  headless OpenGL context is unavailable (or the bridge exits / does not become ready in 45 s)
  the suite prints `PASS [SKIP]` with the captured stdout/stderr and does not fail the runner.
  The process is always killed in `finally`.
- `ModbusLoopbackTests` (37 assertions) — real in-process NModbus TCP slave on a loopback
  `TcpListener`; `ModbusTcpPlcClient` + `PlcResultPublisher` write PASS/NG/RECHECK coils, the
  ready latch, order-id words and SN words over the wire and read them back; slave data-store
  contents are asserted independently; recipe download/alarms/heartbeat and result publish
  coexist on one connection; `ModbusTcpDriver` round-trips registers/coils; in-memory PLC parity
  and refused-connection failure. See section 4.1.
- `CameraBridgeLoadTests` (17 assertions with Core available: 9 soak checks + 8 multi-camera load
  checks; without a usable Core bridge/GL context the soak is one `PASS [SKIP]` and the 8 load
  checks still run, so 9 assertions) — two parts:
  - **Soak** (real `VirtualPathCore.CameraBridge --serve`): default `VPV_SOAK_SECONDS=45` at
    `640x480` (`VPV_SOAK_WIDTH/HEIGHT`) and `20` fps (`VPV_SOAK_FPS`). Warm-up until 10 frames or
    1.5 s, then measures the stream for the configured duration: frame count/fps (must be ≥ 50% of
    the requested fps), payload validity (JPEG SOI, depth + intrinsics dimensions), strictly
    increasing sequence numbers, zero stream errors and zero reconnects (`Connected` at end),
    peak inter-frame gap ≤ max(5 s, 8× average), periodic `GET /cam1/depth` + `GET /cam1/intrinsics`
    probes every 1–5 s (all succeed), managed heap growth ≤ 30 MB (`GC.GetTotalMemory(true)`
    after warm-up vs after dispose, working set reported), clean dispose with the bridge process
    still alive. If the Core repo/binary or headless GL context is unavailable the whole soak is
    one `PASS [SKIP]` (the multi-camera load still runs).
  - **Multi-camera load** (in-process `FakeCameraBridgeServer`s): `VPV_LOAD_CAMERAS` (default 4,
    clamp 1..16), `VPV_LOAD_SECONDS` (default 20), `VPV_LOAD_WIDTH/HEIGHT/FPS` (default 640x480
    @ 15). Each fake server serves a pre-built JPEG + 64x48 16-bit depth PNG + intrinsics JSON for
    the configured resolution. `MultiCameraManager` must bring all cameras `Online`, keep them
    `Online` with zero `Error`/`Reconnecting` flaps for the whole window, deliver ≥ 50% of the
    configured fps to **every** camera (frame count, aggregate FPS and per-camera counts are
    printed), all frames valid, registry snapshots Online with FPS/last-frame/intrinsics, managed
    heap growth ≤ 60 MB, and `StopAsync` finishing in < 5 s with all cameras `Offline`.
- `UiSmokeTests` (20 assertions) — off-screen WPF runtime smoke on a dedicated STA thread with the
  real `VirtualPathVision.App` resources (`App.xaml` styles + theme dictionary via
  `ThemeService.Initialize()`, explicit component pack URIs) and both languages:
  - `FeasibilityPanel`: showed off-screen (borderless window at `-32000,-32000`), 6-sample
    synthetic validation driven through the real **Run validation** button (async click handler
    pumping the dispatcher), report card rendered (`samples=6`, badge, status), 6 evidence PNGs +
    report JSON on disk, EN ↔ 中文 re-render without losing the report.
  - `MultiCameraPanel`: adds and removes a camera through the real **Save camera** / **Remove**
    buttons (registry pointed at the temp folder via `VPV_CAMERA_REGISTRY_PATH`), list refreshes,
    EN ↔ 中文 labels.
  - `PlcResultBindingWindow`: shown off-screen with an `InMemoryPlcClient`; binding grid edited to
    `DB3.DBW0/1/2`; **Publish result** writes PASS + order id 4660 + SN, then NG with stale words
    cleared; **Read back** reports the current state; reopened in 中文 shows localized labels.
  - `MainWindow`: builds the real DI container/config via `App.InitializeServices()`, constructs
    and shows the full main window off-screen (all panels loaded), toggles language through the
    `TranslationService` subscription, closes within 5 s with `MainWindow_Closed` disposing
    services and leaving zero windows. For this run the test-output `appsettings.json` is
    temporarily patched so the loopback REST listener, MQTT, webhook and the user's JSONL audit
    log are disabled (feasibility artifacts go to the temp folder) and restored afterwards; the
    Application's queued startup is neutralized (`_startupUri` cleared) so no extra
    Application-managed window or crash-dialog handler appears.
  - When WPF cannot initialize at all in the host session (no desktop / no `PresentationFramework`),
    the suite emits one `PASS [SKIP]` and does not fail the runner.
- `UiControllersTests` (58 assertions) covers the three extracted panel controllers described in
  section 6.
- `scripts/verify-live-camerabridge.ps1` is a standalone PowerShell 5.1+ smoke check for the real
  Core bridge (same discovery/build fallback, raw request-line HTTP checks for intrinsics / depth
  PNG / RGB JPEG / MJPEG frame count, process killed in `finally`, exit code 0/1). Useful when
  running outside the test runner (for example against a freshly built Core checkout):

```powershell
dotnet build VirtualPathVision.sln
dotnet run --project VirtualPathVision.Tests
# 943 assertions pass (with virtual-path-core available):
#   427 existing + 102 camera bridge + 139 feasibility + 48 PLC result binding + 64 multi-camera
#   + 20 live CameraBridge (real Core process) + 17 sustain/load + 37 Modbus TCP loopback
#   + 58 UI controller + 20 WPF UI smoke + 11 localization parity
# Without the sibling Core repo / binary the live suite reports 1 SKIP-style pass instead of 20 checks
# and the soak part reports 1 SKIP-style pass instead of 9 (8 load checks still run): 916 assertions.

# targeted suites (used by the load script):
dotnet run --project VirtualPathVision.Tests -- --only load          # soak + multi-camera load
dotnet run --project VirtualPathVision.Tests -- --only modbus        # real NModbus TCP loopback
dotnet run --project VirtualPathVision.Tests -- --only ui            # off-screen STA WPF smoke
dotnet run --project VirtualPathVision.Tests -- --only localization  # Strings.resx / Strings.en.resx parity

pwsh -File scripts\verify-live-camerabridge.ps1
# [verify-live-camerabridge] CameraBridge is ready on http://127.0.0.1:<port> ...
# === verify-live-camerabridge: 7 passed, 0 failed ===

powershell -File scripts\verify-camerabridge-load.ps1
# defaults: real Core soak 300 s @ 640x480 20 fps + 8 fake cameras 1280x720 10 fps for 60 s
# short run via env:
$env:VPV_SOAK_SECONDS = "30"; $env:VPV_LOAD_SECONDS = "15"; $env:VPV_LOAD_CAMERAS = "4"
powershell -File scripts\verify-camerabridge-load.ps1
# === camera bridge sustain / load tests: 17 passed, 0 failed ===
```

### Environment variables

| Variable | Default (runner / script) | Meaning |
|---|---|---|
| `VPV_SOAK_SECONDS` | 45 / 300 | Real Core CameraBridge soak window (clamp 1..7200) |
| `VPV_SOAK_WIDTH`, `VPV_SOAK_HEIGHT`, `VPV_SOAK_FPS` | 640, 480, 20 | Real Core bridge stream geometry/fps passed to `--serve` |
| `VPV_LOAD_SECONDS` | 20 / 60 | Multi-camera load measurement window (clamp 2..7200) |
| `VPV_LOAD_CAMERAS` | 4 / 8 | Number of fake cameras (1..16) |
| `VPV_LOAD_WIDTH`, `VPV_LOAD_HEIGHT`, `VPV_LOAD_FPS` | 640/480/15 (runner), 1280/720/10 (script) | Fake server JPEG/intrinsics resolution and stream interval |
| `VPV_CAMERA_REGISTRY_PATH` | `%LOCALAPPDATA%\VirtualPathVision\cameras.json` | Overrides `MultiCameraPanelController.DefaultRegistryPath()` (used by `UiSmokeTests` to avoid touching user config) |
| `VIRTUAL_PATH_CORE_REPO`, `VIRTUAL_PATH_CORE_CAMERABRIDGE_EXE` | sibling `..\virtual-path-core` | Core repo / explicit bridge binary for `LiveCameraBridgeTests` and the soak |

`scripts/verify-camerabridge-load.ps1` accepts matching parameters (`-SoakSeconds`,
`-LoadSeconds`, `-Cameras`, `-SoakWidth/-SoakHeight/-SoakFps`, `-LoadWidth/-LoadHeight/-LoadFps`,
`-Configuration`, `-NoBuild`, `-CoreRepo`); explicit parameters win, then environment variables,
then the script defaults above. It runs `dotnet run --project VirtualPathVision.Tests -c <cfg>
-- --only load` and propagates the exit code.

### Measured results on this machine (default runner windows)

- Real Core soak, 45 s, 640×480 @ 20 fps requested: **605 frames** after 10 warm-up frames
  (**13.4 fps** actual — the headless bridge renders slower than the requested 20 fps),
  inter-frame gap avg 74.5 ms / p95 82.8 ms / peak 107.1 ms, 0 retries, 9/9 periodic probes OK,
  managed heap Δ −0.2 MB (working set Δ −9.2 MB), 0 invalid frames, 0 errors.
- Multi-camera load, 20 s, 4 fake cameras 640×480 @ 15 fps: **258 frames per camera** (1032
  total), aggregate **51.6 fps** (12.9 fps/cam), 0 invalid frames, 0 Online/Reconnecting flaps,
  heap Δ +0.3 MB, `StopAsync` ≈ 3 ms.
- 8 fake cameras 1280×720 @ 10 fps (short 8 s probe): 74 frames per camera (592 total), aggregate
  74.0 fps (9.2 fps/cam), 0 errors, `StopAsync` ≈ 4 ms — the script default 8 × 720p × 60 s is
  cheap enough for routine use.

## 8. Status and limitations

- **Live validation** was executed on this machine against
  `virtual-path-core/VirtualPathCore.CameraBridge/bin/Release/net8.0/win-x64` (`--serve --scene
  inspection-line`, 640×480): process ready, intrinsics/depth/RGB decoded, MJPEG streamed paired
  frames, restart-reconnect recovered and `POST /api/v1/feasibility` with `cameraSource =
  cameraBridge` returned a feasible report. The 3D Vision panel still uses its own ~1 fps
  `/cam1/depth` polling and does not yet consume `CameraBridgeClient`.
- **Soak / load scope** — the regression runner soaks the real Core process for **45 s**
  (`VPV_SOAK_SECONDS`, script default **300 s = 5 min**) at 640×480 and loads 4–8 **in-process fake**
  camera servers at up to 1280×720; the originally planned **30-minute soak** and **4–8 real
  Core/1080p camera streams** were not run here (this machine's headless bridge renders
  ~13–14 fps at 640×480, single instance; one real Core process is validated at a time). The
  soak/load harness is env-scalable for a longer manual run, and measured numbers are reported
  above. Multi-camera load uses pre-built JPEG/intrinsics per resolution and a 64×48 depth PNG
  (cheap decode) rather than full-resolution depth PNGs.
- **Live CameraBridge feasibility needs ground-truth labels** (`cameraSource.labels`) — Core
  serves no per-frame defect labels over HTTP. Without labels, captured frames are saved as
  evidence only, `sampleCount` is 0 and the report is `feasible=false`; the UI accepts a
  comma-separated label list (for example `good, good, scratch`) and uses dataset mode
  (`labels.jsonl`) when per-frame labels are unavailable. Live camera frames are rendered from a
  looping animation, so detection/FPR values are not a stable measurement on live sources.
- **WPF views were exercised off-screen, not visually inspected** — `UiSmokeTests` (part of the
  regression runner) shows `FeasibilityPanel`, `MultiCameraPanel`, `PlcResultBindingWindow` and
  the full `MainWindow` off-screen on an STA thread with the real `App.xaml` resources + theme in
  EN and 中文, drives the real buttons (6-sample synthetic validation, add/remove camera,
  publish/read-back PASS + NG with order id/SN, language toggle, clean close). Pixel-level
  rendering, DPI/theme variants and very narrow widths were not visually reviewed and may still
  need polish. For this to work under the test host, theme/icon pack URIs are component-qualified
  (`pack://application:,,,/VirtualPathVision;component/...`); product behaviour is unchanged.
- **Live camera status polling** in the multi-camera panel refreshes the list every 500 ms while
  visible (no per-frame UI throttling beyond that); frame previews are not shown in the panel.
- **Local device cameras** (`deviceIndex`) are stored/listed by the registry and panel but not
  opened by `MultiCameraManager`; they stay `Offline` with an explanatory message.
- **Synthetic generator** treats `sizeMm` as a nominal scale (`sizeMm × PixelsPerMm` pixels);
  it is not a radiometric camera simulation. Class accuracy (scratch/spot/stain) is not part
  of the feasibility report, only NG detection.
- **PLC result binding** is verified on `InMemoryPlcClient` (48 assertions) and over a **real
  NModbus TCP slave loopback** via `ModbusTcpPlcClient` (37 assertions), including DB3 order/SN
  words; `ModbusTcpDriver` is loopback-verified too. **Not validated:** live S7/Modbus hardware,
  and `ModbusRtuPlcClient` loopback (it opens a real `SerialPort` by name and this machine has no
  paired virtual COM ports such as com0com); RTU shares `ModbusPlcMapping` with the tested TCP
  adapter. The dialog shares the Industrial page's connected PLC client when available; the
  Modbus TCP `IPlcClient` adapter is available programmatically (not wired into the dialog's
  connection selector).
