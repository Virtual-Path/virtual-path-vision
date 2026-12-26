<p align="center">
  <a href="README.md">English</a> | <a href="README.zh-CN.md">中文</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/logo-dark.png"/>
    <img src="docs/brand/logo.png" alt="Virtual Path Vision" width="280"/>
  </picture>
</p>

<p align="center">
  <strong>Agentic surface inspection, 3D vision and PLC control — one open-source Windows workbench.</strong>
</p>

<p align="center">
  <a href="https://github.com/Virtual-Path/virtual-path-vision/releases/latest">
    <img src="https://img.shields.io/github/v/release/Virtual-Path/virtual-path-vision?style=for-the-badge&label=Download%20for%20Windows&logo=windows&logoColor=white&color=0A84FF&labelColor=0D1117" alt="Download the latest release for Windows"/>
  </a>
</p>

<p align="center">
  <img src="docs/images/demo.gif" alt="Animated walkthrough: classic vision, surface inspection, 3D vision and closed-loop decision" width="880"/>
  <br/>
  <sub><b>3D Vision</b> → <b>Surface Defect</b> → <b>PLC Recipe &amp; Alarm</b> · 12-second tour · built-in 3D demo scene &amp; PLC simulator</sub>
</p>

<p align="center">
  <img src="https://img.shields.io/github/v/release/virtual-path/virtual-path-vision?style=flat-square&label=release" alt="release"/>
  <img src="https://img.shields.io/github/stars/virtual-path/virtual-path-vision?style=flat-square" alt="stars"/>
  <img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=.net" alt=".NET 8"/>
  <img src="https://img.shields.io/badge/OpenCV-5-5C3EE8?style=flat-square&logo=opencv" alt="OpenCV 5"/>
  <img src="https://img.shields.io/badge/3D-Vision-0A84FF?style=flat-square" alt="3D Vision"/>
  <img src="https://img.shields.io/badge/PLC-S7%20%C2%B7%20Modbus%20RTU-0A84FF?style=flat-square" alt="PLC"/>
  <img src="https://img.shields.io/badge/tests-943%20passed-3FB950?style=flat-square" alt="tests"/>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4?style=flat-square" alt="Windows"/>
  <img src="https://img.shields.io/badge/license-GPL--3.0-blue?style=flat-square" alt="License"/>
</p>

<p align="center">
  <a href="#features">Features</a> ·
  <a href="#3d-vision">3D Vision</a> ·
  <a href="#plc-recipe--alarm">PLC</a> ·
  <a href="#benchmark--agentic-inspection-cli">Benchmark</a> ·
  <a href="https://github.com/Virtual-Path/virtual-path-vision/issues/8">Roadmap</a> ·
  <a href="#getting-started">Quick start</a> ·
  <a href="#tech-stack">Tech stack</a>
</p>

## Highlights

<p align="center">
  <img src="docs/images/16_3d_vision.png" alt="3D Vision" width="860"/><br/>
  <sub><b>3D Vision</b> — depth to point cloud, ROI filters, RANSAC plane fitting, ICP registration, mesh tools and surface matching.</sub>
</p>

<p align="center">
  <img src="docs/images/17_plc_recipe_alarm.png" alt="PLC Recipe and Alarm" width="860"/><br/>
  <sub><b>PLC Recipe &amp; Alarm</b> — simulator / S7.NetPlus / Modbus RTU, recipe download/readback, M10 handshake, alarm parsing and heartbeat.</sub>
</p>

---

## Features

### At a glance

| Area | What it does |
|---|---|
| **Surface inspection** | OpenCV 5 two-scale detector for scratches, spots and low-contrast stains; ROI-aware inspection, NG evidence PNGs and a stabilised line verdict. |
| **Agentic loop** | The agent re-inspects uncertain parts with different sensitivity/contrast, records every tool call in JSONL, and chooses pass / reject / quarantine / escalate. |
| **3D vision** | Depth capture from Virtual-Path-Core or local files; interactive point-cloud viewer, ROI/filters, clustering, RANSAC plane fitting, ICP registration, meshing and surface matching. |
| **PLC & industrial** | Protocol-neutral recipe/alarm layer with DB1/DB2 + M10 handshake, in-memory simulator, S7.NetPlus (selectable CPU type) and Modbus RTU adapters, plus Modbus TCP (U16/U32/F32, byte orders, batch), OPC UA (user auth, security policy/mode, batch reads, subscriptions), configurable PASS/NG/RECHECK result binding (M20 bits + order/SN words) and MES reporting. |
| **Feasibility, live camera & multi-camera** | CameraBridge HTTP source adapter (intrinsics, 16-bit depth PNG→mm, RGB JPEG, MJPEG pairing with retry/reconnect, validated against the real `VirtualPathCore.CameraBridge --serve` process), contract-v1 quality feasibility reports via the **Feasibility** page or loopback `POST /api/v1/feasibility` with evidence + artifact JSON, a persistent **Multi-Camera** registry/manager with live per-camera status (Online/Offline/Reconnecting/Error, FPS, last frame, error), and a **PLC result binding** dialog (PASS/NG/RECHECK → PLC points, publish + read back). See [feasibility guide](docs/FEASIBILITY.md). |
| **System integration** | Loopback REST + OpenAPI 3 + SSE result stream, generic webhook, dependency-free MQTT 3.1.1 publisher (JSON or Sparkplug B protobuf DDATA) and JSONL audit trail — verified by headless tests against local fake endpoints. |
| **Multi-cloud** | Object storage for AWS S3, Alibaba OSS, Tencent COS, Huawei OBS, Cloudflare R2, Backblaze B2, DigitalOcean Spaces, Wasabi, GCS (S3 HMAC), MinIO / custom S3 and Azure Blob SAS; NG alert push to DingTalk, WeCom, Feishu/Lark, Slack, Teams or generic webhooks; cloud vision inference via KServe v2/Triton or generic JSON. Real HTTP checks with health validation and headless tests. |
| **Platform** | .NET 8 WPF desktop app with light/dark themes, EN/中文 UI, barcode/QR tools, multi-cloud evidence path and 943 regression assertions (incl. 11 localization parity checks for both `.resx` files, 20 live assertions against the real Core CameraBridge when `virtual-path-core` is available, a real NModbus TCP loopback for PLC result binding, an off-screen STA WPF smoke of the panels/dialogs/MainWindow in EN + 中文, and CameraBridge soak + multi-camera load checks). |

### Full feature list

