# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- **Localization parity check and no-hardware quickstart.**
  - `LocalizationParityTests` (11 assertions): parses `VirtualPathVision/Resources/Strings.resx` and `Strings.en.resx` as XML, reads only `<data name="...">` entries, and checks that both files exist and parse, contain data entries, have no duplicate keys, have identical key sets (failures list keys present in only one file), and contain no null/empty/whitespace values. Paths resolve from the repository root (`VirtualPathVision.sln`) with a csproj-copied `Resources/` fallback next to the test binary. Added the `--only localization` targeted run. Test totals grew from 932 to **943** (+11 localization parity).
  - `docs/QUICKSTART.md`: 5-minute no-hardware tour (English + 简体中文 summary) covering the Camera / Image Processing dual-view flow with `TestImages/test_scene.png`, the 3D demo scene with drag/zoom, voxel downsampling and RANSAC plane fitting, the Industrial PLC Recipe & Alarm card with the in-memory simulator (Download Recipe / Read Back / Seed Test Alarm / Read Alarms), the Feasibility page synthetic validation (30 samples → FEASIBLE + 30 evidence PNGs), the optional Cameras page and the headless test suite. Labels and expected results verified against the running desktop app; linked from README / README.zh-CN.
- **M7 hardening: CameraBridge soak/load verification, off-screen WPF UI smoke, real Modbus TCP loopback for PLC result binding.**
  - `ModbusPlcMapping` (`Industrial/Plc/ModbusPlcMapping.cs`): shared Modbus address map for DB1 recipe registers (`RecipeRegisterBase`, 0–15), DB2 alarm registers (`AlarmRegisterBase`, 100–107), DB3+ data blocks (`DataBlockRegisterBase` + `(block − 3) × DataBlockRegisterStride`, defaults 200 / 100 — so order-id/SN words on DB3 work) and memory bits (`CoilBase` + byte × 8 + bit, M20.0 = coil 1160). `ModbusRtuPlcClient` now uses it (and exposes the two new data-block options).
  - `ModbusTcpPlcClient : IPlcClient` (`Industrial/Plc/ModbusTcpPlcClient.cs`): NModbus TCP master adapter over a real `TcpClient` with options (`Ip`, `Port`, `UnitId`, `TimeoutMilliseconds`, register/coil bases), bounded connect/read/write timeouts, serialised requests, `OnStateChanged`/`OnError`, and drop-in support for `PlcResultPublisher` / `PlcRecipeController`.
  - `ModbusLoopbackTests` (37 assertions): starts a **real in-process NModbus TCP slave** (`TcpListener` on `127.0.0.1:0` + `DefaultSlaveDataStore`) and verifies `PlcResultPublisher`/`InspectionPlcBinding` PASS/NG/RECHECK coils, ready latch, 16/32-bit order-id words and SN words over the wire — asserting the slave store independently and reading back through the publisher and a second connection. Also covers recipe download (DB1 + M10 coil ladder) / alarms (DB2) / heartbeat coexistence with result binding, `ModbusTcpDriver` (FC03/05/06/16, word orders, float32, batch reads) against the same slave, in-memory PLC parity, mapping/option validation and refused-connection failure. RTU serial loopback is documented as hardware/virtual-COM-only.
  - `CameraBridgeLoadTests` (17 assertions) + `scripts/verify-camerabridge-load.ps1`: (a) **soak** against the real `VirtualPathCore.CameraBridge --serve` process (env `VPV_SOAK_SECONDS`, default 45 s in the runner / 300 s in the script; `VPV_SOAK_WIDTH/HEIGHT/FPS`, default 640×480 @ 20 fps) consuming the MJPEG stream with per-frame depth + intrinsics pairing, periodic `/cam1/depth` + `/cam1/intrinsics` probes, asserting frame delivery ≥ 50 % of requested fps, payload validity, increasing sequence numbers, zero errors/reconnects, bounded peak gap, probe success and ≤ 30 MB managed heap growth (warm-up snapshot before measurement; `PASS [SKIP]` when Core/GL is unavailable); (b) **multi-camera load** running `MultiCameraManager` against `VPV_LOAD_CAMERAS` (default 4; script default 8) in-process fake CameraBridge servers for `VPV_LOAD_SECONDS` (20 s runner / 60 s script) at `VPV_LOAD_WIDTH/HEIGHT/FPS` (640×480 @ 15 runner; 1280×720 @ 10 script), asserting all cameras reach and stay Online, ≥ 50 % frame delivery per camera, valid frames, registry snapshots (Online/FPS/last-frame/intrinsics), bounded heap growth and clean `StopAsync`. Measured (this machine): real Core soak 45 s → 605 frames, 13.4 fps actual (requested 20), gap avg 74.5 ms / p95 82.8 ms / peak 107.1 ms, 0 retries, 9/9 probes, heap Δ −0.2 MB; 4-camera load 20 s → 258 frames/cam, 51.6 fps aggregate, 0 flaps; 8 fake cameras 1280×720 @ 10 fps probe → 74.0 fps aggregate.
  - `UiSmokeTests` (20 assertions): off-screen STA WPF runtime smoke with the real `VirtualPathVision.App` resources (`App.xaml` + theme dictionary) in EN and 中文 — shows `FeasibilityPanel` (real Run button → 6-sample synthetic validation on the dispatcher, report card, 6 evidence PNGs + JSON), `MultiCameraPanel` (real Save/Remove buttons, list refresh; registry redirected to temp via `VPV_CAMERA_REGISTRY_PATH`), `PlcResultBindingWindow` (real Publish → PASS + NG with DB3 order/SN words, Read back, reopen in 中文) and the full `MainWindow` (real DI services, all panels, language toggle through `TranslationService`, clean close in < 50 ms with `MainWindow_Closed` disposing services). For the MainWindow run the test-output `appsettings.json` is temporarily patched to disable the loopback REST listener, MQTT, webhook and audit log (artifacts pointed at temp) and restored afterwards, so the smoke starts no listeners and writes nothing to `%LOCALAPPDATA%`. Skips gracefully (`PASS [SKIP]`) only if WPF cannot initialize.
  - `VirtualPathVision.Tests` now references WPF (`UseWPF=true`) only for `UiSmokeTests`; `Program.Main` accepts `--only load|modbus|ui` for targeted runs (no-argument run unchanged). Test totals grew from 858 to **932** (+17 sustain/load, +37 Modbus TCP loopback, +20 WPF UI smoke); `scripts/verify-camerabridge-load.ps1` defaults to a 300 s soak + 60 s × 8 camera 720p load. Docs updated: `docs/FEASIBILITY.md` (soak/load/UI smoke/Modbus loopback, env vars, measured numbers, limitations), `docs/PLC_PROTOCOL.md`, `docs/INTEGRATION.md`, `docs/TECHNICAL_REPORT.md`, README/README.zh-CN, `artifacts/README.md` (historical `DatasetDir` note).
