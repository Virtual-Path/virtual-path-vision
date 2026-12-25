# Feasibility validation, CameraBridge adapter, PLC result binding and multi-camera registry

This guide covers the M7 foundation layer of VirtualPathVision: a live CameraBridge HTTP
adapter, quality feasibility validation against the shared `feasibility-report.v1` contract,
inspection-verdict binding to PLC points, and multi-camera registration/routing. All four
areas are headless-testable and verified against local fake HTTP/TCP endpoints and the
in-memory PLC simulator — no NuGet additions, no hardware, no broker.

```mermaid
flowchart LR
    CORE["Virtual-Path-Core<br/>CameraBridge /cam1/*"] --> CLIENT["CameraBridgeClient<br/>intrinsics · depth PNG · JPEG · MJPEG"]
    CLIENT --> MANAGER["MultiCameraManager<br/>CameraRegistry (JSON persistence)"]
    CLIENT --> VALIDATOR["FeasibilityValidator<br/>synthetic / dataset / live samples"]
    DATA["VirtualPathVision.Inspection<br/>DefectDetector · InspectionAgent<br/>SyntheticDataset"] --> VALIDATOR
    VALIDATOR --> REPORT["FeasibilityReport v1<br/>+ evidence + feasibility-report.json"]
    REPORT --> API["LocalApiServer<br/>POST/GET /api/v1/feasibility"]
    VERDICT["PASS / NG / RECHECK"] --> PUB["PlcResultPublisher<br/>InspectionPlcBinding"]
    PUB --> PLC["IPlcClient<br/>InMemory / S7 / Modbus RTU"]
```

| Area | Code | Test suite |
|---|---|---|
| CameraBridge adapter | `VirtualPathVision/CameraBridge/` | `CameraBridgeTests` (102 assertions) |
| Feasibility validation + REST | `VirtualPathVision/Feasibility/`, `Integration/LocalApiServer.cs` | `FeasibilityTests` (139 assertions) |
| PLC result binding | `VirtualPathVision/Industrial/Plc/InspectionPlcBinding.cs`, `PlcResultPublisher.cs` | `PlcResultBindingTests` (48 assertions) |
| Multi-camera management | `VirtualPathVision/MultiCamera/` | `MultiCameraTests` (64 assertions) |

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

The XAML UI does not yet surface the registry/manager (headless foundation only).

---

## 6. Contract fixtures and tests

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

```powershell
dotnet build VirtualPathVision.sln
dotnet run --project VirtualPathVision.Tests
# 780 assertions pass: 427 existing + 102 camera bridge + 139 feasibility + 48 PLC result binding + 64 multi-camera
```

## 7. Status and limitations

- **Live validation against Virtual-Path-Core's CameraBridge has not been run in CI**; the
  adapter is verified against fake servers that reproduce the documented wire contract. The
  3D Vision panel still uses its own ~1 fps `/cam1/depth` polling and does not yet consume
  `CameraBridgeClient`.
- **Live CameraBridge feasibility** needs ground-truth labels (`cameraSource.labels`) — Core
  serves no per-frame defect labels over HTTP.
- **UI integration** for feasibility requests/reports, the PLC result publisher and the
  multi-camera registry/manager is not wired into the WPF panels yet (all APIs are headless).
- **Local device cameras** (`deviceIndex`) are stored/listed by the registry but not opened by
  `MultiCameraManager`.
- **Synthetic generator** treats `sizeMm` as a nominal scale (`sizeMm × PixelsPerMm` pixels);
  it is not a radiometric camera simulation. Class accuracy (scratch/spot/stain) is not part
  of the feasibility report, only NG detection.
- **PLC result binding** is verified on `InMemoryPlcClient`; S7/Modbus hardware and the DB
  blocks used for order/SN words are not yet validated on live PLCs.