- **Dual Source** – Local USB camera (selectable device index), network IP camera (RTSP / RTMP / HTTP MJPEG, scheme selector or complete URL pasted in host/path) or video/image-sequence replay (folder of PNG/JPG/TIFF/WEBP)
- **Face Detection** – OpenCV 5 DNN detector (YuNet ONNX) drawing bounding boxes plus 5 facial landmarks and a confidence score
- **12 Processing Modes** – Canny, Sobel, Laplacian, Binary, Contour, QR/Barcode, Color Detection, Template Matching, Shape Detection, Feature Matching, Enhancement, Surface Defect
- **Surface Inspection** – two-scale OpenCV 5 scratch / spot / stain detection inside the production-line ROI, with an NG evidence image and a stabilised line verdict
- **QR / Barcode** – Real-time decoding of QR codes and 1D barcodes (EAN/UPC/Code128/Code39) with on-screen result display
- **Color Detection** – HSV-based detection with 9 preset colors, object counting, and click-to-pick sampling directly from the live image
- **Template Matching** – Locate a template image in the live feed with a match score
- **Shape Detection** – Color-aware Canny edges, closed-region hole contours, convex-hull/circularity classification and interior-texture filtering; classifies circles, rectangles, triangles, pentagons and polygons while ignoring labels, QR codes and decorative lines
- **Feature Matching** – ORB keypoint matching with RANSAC homography, robust to rotation and scale changes
- **Enhancement** – CLAHE histogram equalization and unsharp masking for low-contrast scenes
- **Video Recording** – MP4/H.264 (`avc1`) preferred with `mp4v`/MJPG fallback and automatic AVI/MJPG fallback; frame rate follows the live source
- **Screenshot** – Save the current frame as a PNG image
- **Network Camera** – Connect to phone cameras via IP Webcam apps
- **i18n Support** – Built-in English and Chinese, switchable at runtime
- **Light / Dark Themes** – Apple-style card UI with runtime theme switch (incl. *Follow system*) and a collapsible sidebar
- **AI Active Perception** – YOLO object detection, Kalman multi-object tracking and a digital-twin overlay (you supply the `.onnx` model; none is bundled). Optional `<model>.onnx.json` / `<model>.manifest.json` manifest supplies custom class names, input size and thresholds; `AI.Backend` / `AI.Target` select OpenCV DNN backend (OPENCV/CUDA/INFERENCE_ENGINE/VKCOM) and target (CPU/OPENCL/CUDA variants)
- **Multi-Cloud Services** – object storage for AWS S3, Alibaba OSS, Tencent COS, Huawei OBS, Cloudflare R2, Backblaze B2, DigitalOcean Spaces, Wasabi, Google Cloud Storage (S3 HMAC), MinIO / custom S3-compatible gateways and Azure Blob container SAS (real `PUT` upload, listing, presigned/SAS URLs, connectivity health check, MP4/AVI recordings and normalized report keys); NG alert push to DingTalk, Enterprise WeChat (WeCom), Feishu/Lark, Slack, Microsoft Teams or generic Bearer webhook (DingTalk/Feishu request signing, provider business-code checks); cloud vision inference against KServe v2 / Triton / OVMS or generic JSON endpoints using the current preview frame (NCHW RGB preprocessing, top-1 label/confidence, optional API token). Legacy AWS IoT Core (requires device certificate + private key) and Lambda invocation remain available. See [cloud services guide](docs/CLOUD.md)
- **Industrial Connectivity** – Modbus TCP (U16 / U32 / F32 with ABCD/BADC/CDAB/DCBA word order, batch ranges, multiple-register writes), OPC UA client (anonymous or username/password, security policy/mode, batch reads, subscriptions), serial / TCP barcode scanners and CSV/SQLite work-report export
- **Integration layer** – Loopback REST + OpenAPI 3 + Server-Sent Events, generic HTTP webhook, MQTT 3.1.1 publisher (JSON or Sparkplug B protobuf DDATA), unified camelCase result schema and JSON Lines audit log; see [System integration interfaces](#system-integration-interfaces-rest--openapi--sse--webhook--mqtt--audit)
- **PLC recipe/alarm layer** — protocol-neutral `IPlcClient`, S7-style DB1/DB2 layout, M10 handshake, in-memory simulator and tests (S7.NetPlus and Modbus RTU adapters plus localized Industrial-page PLC card included; Snap7 local integration next; see [protocol notes](docs/PLC_PROTOCOL.md))
- **Feasibility, CameraBridge live source, PLC result binding & multi-camera** — `CameraBridgeClient` consumes Core's `/cam1/intrinsics`, `/cam1/depth` (16-bit PNG → mm), `/cam1/rgb` and `/cam1` MJPEG stream with retry/backoff, reconnect and status tracking (plus a bare request-line fallback for Core's hand-rolled server, whose early socket close otherwise resets .NET HTTP responses on Windows); `FeasibilityValidator` runs deterministic synthetic samples, a labelled dataset folder or live CameraBridge frames through the surface-defect pipeline and emits evidence-backed contract-v1 reports exposed at `POST /api/v1/feasibility` (plus list/get); `InspectionPlcBinding` + `PlcResultPublisher` write PASS/NG/RECHECK to configurable PLC points (default M20.0–M20.3) with optional order id / SN words and readback (verified on the in-memory simulator **and** over a real in-process Modbus TCP slave via `ModbusTcpPlcClient`); `CameraRegistry` + `MultiCameraManager` persist camera definitions and run concurrent routed sessions with per-camera fault isolation, with a soak run against the real Core bridge and a 4–8 camera load run against in-process fake servers. **WPF UI**: the **Feasibility** page (`质量可行性`: request form for synthetic / CameraBridge live / dataset sources, Run/Cancel, feasible badge, rates, defect-type breakdown, evidence Open buttons, Save report JSON, shares the REST service), the **Multi-Camera** page (`多相机`: persisted registry editor, Start/Stop, live status/FPS/last-frame/error list), and the **Result binding…** dialog in the Industrial PLC card (editable PASS/NG/RECHECK + ready/order/SN binding grid, Publish result + Read back on the connected PLC or a built-in memory simulator). Verified against the real Core `CameraBridge --serve --scene inspection-line` process by `LiveCameraBridgeTests` / `scripts/verify-live-camerabridge.ps1`, plus an off-screen STA WPF runtime smoke (`UiSmokeTests`) and `scripts/verify-camerabridge-load.ps1` for longer soak/load runs. See [feasibility & multi-camera guide](docs/FEASIBILITY.md)
- **3D Vision** — color/depth capture from Virtual-Path-Core (`/cam1/depth`, `/cam1/rgb`, `/cam1/intrinsics`), local files, image sequences or imported PLY/PCD point clouds and OBJ/STL meshes; interactive 3D point-cloud viewer with point picking, distortion-aware depth to point cloud, ROI boxes/spheres/poses, median/bilateral depth filtering, voxel downsampling, statistical/radius outlier removal, Euclidean connected-component clustering with per-cluster selection, RANSAC/multi-plane fitting with distance statistics and plane pose, PCA/feature coarse alignment + point-to-point/point-to-plane ICP, multi-view registration and fusion, Delaunay/depth/Surface Nets triangulation with smoothing, hole filling, PLY/PCD/OBJ/STL export, OpenCV and ROS `camera_info` YAML calibration export, and multi-template 3D surface matching with model save/load (`.sm3d`) and ICP refinement. See [3D vision guide](docs/3D_VISION.md)
- **Responsive Layout** – panels adapt and stack on narrow windows; crisp on 2K/4K displays (PerMonitorV2 DPI)
- **Image Analysis** – Load static images and apply the full processing pipeline
- **Real-time Stats** – FPS counter, processing time, face/contour counts

---

## Processing Modes

Every screenshot in the table below was produced by the app itself from the bundled synthetic test assets (`TestImages/test_scene.png`, and `TestImages/face_sample.png` for face detection).

<table>
  <tr>
    <td align="center"><b>Canny Edge</b><br/><img src="docs/images/02_canny.png" width="360"/></td>
    <td align="center"><b>Contour Detection</b><br/><img src="docs/images/03_contour.png" width="360"/></td>
  </tr>
  <tr>
    <td align="center"><b>Binary Threshold</b><br/><img src="docs/images/04_binary.png" width="360"/></td>
    <td align="center"><b>Shape Detection</b><br/><img src="docs/images/05_shape.png" width="360"/></td>
  </tr>
  <tr>
    <td align="center"><b>Color Detection (Red)</b><br/><img src="docs/images/06_color.png" width="360"/></td>
    <td align="center"><b>QR / Barcode</b><br/><img src="docs/images/07_qr.png" width="360"/></td>
  </tr>
  <tr>
    <td align="center"><b>Template Matching</b><br/><img src="docs/images/08_template.png" width="360"/></td>
    <td align="center"><b>Feature Matching (ORB)</b><br/><img src="docs/images/09_feature.png" width="360"/></td>
  </tr>
  <tr>
    <td align="center"><b>Enhancement (CLAHE + Sharpen)</b><br/><img src="docs/images/10_enhance.png" width="360"/></td>
    <td align="center"><b>Face Detection</b><br/><img src="docs/images/11_face.png" width="360"/></td>
  </tr>