- **M7 foundation: CameraBridge live source, quality feasibility validation, PLC result binding and multi-camera management.**
  - `CameraBridgeClient` (`CameraBridge/`): live adapter for Core's `/cam1/intrinsics` (validated JSON), `/cam1/depth` (16-bit PNG → millimetres), `/cam1/rgb` (JPEG + decoded `ColorFrame`) and `/cam1` MJPEG stream (`MjpegMultipartReader` pairs every RGB frame with depth + intrinsics into a `CameraFrame`). Retries transient errors/408/425/429/5xx and stream drops/stalls with exponential backoff, exposes Connected/Reconnecting/Error status plus last-frame time, retry counters and cancellation.
  - `FeasibilityValidator` (`Feasibility/`): deterministic synthetic generator (millimetre-scaled scratches/spots/stains, 640×480, seeded), labelled dataset folder mode (reuses the `SyntheticDataset`/`EvaluationRunner` `labels.jsonl` layout with optional `sizeMm`/`defectType`), and live CameraBridge mode. Runs `DefectDetector` or the agentic `InspectionAgent` recheck, computes detection/false-positive rates, per-defect breakdown, smallest detectable size class, evidence images + `feasibility-report.json`; reports match the shared `virtual-path-sim` `feasibility-report.v1` contract (schema + example copied into `VirtualPathVision.Tests/contracts/`).
  - Loopback REST: `POST /api/v1/feasibility` (returns the contract report with `X-Feasibility-Id`/`Location` headers), `GET /api/v1/feasibility?limit=N`, `GET /api/v1/feasibility/{id}`; `POST` support with bounded body, 400/401/404/405/413/502 JSON errors, OpenAPI schemas/paths and `Integration.Feasibility` config.
  - `InspectionPlcBinding` + `PlcResultPublisher` (`Industrial/Plc/`): configurable PASS/NG/RECHECK bits (default M20.0–M20.3 incl. ready latch), optional 16/32-bit order id and ASCII SN words, serialised write + readback on any `IPlcClient` (verified on the in-memory simulator alongside the recipe handshake).
  - `CameraRegistry` + `MultiCameraManager` (`MultiCamera/`): thread-safe registry (id, name, station/line, endpoint URL or local device index, enabled, intrinsics cache, status, last frame, FPS, error) with atomic JSON save/load; manager runs concurrent supervised CameraBridge sessions with per-camera frame routing, status events and fault isolation/reconnect.
  - New headless suites: `CameraBridgeTests` (102), `FeasibilityTests` (139), `PlcResultBindingTests` (48), `MultiCameraTests` (64) against in-process fake CameraBridge HTTP servers (raw `TcpListener`) and the in-memory PLC simulator. Regression assertions grew from 427 to **780**; see [docs/FEASIBILITY.md](docs/FEASIBILITY.md).