</table>

---

## 3D Vision

Open the **3D** page from the sidebar; see [docs/3D_VISION.md](docs/3D_VISION.md) for the full workflow, API and test details.

1. **Demo scene** – generate a synthetic 192×144 depth scene (floor + three objects).
2. **Load depth... / Load colour...** – load a depth image (16-bit greyscale PNG/TIFF/BMP, millimetres) and optional RGB image; set `fx/fy/cx/cy`, depth scale and optional distortion `k1,k2,p1,p2`.
3. **Virtual-Path-Core** – start Core's headless virtual camera (`dotnet run --project VirtualPathCore.CameraBridge -- --serve --port 8080`), enter `http://127.0.0.1:8080`, then click **Fetch Core depth** or enable **Live from Core (~1 fps)**. The panel pulls `/cam1/depth` (PNG16 mm), `/cam1/rgb` (JPEG) and `/cam1/intrinsics` (JSON).
4. **View & interact** – left-drag rotate, wheel zoom, right-drag pan, double-click reset, click a point to read its XYZ coordinates.
5. **Process** – ROI box/sphere/pose/Z-range crop, median/bilateral depth filter, voxel downsample, statistical/radius outlier removal, Euclidean connected-component clustering with per-cluster selection, RANSAC/multi-plane fitting with distance statistics and plane pose, PCA/feature coarse alignment + point-to-point/point-to-plane ICP, multi-view registration and fusion.
6. **Mesh & export** – Delaunay triangulation or Surface Nets implicit reconstruction, Laplacian smoothing, boundary hole filling; export PLY point cloud, OBJ/STL mesh.
7. **3D surface matching** – create/load surface models (`.sm3d`), tune sampling distance / feature radius / inlier distance / minimum score, match the model library and overlay the best pose in green; or run the built-in demo.

---

## PLC Recipe & Alarm

The **Industrial** page includes a protocol-neutral PLC card for recipe download, readback, alarm and heartbeat operations. See [docs/PLC_PROTOCOL.md](docs/PLC_PROTOCOL.md) for the memory map, handshake sequence, adapters and tests.

- **Protocols:** `In-memory Simulator`, `S7 (S7.NetPlus)` and `Modbus RTU`.
- **Memory map:** DB1 holds 16 recipe words (`RecipeId`, `Version`, 14 parameters); DB2 holds 8 alarm words; `M10.0–M10.3` carry Request / Ack / Complete / NG and `M10.4` is heartbeat.
- **Safety/state:** readback verification, timeout retry, NG without retry, single-flight recipe cycles, alarm parsing and localized labels.
- **Simulator-only controls:** `Simulate NG` and `Seed Test Alarm` make the full flow testable without hardware.

---

## How It Works

1. **Select Source** – Choose "Local Camera", "Network Stream", or "File Replay"
2. **Configure** – For network, enter the IP address and port; for replay, pick a file with "Browse..."
3. **Connect** – Establish the video stream connection or start replaying
4. **Choose Mode** – Pick one of 12 processing algorithms
5. **Process** – Real-time processing and face detection, with FPS and timing stats
6. **Adjust** – Fine-tune Canny thresholds and re-apply (Canny / Contour modes)
7. **Scan / Detect / Match** – Point the camera at a QR code, colored object, shape, or a loaded template
8. **Save** – Take screenshots or record video at any time
9. **Load Image** – Offline analysis from image files

All processing runs asynchronously on a background thread, keeping the UI responsive.

---

## Using Your Phone as Camera

1. Install **IP Webcam** (Android) or a similar app on your phone
2. Make sure the phone and PC are on the same Wi-Fi network
3. Launch the app and note the URL (e.g., `http://192.168.1.100:8080/video`)
4. In this application:
   - Select **"Network Stream"** as the source
   - Enter the IP and port
   - Enter the **path** — the last segment of that URL (`/video` above; `/cam1` for the VirtualPath-Core virtual camera)
   - Click **Connect**

The app automatically constructs the MJPEG URL and starts streaming.

> Do not leave the path empty. Devices differ (`/video`, `/cam1`, `/stream`, …), and a wrong
> path yields a 404 — which surfaces as "can't connect" rather than any explicit error.

---

## Tuning with Replayed Footage

Line defects are often hard to reproduce on demand; replaying a recording is the fastest way to pin down thresholds.

1. Select **"File Replay"** as the source
2. Click **"Browse..."** and pick a recording (mp4 / avi / mkv / mov / wmv / m4v, or an image-sequence directory)
3. Optionally adjust:
   - **FPS** – replay pacing. Left empty, the recording's own frame rate is used. 0 means no throttling (plays as fast as possible; rarely what you want)
   - **Loop** – tick to restart from the beginning at the end of the file
4. Click **Connect**. The panel shows `current / total` frames plus a progress bar

Replay feeds the exact same processing pipeline as live capture, so detection modes, thresholds, recording, and screenshots behave identically.

> Replay needs no external service. To reproduce the "3D engine as virtual camera" setup instead, use "Network Stream" with host `127.0.0.1` and the engine's port (e.g. 8080).

---

## Production Line Statistics and MES Reporting

The **Industrial** nav item hosts the production-line card at the top.

It is **disabled by default**. The orchestration layer performs counting and MES reporting —
both have external side effects, so the user has to switch it on explicitly.

| Control | Meaning |
|---|---|
| **Enabled** | Only then does it take part in the capture chain |
| **Stable frames** | Require N consecutive frames with the same verdict (default 3) |
| **Inspection ROI** | Count only targets inside the zone. **Keep this ticked** |
| **ROI X/Y/W/H** | Zone in pixels — calibrate per camera |
| **MES gateway** | Gateway URL (default `http://localhost:9090`). Empty = local statistics only, no network |
| **MES work order ID** | Numeric `workOrderId` from MES; required by `CreateQualityRecordDTO` |
| **MES login** | Username + password for `POST /api/auth/login`; password lives in memory only |

### Why stability is not a majority vote

A verdict is only issued after N consecutive frames agree, rather than by majority vote over a
window. On a line the **timing itself carries information**: a flipping verdict means occlusion,
defocus, or motion blur, and a majority vote would freeze a transient wrong answer into the result.

### Why the ROI matters

Without it, the same-coloured decoy blocks on the back wall and the floor grid lines all satisfy
the HSV thresholds and get counted as workpieces. Measured end to end: 76 false pieces over 150
frames while only 4 were circulating; 18 with the ROI enabled.

**Missed detections are equally silent** — a wrong ROI produces no error and no warning, just a
quietly wrong yield number.

The zone's geometric reference is the engine scene's `DemoScene.InspectionX` /
`InspectionHalfWidth` (inspection station at world X = 0, half-width 0.75). The default
`(360,180,560,280)` corresponds to a **1280×720** frame; **recalibrate when the resolution or the
camera changes**. Invalid input falls back to the default rather than erroring out: a typo would
put real workpieces outside the zone, which is a silent miss too.

### MES gateway contract

Targets `mes-gateway` from [virtual-path-mes](https://github.com/Virtual-Path/virtual-path-mes)
(default port **9090**). Key points:

- `/api/quality/**` is forwarded by the gateway to `mes-quality` with `StripPrefix=1`
- **`Authorization: Bearer <JWT>` is required.** The gateway's `JwtAuthGlobalFilter` whitelist
  covers only `/api/auth/login`, `/api/auth/register`, `/actuator/**`. The quality path is not on
  it, so a missing token is a flat 401
- **Login & auto-refresh:** `POST /api/auth/login` with `{username, password}` returns
  `Result<Map>` whose `data.token` is the JWT. The client caches it in memory, re-authenticates
  once on a 401 (the default MES JWT lifetime is 24 h) and respects the gateway's login rate
  limit (5/min/IP) with a short cooldown after 4xx login failures. Passwords and tokens are never
  written to disk or logs
- The body matches `CreateQualityRecordDTO` (**camelCase**):
  `sn` / `workOrderId` / `checkType` / `checkResult` / `defectType` / `defectDesc` / …
  - `workOrderId` is **required** (numeric work order id from MES; `/api/quality/workorder-options`
    lists candidates after login)
  - `checkType` is **required** and restricted to `IPQC|FQC|OQC|巡检|首检|终检`
  - `checkResult` is `PASSED` / `FAILED`
  - strings are clipped to the DTO's `@Size` limits (`sn` 100, `workOrderNo`/`defectType` 50,
    `defectDesc`/`remark` 500) — exceeding them fails `@Valid` with a 400
- Creating a record is `POST /api/quality/record`, returning `Result<Long>`; pass / reject are
  `POST /api/quality/record/{id}/pass` and `POST /api/quality/record/{id}/fail?reason=...`
- **Business failures still return HTTP 200** and differ only in the body's `code`. This app parses
  `{code, message, data, timestamp}`: `code != 200` is Rejected and is not retried; only 5xx and
  network failures enter the retry queue

Reporting never blocks the capture thread — with the gateway unreachable, 150 frames took 346 ms
(2.31 ms/frame).

> **Unverified live**: end-to-end connectivity against a running `virtual-path-mes` stack
> (MySQL + Redis + auth + quality + gateway). The login/refresh and reporting flow is covered by
> headless tests against a local fake gateway. MES demo accounts (`admin/admin123`,
> `wangwu/admin123`) must be changed before production; an MES account needs `quality:create`.
> The password and JWT live in memory as plaintext and are never written to disk or logged.

### System integration interfaces: REST / OpenAPI / SSE / Webhook / MQTT / audit

Every settled production-line piece emits a schema-versioned event and fans out to the enabled
interfaces without blocking the capture thread. Enable/configure them under `Integration` in
`appsettings.json` (read once at startup). Full reference: [`docs/INTEGRATION.md`](docs/INTEGRATION.md).

Unified event (`schemaVersion: "1.0"`, camelCase JSON, UTC ISO-8601 timestamps):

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

**Loopback REST + OpenAPI 3 + Server-Sent Events** — enabled by default on
`http://127.0.0.1:8099` (`Integration.Api.Port`), loopback-only, no URL ACL/admin rights needed.
If `Integration.Api.Token` is non-empty every route except health and OpenAPI requires
`Authorization: Bearer <token>`.

| Route | Auth | Purpose |
|---|---|---|
| `GET /api/v1/health` | public | Liveness, service version, schema version |
| `GET /openapi.json` (also `/api/v1/openapi.json`) | public | OpenAPI 3.0.3 description with `InspectionResultEvent` schema |
| `GET /api/v1/status` | bearer if token set | Version, result count, latest event id |
| `GET /api/v1/results/latest` | bearer if token set | Newest result (404 before the first one) |
| `GET /api/v1/results?limit=N` | bearer if token set | Recent results, newest first (`1..200`, default 20) |
| `GET /api/v1/events` | bearer if token set | SSE stream: `event: result` frames with `id:` + `data:` JSON; `: ping` heartbeat every 15 s |
| `POST /api/v1/feasibility` | bearer if token set | Run quality feasibility validation from a `FeasibilityRequest` JSON body; returns the contract-v1 `FeasibilityReport` (`X-Feasibility-Id` + `Location` headers) |
| `GET /api/v1/feasibility?limit=N` | bearer if token set | Recent feasibility runs, newest first (`{count, items:[{id, storedAtUtc, report}]}`, `1..50`, default 20) |
| `GET /api/v1/feasibility/{id}` | bearer if token set | Stored `FeasibilityReport` JSON for a run id (404 when unknown) |

```bash
curl http://127.0.0.1:8099/api/v1/results/latest
curl -N -H "Authorization: Bearer <token>" http://127.0.0.1:8099/api/v1/events
curl -X POST http://127.0.0.1:8099/api/v1/feasibility -H "Content-Type: application/json" \
  -d '{"scenarioId":"scn_inspection_line","sampleCount":40,"seed":123,"algorithmProfile":"surface-defect-v1"}'
```

Feasibility requests, sample sources, report fields and PLC/multi-camera APIs are documented in
[`docs/FEASIBILITY.md`](docs/FEASIBILITY.md).

**Generic HTTP webhook** — set `Integration.Webhook.Url` (http/https) and optional
`Integration.Webhook.Token`. Each settled piece is POSTed as JSON (`Content-Type: application/json`,
optional `Authorization: Bearer <token>`), 5 s timeout.

**MQTT 3.1.1 publisher** (`Integration.Mqtt`) — dependency-free, QoS 0, one connection per event,
optional TLS with OS certificate validation, username/password sent only in the MQTT CONNECT
packet and never logged.

| Key | Meaning |
|---|---|
| `Enabled`, `Host`, `Port`, `UseTls` | Broker connection (`Port` default 1883) |
| `Username`, `Password`, `ClientId` | MQTT credentials/identity (stored in `appsettings.json` if set there) |
| `Protocol` | `json` (default) or `sparkplug_b` |
| `TopicPrefix` | JSON topic: `{TopicPrefix}/{event.deviceId}/result` (`event.deviceId` comes from `Integration.DeviceId`, falling back to the machine name) |
| `GroupId`, `EdgeNodeId`, `DeviceId` | Sparkplug B topic: `spBv1.0/{GroupId}/DDATA/{EdgeNodeId}/{DeviceId}` (uses `Mqtt.DeviceId`) |

- **JSON mode** publishes the complete event JSON.
- **Sparkplug B mode** publishes a protobuf `Payload` (`timestamp`, `seq`, `metrics`) with typed
  metrics: `eventId`, `deviceId`, `source`, `sn`, `passed`, `verdict`, `stableFrames`,
  `confidence`, optional `defectType`/`defectDesc`, `passedCount`, `failedCount`, `yieldRate`,
  optional `workOrderId`. This is a DDATA data-message publisher only — Sparkplug NBIRTH/DBIRTH
  birth certificates, STATE and command subscriptions are **not** implemented.

**Audit log** (`Integration.Audit`) — enabled by default, writes the application log as JSON Lines
(`{"timestampUtc":"…","level":"INFO","message":"…"}`) on a background writer to
`%LOCALAPPDATA%/VirtualPathVision/audit.jsonl` (`Path` supports `%ENV%` expansion; set
`Enabled: false` to disable).

**Not implemented yet (vendor SDK / hardware / larger scope):** OPC UA Server, GenICam / GigE
Vision / USB3 Vision / ONVIF / RealSense / OpenNI camera stacks, EtherNet/IP / PROFINET /
Mitsubishi MC Protocol / Omron FINS / Beckhoff ADS / SECS-GEM, glTF/ROS 2 exchange, TensorRT /
Triton inference serving, and Windows Event Log / Syslog / OpenTelemetry exporters. Live MQTT
brokers and secure OPC UA servers have not been exercised against real deployments in CI — the
protocol code is covered by headless tests against local fake HTTP/TCP endpoints and unit tests.

### Multi-cloud services

The **Cloud** page now goes beyond the original AWS-only cards (full guide: [`docs/CLOUD.md`](docs/CLOUD.md)):