- **M7 UI layer + live validation against the real Core CameraBridge.**
  - **Feasibility page (`可行性` / `质量可行性`, `Views/FeasibilityPanel.xaml`)**: request form for synthetic / CameraBridge live (`baseUrl` + optional per-frame labels) / dataset sources with algorithm profile, defect types, min/max size, sample count, seed, thresholds and optional scenario/product ids; Run / Cancel with busy state (validation runs off the UI thread and cancels between samples); result card with feasible badge, samples, detection rate, false-positive rate, min detectable size, algorithm profile, camera spec, generated-at, defect-type breakdown table, notes and evidence list with per-file **Open** buttons; **Save report JSON** writes indented contract-v1 JSON. Shares `IntegrationHub.Feasibility`, so UI runs also appear under `GET /api/v1/feasibility`. Logic extracted to `FeasibilityPanelController`.
  - **Multi-Camera page (`多相机`, `Views/MultiCameraPanel.xaml`)**: JSON-persisted registry (`%LOCALAPPDATA%\VirtualPathVision\cameras.json`) with add/edit/remove camera editor (id, name, station, line, endpoint URL or local device index, enabled), Start all / Stop all / Reload / Save registry, and a live list refreshed every 500 ms while visible (status dot Online/Offline/Reconnecting/Error, FPS, last frame time, error message). Mutations save immediately; malformed registry files are reported inline instead of throwing. Logic extracted to `MultiCameraPanelController`.
  - **PLC result binding dialog (`PlcResultBindingWindow`, opened from the new “Result binding… / 结果绑定…” button in the Industrial page PLC card)**: editable binding grid (PASS/NG/RECHECK bits, optional ready latch, order-id low/high words, SN start word and word count; bit points `M20.0`, word points `DB3.DBW0`) with verdict/order-id/SN inputs, **Publish result** and **Read back** via `PlcResultPublisher` / `InspectionPlcBinding`, formatted output and inline error reporting. Reuses the Industrial page's connected PLC client or falls back to a private in-memory PLC simulator (seeding referenced word blocks on demand). Logic extracted to `PlcResultBindingController`.
  - **Real Core CameraBridge validation (`LiveCameraBridgeTests`, 20 assertions)**: auto-detects the sibling `virtual-path-core` repo/binary (or `VIRTUAL_PATH_CORE_REPO` / `VIRTUAL_PATH_CORE_CAMERABRIDGE_EXE`; builds `VirtualPathCore.CameraBridge` once when missing), launches `--serve --scene inspection-line` on a free port, waits for `/cam1/intrinsics`, verifies intrinsics, depth PNG → mm array, RGB JPEG, paired `CaptureFrameAsync`, MJPEG stream frames + status, reconnect after a bridge restart, `FeasibilityRunService` with labelled/unlabelled live frames and `POST /api/v1/feasibility` with `cameraSource=cameraBridge`. Reports SKIP-style passes when Core or a headless GL context is unavailable; always kills the process in `finally`. New standalone script `scripts/verify-live-camerabridge.ps1` (7 checks) for the same process without the test runner.
  - **Transport fix for Core's hand-rolled CameraBridge server**: `CameraBridgeHttpTransport` detects `HttpClient` responses truncated by the server's early close (unread request headers → TCP RST on Windows) and retries one-shot GETs with a bare request line, remembering the preference; standard HTTP servers and injected `HttpClient`s keep the normal path. Without this, `/cam1/depth` and `/cam1/rgb` failed against the real bridge with "Error while copying content to a stream".
  - New suite `UiControllersTests` (58 assertions) covers the three panel controllers (form → request, run/cancel/save, binding grid parsing + publish/read-back on the in-memory PLC, registry editor/persistence/resilience and live sessions against fake servers). Regression assertions grew from 780 to **858** (+20 live, +58 UI controller); README/README.zh-CN, `docs/FEASIBILITY.md` and localization (`Strings.resx` / `Strings.en.resx`, EN + ZH keys) updated.