- **Object storage** — AWS S3, Alibaba Cloud OSS (`aliyun-oss`), Tencent COS (`tencent-cos`), Huawei OBS
  (`huawei-obs`), Cloudflare R2, Backblaze B2, DigitalOcean Spaces, Wasabi, Google Cloud Storage (S3
  HMAC), MinIO / custom S3-compatible gateways and Azure Blob container SAS. Initialize All runs a real
  health check before showing Connected. Uploads cover JPEG screenshots, recordings (extension/MIME
  derived from the source file, e.g. `.mp4` → `video/mp4`) and normalized JSON reports.
- **NG alert push** — DingTalk, WeCom, Feishu/Lark, Slack, Microsoft Teams and generic Bearer webhook.
  DingTalk/Feishu append optional HMAC-SHA256 signatures; DingTalk/WeCom/Feishu business error codes are
  checked even on HTTP 200. Send Alert posts the current mode and counters.
- **Cloud vision inference** — KServe v2 / Triton / OVMS endpoints (OpenCV preprocessing to an NCHW
  FP32 RGB tensor, top-1 label/confidence, optional bearer token) or a generic JSON endpoint
  (`{model, image_base64, image_mime}`). Run Cloud Inference uses the current preview frame.
- **Legacy AWS specifics** — IoT Core now requires the real device certificate and private key (the
  unauthenticated fallback was removed); Lambda invocation and the benchmark/CloudFormation dry-run
  path remain available.

All cloud HTTP/SDK paths are covered by `CloudTests` against fake HTTP handlers; live provider
accounts and inference services are not exercised in CI, so validate credentials/endpoints before
production use.

### Pairing with the 3D engine as a virtual camera

Start from the upstream [Virtual-Path-Core](https://github.com/Virtual-Path/virtual-path-core) repository; its `VirtualPathCore.CameraBridge` project lives at the repository root:

```bash
git clone https://github.com/Virtual-Path/virtual-path-core.git
cd virtual-path-core
dotnet run --project VirtualPathCore.CameraBridge -- --serve --port 8080 --scene inspection-line
```

In this app: source **"Network Stream"**, host `127.0.0.1`, port `8080`, path **`/cam1`**, Connect.
Use `--scene inspection-line` for the factory line shown below (other presets: `palletizing`,
`bin-picking`, `assembly`, `measurement`, `surface-defect`); omit it for the animated demo line.

The engine logs `[serve] client connected: <addr>` and `[serve] streaming... frame N`. If you see
`[serve] rejected /xxx (only /cam1 is served)` repeating, the path is wrong.

<p align="center">
  <img src="docs/images/12_engine_virtual_camera.png" alt="3D engine as a virtual camera" width="820"/>
  <br/>
  <sub>VirtualPath-Core's <code>inspection-line</code> scene streaming into this app: conveyor, mixed
  workpieces, inspection gantry, control cabinet and robot arm. The status bar shows
  <code>Connected</code> on <code>http://127.0.0.1:8080/cam1</code>; the axis gizmo bottom-left is the
  engine's own overlay, which is what tells you this is a rendered 3D scene rather than a real lens.</sub>
</p>

### Surface inspection in the operator console

The surface detector is not a side demo: it ships as the 12th processing mode, **Surface Defect** (index 11), so the measured code is the code running on the line.

- Accepts any source, including the 3D engine's `/cam1` MJPEG stream.
- Reuses the production-line card's ROI, so inspection runs on the fixture area rather than walls or conveyor background.
- Sensitivity 0.20–0.95 (default 0.60). The result card reports `NG Scratch score=0.53 findings=1 focus=39 7.8 ms`.
- The line counter receives a fixed `"surface"` tracking signature plus an explicit part verdict; a 3-frame stability filter gates the count, so an OK→NG flip is not counted as a new part.
- **Save NG evidence** writes an annotated PNG only when a part transitions to NG (not on every frame). Default `%LOCALAPPDATA%\VirtualPathVision\surface-evidence`; override with `VPV_EVIDENCE_DIR`.
- Frames with no part or low focus are displayed but never counted as pass or fail.

<p align="center">
  <img src="docs/images/14_surface_camera.png" alt="Surface inspection over a live MJPEG stream" width="820"/>
  <br/>
  <sub>Live <code>127.0.0.1:8098/video</code> run: raw frame on the left, detector overlay on the right
  (<code>NG Scratch score=0.53</code>). The same source configuration works with the engine's <code>/cam1</code>;
  the local MJPEG harness is used here so the result is reproducible without the engine running.</sub>
</p>

<table>
  <tr>
    <td align="center"><b>Mode, sensitivity and result card</b><br/><img src="docs/images/13_surface_inspection.png" width="400"/></td>
    <td align="center"><b>NG evidence written to disk</b><br/><img src="docs/images/15_surface_evidence.png" width="400"/></td>
  </tr>
</table>

> **Failure case kept on purpose:** dataset sample `0401` (ground truth *scratch*) is classified as
> **Spot**, score 0.33, with the scratch split into fragments. It is the same class confusion the
> benchmark reports in §8.3, now visible in the operator UI rather than hidden by the API.

---

## Benchmark & agentic inspection CLI

The repository also ships a headless benchmark and an agentic re-inspection loop, so the
inspection quality is measured rather than asserted:

- **`VirtualPathVision.Inspection`** — two-scale OpenCV 5 defect detector (scratches, spots,
  low-contrast stains), image-quality metrics, re-inspection agent, evidence renderer.
- **`VirtualPathVision.Benchmark`** — CLI: `dataset`, `eval`, `agent`, `probe`, `aws`, `all`.
- **`infra/template.yaml`** — S3 evidence lake + Lambda aggregation + CloudWatch + SNS.

```powershell
# dataset → evaluation → agent loop → dry-run AWS
dotnet run --project VirtualPathVision.Benchmark -- all

# real AWS (after deploying infra/template.yaml)
dotnet run --project VirtualPathVision.Benchmark -- aws
```

Measured on 800 synthetic parts (seed `20261026`): **precision 100.00 %, recall 86.00 %,
F1 92.47 %, p95 13.75 ms (102 FPS)**; **34.5 %** of parts triggered a vision-driven
re-inspection before the final action, and the agent loop agrees with ground truth on **92.88 %**
of parts. Classic image tools are covered by deterministic synthetic regressions (shape
classification, HSV hue wrap, ORB/RANSAC inlier verification, barcode upscaling/rotation, face
size filtering, Sobel orientation invariance).

Read: [technical report](docs/TECHNICAL_REPORT.md) ·
[architecture](docs/ARCHITECTURE.md) ·
[benchmark artifacts](artifacts/README.md) ·
[AWS deployment](infra/README.md).

---

## Known Limitations

- **Closing the app with a camera open takes up to ~1 second.** That is the upper bound of the
  wait for the capture loop to stop — the capture thread may be blocked inside the backend's
  `Read()` and unable to observe the stop flag. When the loop exits promptly it is usually tens of
  milliseconds. **A permanent hang no longer occurs.**
- **Physical cameras (MSMF) have not been verified end to end.** The above is based on file replay
  and network streams. MSMF's `Read()` blocking behaviour differs; suspect it first if closing
  becomes slow with a real camera.
- **Production-line counts are not persisted** — they restart from zero.

---

## Project Structure

```
├── VirtualPathVision/               # Application project
│   ├── App.xaml / App.xaml.cs       # Application entry, DI container, global exception handling
│   ├── MainWindow.xaml / .cs        # Main UI, navigation and event orchestration
│   ├── SettingsWindow.xaml / .cs    # Settings dialog (language + theme)
│   ├── PlcResultBindingWindow.xaml / .cs # PLC result binding dialog (PASS/NG/RECHECK grid, publish + read back)
│   ├── ThemeService.cs              # Light / Dark / System theme switching
│   ├── TranslationService.cs        # i18n singleton with INotifyPropertyChanged
│   ├── UserSettings.cs              # Thread-safe, atomic reader/writer for user_settings.json
│   ├── AppConfig.cs                 # Typed binding for the AI / AWS / Integration config sections
│   ├── AppLogger.cs                 # Bounded logging service (singleton, UI-thread marshalled)
│   ├── app.manifest                 # PerMonitorV2 DPI awareness
│   ├── appsettings.json             # Industrial / AI / AWS / Integration parameters (read once at startup)
│   ├── Resources/
│   │   ├── Strings.resx             # Chinese resource strings (fallback)
│   │   └── Strings.en.resx          # English resource strings
│   ├── Themes/
│   │   ├── LightTheme.xaml          # Apple-style light palette + control styles
│   │   └── DarkTheme.xaml           # Apple-style dark palette + control styles
│   ├── Views/                       # One UserControl per page
│   │   ├── CameraPanel.xaml / .cs   # Home: capture, preview, screenshot / record
│   │   ├── ProcessingPanel.xaml / .cs   # 12 processing modes + thresholds
│   │   ├── AIPanel.xaml / .cs       # YOLO detection, tracking, digital twin
│   │   ├── Vision3DPanel.xaml / .cs  # 3D depth → point cloud, filters, fitting, registration, matching
│   │   ├── Controls/PointCloudView.cs # Software-rendered interactive 3D point cloud viewer
│   │   ├── CloudPanel.xaml / .cs    # Multi-cloud storage / alert push / cloud inference + AWS IoT / Lambda
│   │   ├── IndustrialPanel.xaml / .cs   # Modbus / OPC UA / scanners / work report / PLC result binding entry
│   │   ├── ProductionLineCard.xaml / .cs # Production-line card (counts / yield / MES)
│   │   ├── FeasibilityPanel.xaml / .cs  # Quality feasibility form + report summary / breakdown / evidence
│   │   ├── MultiCameraPanel.xaml / .cs  # Camera registry editor + live status list (Start/Stop)
│   │   └── LogPanel.xaml / .cs      # Application log
│   ├── AI/                          # Active perception, Kalman tracking, digital twin, defect rules
│   ├── Cloud/                       # Multi-cloud services (no extra packages)
│   │   ├── CloudStorageOptions.cs   # Provider catalog (AWS/OSS/COS/OBS/R2/B2/DO/Wasabi/GCS/MinIO/Azure) + factory
│   │   ├── ICloudStorageService.cs  # Provider-neutral storage contract
│   │   ├── S3Service.cs             # S3-compatible uploads, listing, presigned URLs, health check
│   │   ├── AzureBlobStorageService.cs # Azure Blob container SAS uploads/listing/health
│   │   ├── CloudNotificationService.cs # DingTalk/WeCom/Feishu/Slack/Teams/generic alert push
│   │   ├── CloudVisionInferenceClient.cs # KServe v2 / Triton + generic JSON vision inference
│   │   ├── IoTService.cs            # AWS IoT Core X.509 mTLS publisher
│   │   └── LambdaClient.cs          # AWS Lambda client
│   ├── Industrial/                  # Device drivers + line orchestration
│   │   ├── ModbusTcpDriver.cs       # Modbus TCP
│   │   ├── OpcUaDriver.cs           # OPC UA
│   │   ├── SerialScanDriver.cs      # Serial barcode scanner
│   │   ├── TcpScanDriver.cs         # TCP barcode scanner
│   │   ├── StabilityFilter.cs       # N-consecutive-frame stability (deliberately no majority vote)
│   │   ├── ProductionLineService.cs # Orchestration: detect → stabilise → count → report
│   │   ├── ModbusRegisterOrder.cs   # 16/32-bit register layouts (ABCD/BADC/CDAB/DCBA)
│   │   ├── MesClient.cs             # MES gateway client (see the contract above)
│   │   └── Plc/                     # Protocol-neutral PLC recipe/alarm + inspection result binding
│   │       ├── InspectionPlcBinding.cs # PASS/NG/RECHECK + order/SN → PLC points (default M20.0–M20.3)
│   │       ├── PlcResultPublisher.cs   # Serialised publish, optional DB3 words, readback
│   │       └── PlcResultBindingController.cs # Binding dialog logic: address grid parsing, publish / read back
│   ├── CameraBridge/                # Virtual-Path-Core CameraBridge live source adapter
│   │   ├── CameraBridgeClient.cs    # Intrinsics, depth PNG16, RGB JPEG, MJPEG pairing + retry/reconnect
│   │   ├── CameraBridgeHttpTransport.cs # Bare request-line fallback for Core's early-closing HTTP server
│   │   ├── CameraBridgeImageCodec.cs # 16-bit depth PNG → mm, JPEG/PNG → RGB ColorFrame
│   │   ├── MjpegMultipartReader.cs  # multipart/x-mixed-replace parser
│   │   └── CameraBridgeModels.cs, CameraBridgeOptions.cs, CameraFrame.cs
│   ├── Feasibility/                 # Contract-v1 quality feasibility validation
│   │   ├── FeasibilityValidator.cs  # Synthetic / dataset / live samples → report + evidence
│   │   ├── SyntheticFeasibilityGenerator.cs # Deterministic mm-scaled defect samples
│   │   ├── FeasibilityModels.cs     # Request/report DTOs (feasibility-report.v1)
│   │   ├── FeasibilityRunService.cs # Run ids + bounded report store for REST
│   │   └── FeasibilityPanelController.cs # Feasibility page logic: form → request, run/cancel, save report
│   ├── MultiCamera/                 # Multi-camera registry + concurrent session manager
│   │   ├── CameraRegistry.cs        # Thread-safe registry, status/intrinsics cache, JSON persistence
│   │   ├── MultiCameraManager.cs    # Per-camera sessions, frame routing, restart/fault isolation
│   │   └── MultiCameraPanelController.cs # Camera page logic: editor validation, add/update/remove, JSON persistence, start/stop
│   ├── Integration/                 # Outbound/inbound system integration (no extra packages)
│   │   ├── IntegrationHub.cs        # Fan-out: store + REST/OpenAPI/SSE + webhook + MQTT + audit
│   │   ├── LocalApiServer.cs        # Loopback REST/OpenAPI/SSE over TcpListener
│   │   ├── WebhookPublisher.cs      # Generic JSON webhook with optional bearer token
│   │   ├── MqttPublisher.cs         # Raw MQTT 3.1.1 + Sparkplug B protobuf DDATA
│   │   ├── AuditLogWriter.cs        # Background JSON Lines audit writer
│   │   ├── InspectionResultEvent.cs # Unified schema v1.0 event
│   │   └── InspectionResultStore.cs # Ring buffer + live SSE subscriptions
│   ├── Components/                  # Capture + image-processing components
│   │   ├── VideoStreamUrl.cs        # Stream scheme/URL validation and assembly
│   │   ├── ImageSequenceReplay.cs   # Sorted image-folder replay enumeration
│   │   └── RecordingComponent.cs    # MP4/H.264 → mp4v/MJPG → AVI fallback recording
│   ├── Converters/                  # Value converters (log level → colour, …)
│   └── face_detection_yunet_2023mar.onnx
├── VirtualPathVision.Tests/         # Headless regression tests (943 assertions, incl. 27 PLC protocol + 48 PLC result-binding + 37 Modbus TCP loopback + 20 live CameraBridge + 17 soak/load + 58 UI controller + 20 WPF UI smoke + 11 localization parity checks)
│   ├── ProductionLineTests.cs       # Stability, target tracking, MES protocol and payloads
│   ├── ShutdownDeadlockTests.cs     # Shutdown deadlock, Dispose idempotency
│   ├── InspectionTests.cs           # Detector recall/FP, edge margin, agent escalation and re-plan
│   ├── IntegrationTests.cs          # REST/OpenAPI/SSE, webhook, MQTT + Sparkplug, audit
│   ├── InteropTests.cs              # Stream URLs, replay, recording, Modbus32, OPC UA, AI manifest, PLY/PCD/OBJ/STL, calibration YAML
│   ├── CloudTests.cs                # Storage catalog/Azure, alert push signatures/payloads, KServe/Generic inference
│   ├── CameraBridgeTests.cs         # Fake CameraBridge server: intrinsics, PNG16 depth, MJPEG, retry/reconnect/cancel
│   ├── FeasibilityTests.cs          # Copied contract fixtures, synthetic/dataset/live runs, math, REST endpoints
│   ├── PlcResultBindingTests.cs     # PASS/NG/RECHECK + order/SN writes and readback on the in-memory PLC
│   ├── ModbusLoopbackTests.cs       # Real NModbus TCP slave loopback: PlcResultPublisher over ModbusTcpPlcClient, recipe/alarms/binding coexist, ModbusTcpDriver
│   ├── MultiCameraTests.cs          # Registry CRUD/persistence + manager routing/fault isolation/recovery
│   ├── LiveCameraBridgeTests.cs     # Real VirtualPathCore.CameraBridge --serve process: intrinsics/depth/RGB/MJPEG, reconnect, live feasibility + REST
│   ├── CameraBridgeLoadTests.cs     # Real Core soak (VPV_SOAK_SECONDS) + MultiCameraManager load against 4-8 fake servers (VPV_LOAD_*)
│   ├── UiControllersTests.cs        # Feasibility / PLC binding / multi-camera panel controllers (headless)
│   ├── UiSmokeTests.cs              # STA WPF smoke: real App resources/theme, panels + PLC dialog + MainWindow off-screen, EN/中文
│   ├── LocalizationParityTests.cs   # Strings.resx / Strings.en.resx: XML parse, duplicate keys, identical key sets, no empty values
│   ├── FakeCameraBridgeServer.cs    # In-process fake CameraBridge (TcpListener) + image/wait helpers
│   └── contracts/                   # Copied feasibility-report.v1 schema + example (source noted in README)
├── VirtualPathVision.Inspection/    # Headless detector, agent loop, dataset and evaluation
├── VirtualPathVision.Vision3D/      # Framework-free 3D vision algorithms (pure C#)
│   ├── PointCloudIo.cs              # PLY (ASCII/binary LE/BE) + PCD (ASCII/binary) read/write
│   ├── MeshIo.cs                    # OBJ/STL read/write
│   └── CameraCalibrationIo.cs       # OpenCV YAML + ROS camera_info export
├── docs/QUICKSTART.md               # 5-minute no-hardware tour (EN + 简体中文 summary)
├── docs/3D_VISION.md                # 3D vision guide: usage, algorithms, API and tests
├── docs/FEASIBILITY.md              # CameraBridge adapter, feasibility API/report, PLC result binding, multi-camera, WPF panels, live validation
├── scripts/verify-live-camerabridge.ps1 # Standalone live smoke check against the real Core CameraBridge process
├── scripts/verify-camerabridge-load.ps1 # Standalone soak (default 300 s real Core) + 8-camera 720p load run (env/param configurable)
├── docs/INTEGRATION.md              # REST/OpenAPI/SSE, webhook, MQTT/Sparkplug B, audit contract
├── docs/CLOUD.md                    # Multi-cloud storage, alert push, inference, AWS IoT/Lambda guide
├── VirtualPathVision.Benchmark/   # CLI: dataset / eval / agent / probe / aws / all
├── infra/                           # CloudFormation stack + AWS deploy and verification notes
├── docs/                              # Technical report, architecture, 3D/PLC guides, brand kit
├── TestImages/                      # Synthetic test images (scene, templates, generated face)
├── docs/images/                     # Screenshots used by this README
```

### Key Architecture

| Component | Responsibility |
|-----------|----------------|
| `VideoCaptureComponent` | Three sources: `LocalCamera` (selectable index) / `NetworkStream` (full rtsp/http URL or scheme+host+port+path) / `FileReplay` (video file or sorted image-sequence folder); streams auto-fallback across APIs (ANY → DSHOW → MSMF); replay supports pacing and looping. Native handles are released only *after* the capture loop has actually exited |
| `ImageDisplayComponent` | Batched `Dispatcher.Invoke` for dual-image update |
| `ImageProcessingComponent` | 5 classic modes: Canny, Sobel, Laplacian, Binary Threshold, Contour Detection; color inputs use per-channel edges/gradients so red/blue isoluminant shapes keep their borders |
| `FaceDetectionComponent` | OpenCV 5 `FaceDetectorYN` (YuNet ONNX) — bounding box + 5 landmarks + confidence; degrades gracefully to "unavailable" if the model is missing |
| `BarcodeDetectionComponent` | ZXing.Net decoding of QR/DataMatrix/EAN/UPC/Code128/Code39, frame-throttled with result caching |
| `ColorDetectionComponent` | HSV `InRange` masks + morphology + contours for 9 preset colors, plus click-to-pick custom sampling. Can optionally emit each target's centre and bounding box — the orchestration layer needs positions to tell "another frame of the same part" from "a new part" |
| `TemplateMatchComponent` | `MatchTemplate` (CCoeffNormed) with threshold gating and score overlay |
| `ShapeDetectionComponent` | Color-aware Canny + hole contours inside closed edge loops + convex-hull approximation/circularity/roundness; filters small text, elongated lines and high-interior-density QR/barcode regions; shares the Canny threshold sliders |
| `FeatureMatchComponent` | ORB keypoints + BFMatcher ratio test + RANSAC homography, draws perspective detection box |
| `EnhancementComponent` | CLAHE histogram equalization + unsharp masking |
| `SurfaceInspection` (desktop) | Runs the shared `DefectDetector` inside `MainWindow` on the ROI snapshot; fixed track signature + explicit verdict feed the line counter; NG evidence is written once per OK→NG transition |
| `RecordingComponent` | `VideoWriter` recording: `.mp4` tries `avc1` → `mp4v` → `MJPG`, falls back to AVI/MJPG when the container/codec is unavailable |
| `ModbusTcpDriver` | Modbus TCP master with batch read, FC16 multiple write, and U32/F32 helpers for ABCD/BADC/CDAB/DCBA register orders |
| `OpcUaDriver` | OPC UA client with optional username/password identity, security policy/mode selection, batch `ReadNodesAsync` and `SubscribeAsync` monitored items |
| `IntegrationHub` | Fans each settled piece out to the in-memory store + SSE subscribers, optional webhook, optional MQTT/Sparkplug B publisher and JSONL audit log |
| `Cloud services` | Provider-neutral object storage (`S3Service` + `AzureBlobStorageService`), alert push (`CloudNotificationService`) and vision inference (`CloudVisionInferenceClient`) with health checks, provider presets and headless tests; see [docs/CLOUD.md](docs/CLOUD.md) |
| `ThresholdParameterComponent` | Validates input and fires `OnThresholdsChanged` |
| `TranslationService` | `INotifyPropertyChanged` singleton, `ResourceManager`-backed, fires full refresh on culture switch |
| `StabilityFilter` | Issues a verdict only after N consecutive frames agree; a flip resets the run, and a timeout invalidates it. **Deliberately not a majority vote** — see above |
| `ProductionLineService` | Orchestration: detect → stabilise → count → report. Target tracking uses signature + nearest-neighbour distance rather than position bucketing, which does not hold for moving parts |
| `MesClient` | MES gateway client; logs in via `/api/auth/login`, caches the JWT in memory, re-authenticates once on 401, clips DTO fields and distinguishes 4xx (no retry) from 5xx (exponential backoff); reporting never blocks the capture thread |
| `CameraBridgeClient` | Live source adapter for Core's CameraBridge: validates intrinsics JSON, decodes 16-bit depth PNG to millimetres, fetches RGB JPEG, pairs MJPEG frames with depth/intrinsics, retries/reconnects with exponential backoff and tracks Connected/Reconnecting/Error plus last-frame time |
| `FeasibilityValidator` + REST | Evaluates deterministic synthetic, dataset-folder or live CameraBridge samples with `DefectDetector` / `InspectionAgent`, computes detection/FP rates, per-type breakdown and minimum detectable size, writes evidence + `feasibility-report.json`, and serves contract-v1 reports at `POST/GET /api/v1/feasibility` |
| `PlcResultPublisher` + `InspectionPlcBinding` | Writes PASS/NG/RECHECK to configurable PLC bits (default M20.0–M20.3 incl. ready latch) with optional 16/32-bit order id and ASCII SN words, then reads everything back; serialised and safe alongside the recipe handshake |
| `CameraRegistry` + `MultiCameraManager` | Thread-safe camera registry (endpoint URL or local device index, enabled flag, cached intrinsics, status/FPS/last-frame/error) with JSON persistence; runs one supervised CameraBridge session per enabled camera with per-camera frame handlers, status events and automatic reconnect |
| `AppLogger` | Singleton with INFO/WARN/ERROR levels; capped at 2000 entries and marshalled onto the UI thread so it is safe to call from the capture thread |

> **Threading convention:** capture runs on a background thread, so **UI updates on the
> real-time path are always non-blocking** — per-frame refreshes go through `InvokeUi`
> (in-flight de-duplication, latest frame wins), one-shot events through `PostUi`
> (no de-duplication; dropping one is unrecoverable). A blocking `Dispatcher.Invoke` makes
> the capture thread wait for the UI thread, and while closing, the UI thread may be
> waiting on the capture thread — which is exactly how this project used to hang forever.

---

## Internationalization

- Default language is **English** (click **EN/中** in the title bar to switch to Chinese)
- All user-facing UI labels are managed via `.resx` resource files
- To add a new language: copy `Strings.en.resx`, rename to `Strings.xx.resx`, and translate the values

> **Note:** diagnostic log messages emitted by the drivers are still written in
> Chinese. They appear in the **Log** panel and are not translated yet.

---

## Requirements

- .NET 8 SDK (build only; the release package below is self-contained)
- Windows 10/11 with WPF support
- NuGet packages (restored automatically):
  - `OpenCvSharp5` – OpenCV 5 bindings
  - `OpenCvSharp5.runtime.win` – Native OpenCV binaries
  - `OpenCvSharp5.WpfExtensions` – `BitmapSource` conversion
  - `ZXing.Net` – QR code and barcode decoding
  - `AWSSDK.S3` / `AWSSDK.Lambda` / `AWSSDK.SimpleNotificationService` – AWS integration
  - `NModbus` / `OPCFoundation.NetStandard.Opc.Ua.*` – industrial protocols
  - `Microsoft.Data.Sqlite` – local work-report storage

### Configuration

`VirtualPathVision/appsettings.json` is read **once at startup** — editing it takes
effect after restarting the application. `user_settings.json` (written next to the
executable) persists UI preferences such as language, theme and sidebar state.

| Section | Keys |
|---------|------|
| `Industrial` | Modbus TCP, OPC UA, serial scanner, TCP scanner, work-report database |
| `AI` | YOLO model path, confidence / NMS thresholds, input size, trail settings, DNN backend/target |
| `AWS` | Region, S3 bucket, IoT endpoint + certificate paths, topic prefix, Lambda function |
| `Integration` | Device id, loopback API (enabled/port/token), webhook (URL/token), MQTT/Sparkplug B broker and topics, audit log path |
| `Cloud` | Storage provider/endpoint/bucket/region/keys/prefix, alert push provider/webhook/secret/token, inference protocol/endpoint/model/size/labels/token |

---

## Getting Started

> **In a hurry?** Follow the [5-minute no-hardware quickstart](docs/QUICKSTART.md) — it tours image processing, 3D vision, the PLC in-memory simulator, quality feasibility and the Cameras page with **no camera, PLC, cloud credentials or Virtual-Path-Core**. (English guide with a 简体中文 summary at the end.)

### Download (no build required)

Grab the latest self-contained package from [Releases](../../releases/latest):

1. Download `VirtualPathVision-win-x64-vX.Y.Z.zip`
2. Extract it to any folder
3. Run `VirtualPathVision.exe`

> **Release note:** `v3.4.0` adds the MES login/work-order flow, standard integration interfaces (loopback REST/SSE, webhook, MQTT/Sparkplug B DDATA), multi-cloud storage/alert/inference services, camera/recording/protocol/3D interop upgrades, UI polish, and an image-processing accuracy audit (benchmark recall 86.00 %, F1 92.47 %, agent agreement 92.88 %). Thanks to [@rajvveer](https://github.com/rajvveer) for [PR #9](https://github.com/Virtual-Path/virtual-path-vision/pull/9). `v3.3.0` added the 3D Vision workspace and PLC recipe/alarm layer.

### Build from source

```bash
# Clone the repository
git clone https://github.com/virtual-path/virtual-path-vision.git
cd virtual-path-vision

# Restore and build
dotnet restore
dotnet build -c Release

# Run
dotnet run --project VirtualPathVision/VirtualPathVision.csproj
```

Or open `VirtualPathVision.sln` in Visual Studio 2022 and press **F5**.

### Try the bundled test images

Open `TestImages/` from the Load Image dialog:

| Image | What to test |
|-------|--------------|
| `test_scene.png` | All processing modes – edges, contours, shapes, colors, QR (`https://github.com/virtual-path/virtual-path-vision`) and barcode (`OPENCV5`) |
| `template_green.png` | Template Matching (green square, score ≈ 1.0) |
| `template_qr.png` | Feature Matching (texture-rich QR crop) |
| `face_sample.png` | Face Detection (synthetic illustrated face) |

---

## Tech Stack

| Technology      | Description                     |
|-----------------|---------------------------------|
| `WPF`           | UI framework for Windows apps   |
| `OpenCvSharp5`  | .NET wrapper for OpenCV 5       |
| `AWS SDK v4`    | S3-compatible storage / Lambda / SNS / IoT integration |
| `ZXing.Net`     | QR code and barcode decoding    |
| `C#`            | Primary programming language    |
| `XAML`          | UI design and layout            |
| `.resx`         | Resource files for i18n         |

---

## Roadmap

See the pinned [roadmap](https://github.com/Virtual-Path/virtual-path-vision/issues/8) for v3.5 → v4.0.
Good entry points are [`good first issues`](https://github.com/Virtual-Path/virtual-path-vision/labels/good%20first%20issue)
and [`help wanted`](https://github.com/Virtual-Path/virtual-path-vision/labels/help%20wanted).

---

## Contributing

Contributions are welcome! Please read [CONTRIBUTING.md](CONTRIBUTING.md) and the
[Code of Conduct](CODE_OF_CONDUCT.md). Questions and ideas are welcome in
[Discussions](https://github.com/Virtual-Path/virtual-path-vision/discussions).
Security issues should be reported per [SECURITY.md](SECURITY.md).

---

## License

Released under the [GNU General Public License v3.0](LICENSE).
Third-party dependencies, the bundled YuNet model, and font licences are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

© 2026 xianshi3 and contributors.