### Changed
- **WPF startup/testability and resource URIs.** Extracted `App.InitializeServices()` (language preference, SQLite provider, `appsettings.json` binding, DI container, theme initialization — without WPF crash-dialog handlers or `StartupUri` navigation) from `App.OnStartup`; `ThemeService` and the `MainWindow`/`SettingsWindow` icon/image pack URIs are now explicitly component-qualified (`pack://application:,,,/VirtualPathVision;component/...`) so they resolve regardless of the entry assembly (product behaviour unchanged); `MultiCameraPanelController.DefaultRegistryPath()` honours the `VPV_CAMERA_REGISTRY_PATH` environment override (used by tests to keep the user's `%LOCALAPPDATA%` registry untouched).
- **Vision audit — color-aware edges, cleaner shape recognition and 3D UI fixes.**
  - Canny, Sobel, Laplacian and Contour modes now compute per-channel responses and merge them for
    color inputs, so red/blue/purple shapes whose luminance is close to the background keep clean
    borders; grayscale inputs use the original single-channel path unchanged.
  - `ShapeDetectionComponent` now classifies the clean hole contours inside closed edge loops
    instead of outer contours that merge with decorative lines; relative minimum area, max aspect
    and interior-edge-density filters reject labels, QR codes and barcodes; low solidity keeps
    stars as polygons and high circularity distinguishes smooth ellipses from pentagons. On the
    bundled test scene it reports **8/8 geometric shapes** (`2 circles, 2 rects, 1 triangle,
    3 polygons`) with no text/QR noise.
  - `PointCloudView`: `Point colour` on an uncolored cloud falls back to height coloring instead of
    invisible pixels; point picking prefers the nearest point on overlapping screen pixels.
  - `Vision3DPanel`: automatic `Height` ↔ `Point colour` selection when a cloud has colors (e.g.
    depth + RGB, Vision package, clustering), invalidates stale plane fits on any cloud change,
    and fixes the multi-view registration pose-error calculation (now reports 0.00 mm for exact
    synthetic views). Colour-mode labels in XAML match the localized 10-colour order.
  - Refreshed README screenshots (all 10 processing modes, 3D Vision, PLC Recipe & Alarm, virtual
    camera, surface inspection in dual view, NG evidence) and replaced the animated demo with a
    clean 4-stage **See → Inspect → 3D → Decide** walkthrough GIF.
  - Regression tests grew from 419 to **427 assertions** (color-aware scene edges, 8-shape color
    scene classification, and multi-view pose mapping).
- **OpenCvSharp5 5.1.0.20261220** — updated `OpenCvSharp5`, `OpenCvSharp5.runtime.win` and
  `OpenCvSharp5.WpfExtensions` together (plus the `OpenCvSharp5` reference in
  `VirtualPathVision.Inspection`). The release requires managed and native packages to match
  (binding ABI 3.0), so the three separate Dependabot PRs (#22–#24) failed individually; this
  grouped update replaces them and passes the full test suite.
- **Open-source compliance and asset provenance.** Replaced the third-party `TestImages/face_lena.jpg`
  portrait with the project-generated synthetic `TestImages/face_sample.png` (annotated
  `docs/images/11_face.png` regenerated), added `TestImages/README.md`, and documented direct
  dependencies, bundled model/font licences and full MIT/Apache-2.0 texts in
  `THIRD-PARTY-NOTICES.md`. `LICENSE` and `THIRD-PARTY-NOTICES.md` are now copied into build and
  publish output; `CONTRIBUTING.md` asks contributors to record third-party assets.

### Removed
- Removed unused `VirtualPathVision/haarcascade_frontalface_default.xml` (930 KB) and its project
  copy item — face detection uses YuNet only.
- Removed nine duplicate, unreferenced brand resource copies from `VirtualPathVision/Resources/Brand/`
  (the app keeps only `icon.png`/`icon.ico`; the full brand kit remains in `docs/brand/`), the
  unreferenced `docs/images/01_ui.png`, and stale unreferenced `artifacts/probe-*.jpg` debug frames.

### Fixed
- **Roadmap and documentation sync after v3.4.0.** Updated issue #8 and the README (EN/ZH)
  roadmap links from v3.4 → v4.0 to v3.5 → v4.0, refreshed the issue #3 release-version
  reference to the latest package (v3.4.0), and updated the bug-report template example
  version to 3.4.0.
- **Virtual-Path-Core startup path in documentation.** README (EN/ZH) and `docs/3D_VISION.md`
  no longer tell users to `cd Virtual-Path-Core\VirtualPath-EngineClient` (a local-only rename).
  The upstream `Virtual-Path/virtual-path-core` repository keeps `VirtualPathCore.CameraBridge`
  at its root and has no `VirtualPath-EngineClient` directory; the docs now show the public
  `git clone` + `dotnet run --project VirtualPathCore.CameraBridge` commands.

## [3.4.0] - 2026-12-20

### Added
- **Community contribution:** thanks to [@rajvveer](https://github.com/rajvveer) for
  [PR #9](https://github.com/Virtual-Path/virtual-path-vision/pull/9), adding PLC regression
  coverage for alarm code bit boundaries (lowest/highest bit, word/bit/mask mapping), empty
  alarm snapshots, multiple active bits in one word and null-input rejection (closes #6).
- **MES gateway login and work-order binding.** The Production Line card now takes a numeric MES
  work order ID plus username/password; `MesClient` calls `POST /api/auth/login`, caches the JWT in
  memory, re-authenticates once on 401, and includes the required `workOrderId` in
  `CreateQualityRecordDTO` payloads. Passwords/tokens are never persisted or logged.
- **System integration layer (`Integration/`).** Loopback REST + OpenAPI 3 + SSE result stream
  (default `127.0.0.1:8099`, optional bearer token), generic HTTP webhook, dependency-free MQTT
  3.1.1 publisher with JSON or Sparkplug B protobuf DDATA payloads, unified camelCase result schema
  (`schemaVersion 1.0`, UTC ISO-8601) and JSON Lines audit log. The production-line settled-piece
  event now fans out to these interfaces off the capture thread.
- **Camera/input standards.** Stream scheme selector plus full RTSP/RTMP/HTTP URL pasting,
  local-camera device index selection, sorted image-sequence folder replay, and MP4/H.264 recording
  with mp4v/MJPG and AVI fallback.
- **Industrial protocol improvements.** Modbus TCP U16/U32/F32 with ABCD/BADC/CDAB/DCBA word order,
  batched reads and FC16 multi-register writes; OPC UA username/password identity, security
  policy/mode selection, batch `ReadNodesAsync` and `SubscribeAsync`; S7 CPU type selector.
- **AI/3D interop.** Optional YOLO sidecar manifest for class names/input size/thresholds plus
  OpenCV DNN backend/target config; PLY (ASCII/binary LE/BE) and PCD (ASCII/binary) point-cloud
  read/write, OBJ/STL mesh import, and OpenCV YAML / ROS `camera_info` calibration export.
- **Multi-cloud services (`Cloud/`).** Provider-neutral object storage for AWS S3, Alibaba Cloud OSS,
  Tencent COS, Huawei OBS, Cloudflare R2, Backblaze B2, DigitalOcean Spaces, Wasabi, Google Cloud
  Storage (S3 HMAC), MinIO / custom S3-compatible endpoints and Azure Blob container SAS (real
  health checks, uploads, listing, presigned/SAS URLs, MP4/AVI recordings and normalized report names);
  NG alert push for DingTalk, WeCom, Feishu/Lark, Slack, Microsoft Teams and generic Bearer webhooks
  (DingTalk/Feishu request signing, business error-code checks); cloud vision inference via KServe v2 /
  Triton / OVMS or generic JSON (OpenCV NCHW preprocessing, top-1 label/confidence, optional bearer
  token). Cloud panel adds provider presets, path-style toggle, alert and inference cards; AWS IoT Core
  now requires device certificates (unauthenticated fallback removed) and Lambda keeps the initialized
  function name. See `docs/CLOUD.md`.
- **Image-processing accuracy audit (classic tools + inspection pipeline).**
  - `DefectDetector`: response maps are smoothed (5×5 Gaussian, σ=1.0) before thresholding and
    fine/coarse thresholds recalibrated by −1 gray level. On the 800-part benchmark, precision stays
    **100%**, recall rises **82.50% → 86.00%**, F1 **90.41% → 92.47%**, class accuracy
    **86.67% → 89.24%**, mean IoU **0.613 → 0.618**.
  - `InspectionAgent`: re-inspection only clears a first-pass defect when the higher-sensitivity
    pass leaves **no candidates**; residual candidates go to `Quarantine`
    (`residual_after_reinspection`). End-to-end agreement with ground truth rises
    **85.50% → 92.88%** and no real defect is passed as `cleared_by_reinspection`.
  - `ShapeDetection`: convex-hull approximation, fine-vertex probe and circularity/roundness test;
    circles are no longer misclassified as polygons (previously `vertices > 8` never matched the
    8-vertex approximation), while ellipses/octagons remain polygons.
  - `ColorDetection`: closes the yellow-green hue gap (H 35–39 now matches Green; Yellow ends at 34).
  - `FeatureMatch`: requires ≥8 RANSAC inliers (not just ratio matches) and validates that the
    homography quad is finite, convex, positively oriented and intersects the frame; unrelated
    textures no longer draw bogus boxes.
  - `BarcodeDetection`: tiered decoder (fast pass → robust 2D → 2× upscale for frames ≤800px →
    90° rotation → robust 1D) with ZXing `AutoRotate` disabled. Decodes 48px QR codes and vertical
    1D barcodes, and cuts noise-frame worst-case decode time from ~429 ms to ~220 ms.
  - `ImageProcessing`: Sobel mode now outputs true gradient magnitude √(gx²+gy²) instead of
    averaging separately clipped |gx| and |gy|; axis and diagonal edges respond within 25%.
  - `FaceDetection`: returns only faces passing `MinFaceSize` (matching what was drawn) and
    normalizes grayscale/BGRA frames before YuNet.
  - `TemplateMatch`: match threshold is parsed on the UI thread into a volatile field instead of
    reading a WPF `TextBox` from the capture thread.
- Headless coverage grew to **419 assertions** (`ImageProcessingTests`, `IntegrationTests`, `InteropTests`, `CloudTests`), all
  local with no cloud accounts or hardware required.

### Fixed
- **Page margin & gutter alignment audit.**
  - Removed the double outer inset on Industrial (MainWindow content margin + panel `Margin="16"`),
    removed the extra 4px right padding on Image Processing, and aligned Cloud/AI two-column gutters
    to a single 12px gutter instead of stacked card margins; Vision3D now uses the same 12px gutter.
  - Standardized stacked card spacing to 12px across Camera, Image Processing, AI, Industrial, Cloud
    and Vision3D; settings content card gets balanced 12px side margins.
  - Fixed responsive narrow layouts for AI and Cloud so hidden star/gutter columns collapse to zero
    instead of leaving trailing blank strips.
- **Rounded-corner consistency audit.**
  - Status bar (`MainWindow`) and settings footer (`SettingsWindow`) are now flush square bars instead of
    bottom-rounded bars that left corner wedges against the sidebar/window frame; removed the legacy
    resize-grip dots from the status bar corner (`ResizeMode="CanResize"`).
  - Added `Helpers/RoundedClip` attached property and applied rounded clipping to opaque children inside
    rounded containers: camera previews, 3D point-cloud viewport, AI digital-twin preview, log/report
    lists, upload/result scroll viewers and ComboBox dropdown scroll viewers (WPF `Border` only rounds
    its own background, not its children).
  - Added rounded themed `ProgressBar` style (yield/replay progress), switched remaining default
    checkboxes (`Inspection ROI`, replay `Loop`) to `GlassCheckBox`, and applied `GlassComboBoxItem`
    to all remaining explicit ComboBox items (language, PLC protocol/CPU, inference protocol).
  - Unified camera network/replay inset panels to the standard 12px radius and fixed cloud provider
    dropdowns showing raw record `ToString()` text instead of provider names; updated footer/settings
    about text from AWS-only to Multi-Cloud.

### Changed
- **Default window opens maximized.** On first launch (no `window_settings.json`) the main window now
  starts maximized instead of the small 1400×850 windowed frame; saved normal/maximized geometry is
  still restored when a settings file exists, and legacy saved state switches correctly between
  Normal and Maximized.
- **Camera page layout (camera page only): larger preview with collapsible settings.** Kept the full
  normal control/font scale (20px page title, standard button padding and 13px inputs) instead of
  shrinking the UI. Replaced the tall always-open source card with a two-row toolbar (title/status +
  connect actions + dual-view toggle; source picker + Settings fold button) and a collapsible
  `SettingsDetailPanel` containing camera index, network URL and replay options. Settings start
  collapsed, auto-expand when switching to Network Stream / File Replay, and auto-collapse after a
  successful connection so the preview takes the remaining viewport. Preview card padding is 14px,
  minimum preview height lowered to 140px, bottom controls restored to normal size; network config
  wraps at narrow widths.
- **Slim theme-aware scrollbars.** Replaced the default Windows scrollbar with a 10px rounded
  overlay-style rail/no-arrow template in both light and dark themes: rounded 6px draggable thumb
  (minimum 24px), transparent page-repeat zones, hover/drag highlight, subtle track rail and
  disabled opacity. Colors use DynamicResource brushes so runtime theme switching updates live;
  applies to every ScrollViewer (pages, log, lists, text boxes, ComboBox dropdowns).
- CI now uses `actions/checkout@v7` and `actions/setup-dotnet@v6` (Node 24) with NuGet package
  caching; Dependabot tracks net8-compatible NuGet and GitHub Actions updates.
- Refreshed net8-compatible dependencies: OpenCvSharp 5.1.0, NModbus 3.0.83, OPC UA 1.5.378.210,
  Microsoft.Data.Sqlite 8.0.34, Microsoft.Extensions 10.0.16 and AWS SDK 4.0.x patches; removed
  remaining event-specific wording from source comments.
- README EN/ZH document the integration contract, new capture/recording/3D/protocol options and
  explicitly list still-unimplemented vendor-SDK/hardware areas (OPC UA Server, GenICam/GigE/USB3
  Vision/ONVIF, EtherNet/IP/PROFINET/MC Protocol/FINS/ADS/SECS-GEM, glTF, TensorRT/Triton).
- Documentation refresh: added `docs/INTEGRATION.md` (REST/OpenAPI/SSE, webhook, MQTT/Sparkplug B,
  audit log, MES contract, compatibility matrix) and `docs/CLOUD.md` (multi-cloud storage, alert push,
  cloud inference, AWS IoT/Lambda), and updated `docs/3D_VISION.md`, `docs/PLC_PROTOCOL.md`,
  `docs/ARCHITECTURE.md`, `docs/TECHNICAL_REPORT.md`, `SECURITY.md` and `artifacts/README.md` to match
  the current implementation, dependencies and 419-test count.

## [3.3.0] - 2026-12-18

### Added
- **Brand typography in the sidebar.** The lockup beside the app icon now uses embedded static
  instances of Archivo Expanded Black and Inter SemiBold, matching the logo wordmark; the collapsed
  sidebar keeps the icon centered with a brand-name tooltip, and the font licences ship beside the app.
- **3D Vision module** - new framework-free `VirtualPathVision.Vision3D` library and the **3D** panel (`Vision3DPanel` + software-rendered `PointCloudView`): Core capture (`/cam1/depth`, `/cam1/rgb`, `/cam1/intrinsics`) and live refresh, distortion-aware depth to point cloud, median/bilateral depth filters, ROI box/sphere/pose extraction, voxel downsampling, statistical/radius outlier removal, Euclidean connected components with per-cluster selection, RANSAC/multi-plane fitting with distance stats and plane pose, PCA/feature coarse alignment + point-to-point/point-to-plane ICP, multi-view registration and fusion, depth-grid/Delaunay/Surface Nets triangulation, mesh smoothing, hole filling, PLY/OBJ/STL export, point picking, and multi-template 3D surface matching with model save/load (`.sm3d`) and ICP refinement. See [docs/3D_VISION.md](docs/3D_VISION.md).
- **PLC recipe/alarm foundation** — protocol-neutral `IPlcClient`, S7-style DB1/DB2 layout, M10 request/ack/complete/NG handshake, heartbeat, in-memory PLC simulator, and 22 protocol tests (timeout/retry, NG no-retry, readback verification, alarm parsing). The S7.NetPlus and Modbus RTU adapters plus the Industrial-page PLC card (connect, recipe download/readback, alarms, heartbeat, simulator NG/alarm controls, and localized labels) are included; Snap7 local integration is next.

### Fixed
- **CheckBox checked icon no longer fills the open check-mark path.** Removal of the white fill on the
  open `Path` prevents the glyph from rendering as a wedge/triangle; the mark is stroke-only in both themes.
- **Theme switching now refreshes control styles, not only brushes.** XAML style references use
  dynamic resources so ComboBox popups/items, buttons, inputs and panels pick up the new theme;
  ComboBox item text now binds its foreground explicitly and all GlassComboBox instances use the
  themed item container style. 3D panel FieldBox/ActionButton styles moved into both theme dictionaries.
- **3D surface-matching model selector now shows an explicit empty state.** When no model is loaded the
  combo is disabled and displays `No models loaded` (localized) with a tooltip instead of opening an empty list;
  `Save`/`Remove` are disabled until a model is created, loaded or generated by the matching demo.
- **Settings, line card and status labels now follow language and theme changes.** Settings language/theme labels,
  the Production Line card, Modbus/OPC-UA/PLC connection states, list hover/selection colors and the
  status-bar right caption all refresh correctly; ComboBox items no longer show a stray focus rectangle.
- Repaired a malformed `ColumnDefinition` attribute in `IndustrialPanel.xaml` that prevented the solution from building.
- Added the missing `Nav3D` resource string and sidebar navigation entry for the new 3D panel.

## [3.2.1] - 2026-12-12

### Security
- Updated the bundled `System.Text.Json` to 10.0.16, fixing CVE-2026-128145 and
  CVE-2026-136570 (GHSA-jhxf-6qff-p2jg / GHSA-mr7c-36pq-2g89).

## [3.2.0] - 2026-11-03

### Added
- **Surface Defect mode** — OpenCV 5 two-scale scratch / spot / stain detection,
  NG evidence PNGs, and a stabilised production-line verdict.
- **Agentic inspection pipeline** — synthetic 800-part benchmark, re-inspection,
  JSONL tool traces, and reproducible evidence artifacts.
- **VirtualPath-Core virtual camera** — MJPEG `/cam1` support from the companion
  headless 3D engine.
- **AWS evidence path** — S3, Lambda, CloudWatch, SNS, and a CloudFormation
  template; the included receipt is dry-run only.
- **Production-line card** (`Industrial` panel): pass/fail counters, yield figure and bar, plus
  controls for the orchestration layer — enable switch, stable-frame count, inspection ROI,
  MES gateway URL and JWT. The card is **off by default**: it counts and reports to MES, both of
  which have external side effects.
- **Calibratable inspection ROI.** X/Y/W/H moved from a hardcoded pixel rect into the card.
  The default `(360,180,560,280)` matches a 1280×720 frame; invalid input falls back to the
  default rather than erroring, because a typo puts real workpieces outside the zone and missed
  detections are silent.
- **MES client aligned with the real gateway.** The previous implementation was written against a
  guess. It is now matched to `virtual-path-mes`: `Authorization: Bearer <JWT>` is mandatory
  (the gateway's `JwtAuthGlobalFilter` whitelist excludes `/api/quality/**`), the body uses the
  DTO's camelCase field names, `checkType` is required and pattern-checked, strings are clipped to
  the DTO's `@Size` limits, and pass/reject address the record by the id returned from
  `POST /record` rather than by posting the payload again.
- **Stream path field** on the camera panel. `BuildNetworkUrl()` hardcoded `/video` while
  VirtualPath-Core serves `/cam1`, so every connection 404'd, OpenCV reopened, and the engine
  logged `client disconnected` in an endless loop. The path is now an input (default `/cam1`) and a
  missing leading slash is added — `cam1` and `/cam1` mean the same thing.
- **Regression tests for shutdown** (`VirtualPathVision.Tests`): a deterministic check that
  `StopCapture` does not re-acquire the component lock after its wait, plus a Dispose-idempotency
  check. The suite later grew to 117 assertions with the inspection/agent tests.

### Security
- Updated `Microsoft.Data.Sqlite` to 8.0.33 / `SQLitePCLRaw` 2.1.13, fixing
  GHSA-2m69-gcr7-jv3q.

### Fixed
- **Closing the app with a camera open could hang forever.** `VideoCaptureComponent.StopCapture()`
  re-acquired `_lock` after waiting for the capture loop, while the loop's `finally` held `_lock`
  across a `Dispatcher.Invoke` — each waiting on the other, and the dispatcher can only be pumped
  by the very UI thread that was blocked. Whichever side won the lock decided whether closing
  worked, which is why it was intermittent. `StopCapture` now takes everything it needs before the
  wait and never touches the lock afterwards; native handles are no longer released under a live
  capture thread (that was undefined behaviour, and the worst case on MSMF); `IsStopping` is set
  before the wait so frame callbacks stop reaching for the UI thread; and `ProcessFrame`'s
  blocking `Dispatcher.Invoke` calls became non-blocking dispatches. Measured end to end
  (real `MainWindow`, MJPEG source): 0 hangs in 8 runs, previously 1–3 in 5.
- **`GlassTextBox` applied to a `PasswordBox` crashed the app on startup.** WPF styles do not
  cross `TargetType`, so `MainWindow.InitializeComponent` threw and the application never opened.
  XAML compilation does not catch this. Both themes now carry a `GlassPasswordBox`.
- **One-shot events could be dropped by the per-frame dispatcher de-duplication.** "Capture
  stopped" is a state transition, not a repeating update: losing it leaves the panel stale (image
  not cleared, buttons still disabled). UI dispatch is now split — `InvokeUi` de-duplicates for
  per-frame refreshes, `PostUi` does not, and the capture-stopped/capture-error handlers use the
  latter.
- **Capture-stopped and capture-error handlers no longer block the capture thread during
  shutdown**, and no longer touch UI elements while the window is being torn down. Error text is
  still logged, just not shown.
- The engine's `MjpegServer` now logs the rejected path on a 404
  (`rejected /video (only /cam1 is served)`) instead of an uninformative `client disconnected`
  for every connection, and no longer prints that message for connections that never became
  clients. Its `finally` block also no longer clears `_stream`/`HasClient` unconditionally, which
  could wipe a newer client's state.
- **The dual-view toggle is now translated.** Its label was hardcoded Chinese (`双视图`), so it stayed
  in Chinese on English builds. The tooltip was hardcoded bilingual (`第二视图 / Dual View`) and is now
  localized too (`DualView`, `DualViewHint`).
- The camera connection badge kept its English XAML default (`Disconnected`) after a language switch,
  because only runtime state changes ever wrote to it. `CameraPanel` now tracks its `ConnectionState`
  and re-renders the badge in `RefreshTexts`.
- The sidebar no longer jumps on startup: its width was applied in `Loaded`, so the first frame was
  rendered at the XAML width and then resized.
- **Dropdowns now show the selected value while closed.** The custom `GlassComboBox` template was
  missing the `SelectionBoxItem` binding that WPF's default template uses, so every combo box
  (signal source, processing mode, colour, serial port, baud rate, scan source, language …)
  rendered blank until you clicked it open.
- The Chinese `AppTitle` resource still returned the old product name “机器视觉应用”; it now
  returns **Virtual Path Vision** (matching the English resource).
- YOLO model loading no longer risks a null dereference when OpenCV fails to produce a network.
- Build now compiles with **0 warnings** (was 12): fixed 2 nullable warnings in `YoloDetectionComponent`
  and documented the OPC UA obsolete-API usage with a scoped `#pragma warning disable CS0618`.

### Changed
- **Build output no longer ships foreign-platform native libraries.** Without a `RuntimeIdentifier`
  the SDK copies every platform's native assets out of each dependency, so Linux/macOS/win-arm
  `.so`/`.dylib`/`.a` files landed in the output of a Windows-only app — 18 MB per configuration.
  The project now targets `win-x64`, cutting each configuration from 154 MB to 132 MB. The output
  path is unchanged (`bin\<Cfg>\net8.0-windows\`, not `…\win-x64\`) and the win-x64 natives are
  still shipped, now placed directly in the app root instead of under `runtimes\win-x64\native\`.
- Removed the unreferenced `SidebarIcon` and `NavButton` styles from both themes (154 lines total).
  Both were marked *“legacy, kept for compatibility”* but nothing referenced them via `StaticResource`,
  `DynamicResource` or code.
- **Sidebar redesigned.** The six nav items are split into *Workspace* (Camera, Image Processing,
  AI Detection) and *System & Integrations* (Cloud, Industrial, Log) groups with captions and a
  divider; settings and the collapse toggle became full-width rows matching the nav items instead of
  two floating icons. Nav labels use short, localized names (`NavCamera`, `NavImage`, …) rather than
  the panel titles, which overflowed the sidebar, and every row now carries a localized tooltip — the
  only label visible when the sidebar is collapsed. Selected/hover states animate (the pill indicator
  scales in, the hover wash fades), the logo aligns with the icon column, and the sidebar widened
  from 200 px to 216 px to fit them.
- Sidebar logo re-branded from “MV / Vision” to **VP / Virtual Path Vision**.
- Removed the unused `ComboBoxStyle` resource from `App.xaml` (only `GlassComboBox` is used).
- Regenerated the dark/light main-UI screenshots with a DPI-aware capturer (previous captures were
  clipped on high-DPI displays).
- **Regenerated `TestImages/test_scene.png`.** The scene now carries the new title
  “Virtual Path Vision Test Scene”, a QR code pointing at the new repository
  (`https://github.com/virtual-path/virtual-path-vision` — the old one resolved to the pre-fork
  project), and a Code 128 barcode encoding `OPENCV5` with proper quiet zones (the previous bars
  ran into the image edge and could not be decoded). The stray half-barcode fragment on the right
  edge was removed, and `TestImages/template_qr.png` was re-cropped to match.
- Refreshed the mode screenshots `docs/images/02`–`11` against the regenerated test scene; the
  capturer now renders through `PrintWindow`, so results no longer depend on window focus.

## [3.1.1] - 2026-10-01

### Fixed
- **Startup no longer crashes when the bundled face-detection model is missing.**
  If `face_detection_yunet_2023mar.onnx` is absent or fails to load, the app now starts
  normally with face detection disabled, instead of throwing during `MainWindow` construction.
- Unhandled exceptions now show a readable error dialog instead of failing silently.

## [3.1.0] - 2026-10-01

### Added
- **AI active perception** – YOLO (YuNet/YOLO) detection, Kalman multi-object tracking,
  digital-twin overlay and per-class detection breakdown (`AI/`).
- **AWS cloud integration** – S3 upload, IoT Core publish, Lambda invoke (`Cloud/`).
- **Industrial connectivity** – Modbus TCP, OPC UA, serial and TCP barcode scanners,
  work-report export (`Industrial/`).
- **Light / dark themes** with runtime switching and a *Follow system* option
  (`ThemeService`, `Themes/LightTheme.xaml`, `Themes/DarkTheme.xaml`).
- **Collapsible sidebar** with persisted state, plus a second (dual) camera preview toggle.
- **Responsive layout** – multi-column panels stack automatically on narrow windows.
- Open-source project scaffolding: `LICENSE`, `CONTRIBUTING`, `CODE_OF_CONDUCT`,
  `SECURITY`, `CHANGELOG`, `.editorconfig`, GitHub issue/PR templates and CI.

### Changed
- **Full UI redesign** – Apple-style card layout, unified spacing, accent-coloured
  primary actions, refined sliders and toggles across every page.
- Home preview area now fills the available space and scales the camera image to fit
  (no more oversized preview on high-resolution cameras).
- Window uses `PerMonitorV2` DPI awareness for crisp rendering on 2K/4K displays.
- Upgraded to **OpenCvSharp5 (OpenCV 5)** and **AWS SDK v4**.

### Fixed
- Settings window no longer crashes when opened (wrong control style for the theme radios).
- Switching language no longer wipes the saved theme preference.
- The saved theme is correctly restored on startup instead of falling back to dark.
- Removed stray 1-px highlight lines inside buttons and inputs.

## [2.3.0] - 2025-02-02

### Added
- 11 processing modes: Canny, Sobel, Laplacian, Binary, Contour, QR/Barcode,
  Color Detection, Template Match, Shape Detection, Feature Match, Enhancement.
- Real-time i18n (Chinese / English) and GitHub-dark UI.
- Video recording, screenshots and network camera (IP Webcam) support.

[Unreleased]: https://github.com/virtual-path/virtual-path-vision/compare/v3.4.0...HEAD
[3.4.0]: https://github.com/virtual-path/virtual-path-vision/compare/v3.3.0...v3.4.0
[3.3.0]: https://github.com/virtual-path/virtual-path-vision/compare/v3.2.1...v3.3.0
[3.2.1]: https://github.com/virtual-path/virtual-path-vision/compare/v3.2.0...v3.2.1
[3.2.0]: https://github.com/virtual-path/virtual-path-vision/compare/v3.1.1...v3.2.0
[3.1.1]: https://github.com/virtual-path/virtual-path-vision/compare/v3.1.0...v3.1.1
[3.1.0]: https://github.com/virtual-path/virtual-path-vision/compare/v2.3.0...v3.1.0
[2.3.0]: https://github.com/virtual-path/virtual-path-vision/releases/tag/v2.3.0

