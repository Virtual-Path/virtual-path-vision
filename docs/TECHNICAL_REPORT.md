# VirtualPath Vision — Technical Report

**Industrial surface inspection with an agentic re-inspection loop**

> Edge inference on Windows with OpenCV 5, a deterministic synthetic benchmark with pixel-level ground truth, and an AWS evidence lake that keeps every decision auditable.

---

## 1. Executive summary

VirtualPath Vision is a working industrial vision console (WPF + OpenCvSharp 5). This submission adds a **headless inspection pipeline** that turns the console's frame processing into a measurable, auditable product:

- **A two-scale OpenCV 5 defect detector** for scratches, spots and low-contrast stains, with explicit edge exclusion and image-quality metrics.
- **The detector in the operator console**: Surface Defect mode with the production-line ROI, a stabilised line verdict and evidence written once per NG transition.
- **An agentic inspection loop** where the visual result changes the next action: re-acquire, re-inspect with different parameters, quarantine for human review, reject, or pass — every step is written to a JSONL trace.
- **A reproducible benchmark**: 800 synthetic parts with exact labels and bounding boxes, 120.7 MB, generated from a fixed seed.
- **An AWS path** (S3 + Lambda + CloudWatch + SNS) that stores evidence and aggregates batch metrics.
- **A standard integration layer** inside the console: loopback REST + OpenAPI 3 + SSE, generic webhook, dependency-free MQTT 3.1.1 / Sparkplug B DDATA publisher, JSONL audit trail and MES login/JWT refresh with `workOrderId` binding. It is covered by local headless tests (943 assertions total, no cloud credentials or hardware required), together with the M7 layer: CameraBridge live source adapter, contract-v1 quality feasibility reports (`POST /api/v1/feasibility` and the **Feasibility** page), PLC result binding (dialog included, plus a real NModbus TCP slave loopback for `ModbusTcpPlcClient`), a multi-camera registry/manager (**Multi-Camera** page), live validation + soak/load against the real Core `VirtualPathCore.CameraBridge --serve` process (skipped gracefully when the sibling Core repo is unavailable), an off-screen STA WPF UI smoke of the panels/dialog/MainWindow in EN + 中文, and localization parity checks for both `.resx` files (see [`FEASIBILITY.md`](FEASIBILITY.md)).

Headline results on the 800-part benchmark (sensitivity 0.60, single thread):

| Metric | Value |
|---|---|
| Precision | **100.00 %** (0 false alarms in 400 good parts) |
| Recall | **86.00 %** |
| F1 | **92.47 %** |
| Image-level accuracy | **93.00 %** |
| Defect-class accuracy (within true positives) | **89.24 %** |
| Localization mean IoU | **0.618** |
| Latency p50 / p95 | **9.29 ms / 13.75 ms** |
| Throughput | **101.7 FPS** |

The agent processed the same 800 parts end to end: 455 pass, 198 reject, 146 quarantine, 1 escalate. **276 parts (34.5 %)** triggered a vision-driven re-inspection before the final action — that is the measurable difference between "a detector" and "an agent". The agent loop agrees with ground truth on **92.88 %** of parts, up from 85.50 % after fixing how re-inspection clears residual defects (§8.2).

---

## 2. Why this problem

The existing console already streams frames, applies color/shape/template tools and reports to a MES. What it could not do is answer three questions a production engineer actually asks:

1. **How good is the inspection?** No labelled benchmark, no precision/recall, no latency distribution.
2. **What happens when the image is bad?** A single frame either passes or fails; focus and exposure were not part of the decision.
3. **Can we prove why a part was rejected?** Screenshots existed, but not a machine-readable trace of *which observation caused which action*.

The result is not a demo of a detector; it is a closed loop with evidence.

---

## 3. System overview

![Architecture](architecture.svg)

*Source: `docs/architecture.svg`. Editable Mermaid version: `ARCHITECTURE.md`.*

| Layer | Component | Responsibility |
|---|---|---|
| Acquisition | `VirtualPathVision/Components/VideoCaptureComponent.cs`, `VideoStreamUrl.cs`, `ImageSequenceReplay.cs` | Local camera (index), RTSP/RTMP/HTTP network stream URL, video file or image-sequence replay, MP4/AVI recording |
| Virtual camera | `VirtualPath-Core/.../CameraBridge` | headless offscreen render → `/cam1` MJPEG |
| Detection | `VirtualPathVision.Inspection/DefectDetector.cs` | part mask, two-scale response, classification, scoring |
| Decision | `VirtualPathVision.Inspection/Agent/InspectionAgent.cs` | re-acquire / re-inspect / quarantine / reject / pass |
| Execution | `ILineActuator`, `MesClient` | conveyor, diverter, andon, MES login + quality record report |
| System integration | `VirtualPathVision/Integration/` | loopback REST/OpenAPI/SSE, webhook, MQTT/Sparkplug B, JSONL audit |
| Benchmark | `SyntheticDataset.cs` + `EvaluationRunner.cs` | labels, metrics, failure cases |
| Evidence | `EvidenceRenderer.cs`, `EvidencePackager` | annotated JPEG + JSON per part |
| Operator UI | `MainWindow.ProcessByMode` + `ProcessingPanel` | Surface Defect mode, ROI reuse, line verdict, on-transition NG evidence |
| Cloud | `infra/template.yaml` | S3, Lambda, CloudWatch, SNS |

The desktop app is no longer only a viewer: **Surface Defect** is the 12th processing mode and calls the same `DefectDetector` as the benchmark. The headless CLI remains for reproducible measurement, but both paths reference `VirtualPathVision.Inspection`, so the measured code is the shipped code.

Desktop path: `VideoCaptureComponent` (local camera / file / image sequence / RTSP-RTMP-HTTP stream, including the engine's `/cam1`) → `MainWindow.ProcessByMode` (ROI crop, detection, coordinates mapped back to the full frame) → `ProductionLineService` (3-frame stability through an explicit verdict) → optional evidence PNG, MES quality record report and `IntegrationHub` event. The capture thread never reads WPF controls directly; line settings are snapshotted on the UI thread (`_lineEnabled`, `_lineUseRoi`, `_lineRoi`). Reading `LineCard` from the capture thread used to crash the app, and the snapshot is the fix.

---

## 4. OpenCV 5 pipeline

### 4.1 Part localization

`Cv2.Threshold(..., Binary | Otsu)` on a 5×5 Gaussian-blurred gray frame, then the largest external contour is filled into a part mask. If the largest contour is below 4 % of the image, the agent treats the frame as "no part" and asks for re-acquisition.

### 4.2 Why edge exclusion is 17 px

The background is estimated with a Gaussian of σ = 3. A step edge has a halo of roughly 3σ; without exclusion the part border produces a response stronger than a scratch. The mask is eroded with a 35×35 ellipse (17 px), which is **larger than the halo**, so the border never enters contour analysis.

This number is not cosmetic. The first implementation estimated the background with morphological opening and used only a 6 px margin; it scored **52 % precision** — 335 of 400 clean parts were flagged, because opening turns periodic brushed texture into a false "upper envelope" and the narrow margin let the border halo through. Replacing the estimator with a Gaussian scale space and widening the margin to 17 px removed both effects. The regression test `EdgeMargin_DoesNotReportPartBorderAsDefect` injects the border failure: it renders 20 clean parts and fails if any is reported.

### 4.3 Two scales, because one scale cannot see both

| Scale | σ | Sees | Why not the other scale |
|---|---|---|---|
| Fine | 3 | 2 px scratches, 3–9 px spots | at σ = 12 a scratch becomes a 20 px-wide ridge; its aspect ratio and IoU collapse |
| Coarse | 8 | 12–25 px low-contrast stains | at σ = 3 a stain's interior is flat; only its rim survives |

Each scale computes `|image − Gaussian(image)|` in both directions (dark and bright defects), smooths the response map with a 5×5 Gaussian (σ = 1.0) to suppress single-pixel noise spikes, thresholds inside the eroded part mask, applies 3×3/5×5 morphological cleanup, and classifies contours:

- `aspect ≥ 3.0` and length ≥ 12 px → **scratch**
- area ≥ 400 px² → **stain**
- otherwise → **spot**

The coarse pass only contributes **stain** candidates, and only when it does not overlap an existing fine-scale finding (IoU > 0.2), to avoid double counting.

### 4.4 Scoring

`score = mean response inside the contour / reference` (30 for fine, 20 for coarse), clamped to 0..1. A part is NG when the dominant finding reaches 0.25.

Thresholds scale with sensitivity: fine `15.0 − 12.0 × sensitivity` and coarse `9.0 − 4.0 × sensitivity` (7.8 / 6.6 at the deployed 0.60). With response smoothing the noise floor drops, so the base thresholds are 1 gray level lower than the unsmoothed detector — that single change raised recall from 82.50 % to 86.00 % at unchanged 100 % precision.

The threshold is intentionally **not** tuned per class: the same 0.25 applies to every defect, and the sensitivity sweep in §7 shows the precision/recall trade-off rather than hiding it.

### 4.5 Image quality

- **Focus** = variance of the Laplacian.
- **Exposure** = mean gray inside the part mask.

These are first-class outputs, not logging decoration: the agent uses focus to decide whether the image is usable at all.

### 4.6 The same detector inside the WPF console

**Surface Defect** (processing-mode index 11) is the operator-facing path:

- **ROI from the line card.** Only the configured fixture area is inspected, and finding rectangles are translated back by the ROI origin before display and evidence rendering. Without that translation every box would be offset by the ROI corner in the saved image.
- **One sensitivity, 0.20–0.95, default 0.60.** No hidden per-class thresholds, so the offline sweep describes the deployed operating point.
- **Explicit verdict, fixed tracking signature.** The station uses the constant signature `"surface"`; the OK/NG conclusion travels as `Detection.Verdict`. The stability filter requires 3 agreeing frames. The rejected alternative — encoding the verdict into the signature — splits one physical part into two tracks when the verdict flips, and the duplicate-count regression test fails when that variant is injected.
- **Evidence on transition only.** An annotated PNG is written on `absent|unusable|ok → ng`, not every frame; at 30 fps the naive version wrote 30 files per second. Unusable frames (no part, or focus < 10) are shown but never counted as pass or fail.
- **Threading.** Detection and evidence rendering run on the capture thread; UI updates are marshalled. Line settings come from an immutable snapshot refreshed on the UI thread.

![Surface inspection over a live MJPEG stream](images/14_surface_camera.png)

*Surface inspection in the operator console: raw local MJPEG test frame on the left, detector overlay on the right (`NG Scratch score=0.53`). The same network-stream source configuration works with the engine's `/cam1`; the local harness makes the run reproducible without the engine running.*

---

## 5. The agentic loop

### 5.1 Decision rules

```
inspect(frame, sensitivity=0.60)
  ├─ part not found ............ re-acquire once → else escalate
  ├─ focus < 10 ............... re-inspect with CLAHE → still low → escalate
  ├─ score ≥ 0.25 (NG)
  │    ├─ stain and score ≥ 0.50 ... quarantine + human review
  │    ├─ score ≥ 0.60 ............. reject
  │    └─ otherwise ................ re-inspect at 0.85 + CLAHE →
  │                                    NG → reject; residual findings → quarantine; no findings → pass
  ├─ score in [0.20, 0.25) ............ re-inspect at 0.85 + CLAHE → same close-out rule
  └─ otherwise ....................... pass
```

Re-inspection can only **clear** a borderline part to `Pass` when the second pass leaves zero candidate findings. If a higher-sensitivity pass still reports low-score residual candidates, the part is quarantined instead of being passed on a technicality (§8.2).

### 5.2 What makes it agentic, not just "if/else"

The decision **changes the next tool call's arguments**, and the change is recorded. Example trace (part P0401, a scratch):

```json
{"partId":"P0401","action":"Reject","reasonCode":"confirmed_by_reinspection","visionChangedAction":true,
 "final":{"ng":true,"defect":"Stain","score":0.2926,"focus":413.96},
 "steps":[
  {"index":0,"tool":"inspect","args":{"sensitivity":0.6,"contrastBoost":false,"ngThreshold":0.25},
   "observation":"part found, focus=414, ng=True, class=Spot, score=0.33, findings=3"},
  {"index":1,"tool":"inspect","args":{"sensitivity":0.85,"contrastBoost":true,"ngThreshold":0.25},
   "observation":"part found, focus=414, ng=True, class=Stain, score=0.29, findings=1",
   "reasonCode":"ambiguous_defect"}]}
```

The first pass was ambiguous (0.33, below the 0.60 direct-reject line), so the agent re-ran with a different sensitivity and contrast enhancement. The second observation changed the class from `Spot` to `Stain` and still cleared the NG threshold, so the part was rejected with the reason `confirmed_by_reinspection`.

Across the benchmark:

| Action | Count | Share |
|---|---|---|
| Pass | 455 | 56.9 % |
| Reject | 198 | 24.8 % |
| Quarantine | 146 | 18.2 % |
| Escalate | 1 | 0.1 % |
| **Vision-driven re-inspection** | **276** | **34.5 %** |

Agreement with ground truth after the loop: **92.88 %** (binary part-level agreement). This is higher than the detector's standalone defect recall (86.00 %) because residual candidates from re-inspection go to Quarantine, which counts as "not passed", instead of being cleared by a lower second-pass score.

---

## 6. Dataset

`SyntheticDataset` generates 640×480 grayscale PNGs with a fixed seed (`20261026`):

| Class | Count | How it is rendered |
|---|---|---|
| good | 400 | brushed metal texture, lighting gradient, noise, optional defocus |
| scratch | 152 | 1–3 px line, 28–70 px long, dark or bright |
| spot | 152 | 3–9 px radius dark pit |
| stain | 96 | 12–25 px ellipse, 18–45 gray levels below base, blurred edge |

Variation per sample: base gray 110–175, part rotation ±8°, translation, gain 0.88–1.12, Gaussian noise σ 2–6, defocus on 35 % of samples, and **15 % of defects at 28 % of nominal contrast** — deliberately below the detector's stated limit, so the benchmark measures the failure boundary instead of hiding it.

The dataset is not committed (120.7 MB); `dotnet run --project VirtualPathVision.Benchmark -- dataset` regenerates it byte-for-byte on the same code version.

### Why synthetic data

Pixel-level labels for 800 real parts were not available for the initial release. Synthetic data makes the ground truth exact, so a miss can be attributed to the detector rather than to annotation noise. The trade-off is stated in §10: synthetic textures are simpler than real brushed metal.

---

## 7. Results

![Evidence grid](images/evidence-grid.png)

*Top row: clean part passed, scratch rejected after re-inspection, spot rejected. Bottom row: stain quarantined for review, scratch with a residual candidate after re-inspection quarantined, then a low-contrast stain missed entirely (clean pass).*

### 7.1 Operating point (sensitivity 0.60)

| Metric | Value |
|---|---|
| Samples | 800 |
| Precision | 100.00 % |
| Recall | 86.00 % |
| F1 | 92.47 % |
| Accuracy | 93.00 % |
| Class accuracy (TP only) | 89.24 % |
| Mean IoU | 0.618 |
| p50 / p95 latency | 9.29 ms / 13.75 ms |

Per class:

| Class | Samples | Detected | Recall |
|---|---|---|---|
| good | 400 | 0 (false alarms) | — |
| scratch | 152 | 131 | 86.18 % |
| spot | 152 | 139 | 91.45 % |
| stain | 96 | 74 | 77.08 % |

### 7.2 Sensitivity sweep

| Sensitivity | Precision | Recall | F1 | Accuracy | p95 (ms) |
|---|---|---|---|---|---|
| 0.35 | 100.00 % | 77.25 % | 87.17 % | 88.62 % | 12.22 |
| 0.45 | 100.00 % | 79.00 % | 88.27 % | 89.50 % | 15.47 |
| 0.55 | 100.00 % | 84.00 % | 91.30 % | 92.00 % | 11.54 |
| 0.65 | 100.00 % | 86.00 % | 92.47 % | 93.00 % | 10.95 |
| 0.75 | 97.77 % | 87.50 % | 92.35 % | 92.75 % | 10.40 |

At 0.75 the detector gains 1.50 points of recall for 2.23 points of precision — a reasonable production setting when a false alarm costs a re-inspection rather than scrap, but no longer free. The submission keeps 0.60 to make the zero-false-alarm claim unambiguous.

### 7.3 Latency

101.7 FPS single-threaded at 640×480 is well above a typical 30 fps line; p95/p50 is 1.48 on this shared runner (p50 varied ~9–10 ms across runs). The background Gaussian, the 5×5 response smoothing and the coarse/fine scales dominate cost; all are separable and SIMD-optimized inside OpenCV. On an idle workstation the earlier unsmoothed build measured ~8 ms p50, so the accuracy gain costs only a few milliseconds per frame.

---

## 8. Failure analysis

The benchmark is designed to fail somewhere. These are the observed failure modes, not hypothetical ones.

### 8.1 Low-contrast stains (22 misses)

Stains at 28 % nominal contrast (5–12 gray levels) sit at or below the coarse threshold (6.6 at sensitivity 0.60). Response smoothing plus threshold recalibration recovered 4 of the 26 previously missed stains (70 → 74 detected) with no false alarm; the remaining 22 are the hard boundary. The bottom-right image in the evidence grid is exactly this case: a visible but faint stain scored 0.00 and was passed.

**Mitigation:** the agent's near-threshold path does not help when the score is exactly 0. A production fix is a third, larger scale or a learned segmenter; pushing the coarse threshold lower is no longer free (at sensitivity 0.75 precision drops to 97.77 %).

### 8.2 Re-inspection no longer clears residual defects

At sensitivity 0.85 with CLAHE and larger background scales, a genuine defect's residual candidate often drops to score 0.17–0.25, below the 0.25 NG line. The old close-out rule looked only at the second pass (`result.IsNg`) and passed the part as `cleared_by_reinspection`; that wrongly released 45 real defects in the earlier run, and 112 after response smoothing lowered second-pass scores.

**Fix:** the agent now clears a first-pass defect only when re-inspection leaves **zero candidate findings**. Confirmed NG is rejected; residual low-score candidates are quarantined (`residual_after_reinspection`). In the current run 163 parts were rejected as confirmed, 112 residual parts quarantined and **no real defect was passed via `cleared_by_reinspection`**; agreement with ground truth rose from 85.50 % to 92.88 %.

### 8.3 Class confusion (10.8 % of true positives)

Fragmented scratches are still occasionally classified as spots (aspect < 3 after thresholding), and a scratch whose contour is inflated by nearby texture can cross the 400 px² stain boundary (part P0475 in the trace: truth scratch → first pass `Scratch`, re-inspection `Stain`, rejected).

The action is still safe — the part is rejected or quarantined — but the reported defect class is wrong, which matters for root-cause analysis.

### 8.4 Edge exclusion

Defects within 17 px of the part boundary are not inspected. This is deliberate: the border gradient is indistinguishable from a scratch at this scale. The dataset places defects at least 24 px inside the boundary, so this limitation is **not** represented in the recall numbers.

### 8.5 Unusable frames

One part in 800 (P0282) fell below the focus threshold of 10 even after CLAHE and was escalated. The synthetic defocus branch is mild; a real line would need a periodic focus check rather than a per-part one.

### 8.6 Desktop run: a scratch reported as a spot (P0401)

The desktop path was exercised end to end with dataset images over an MJPEG stream at the deployed sensitivity 0.60.

- **P0400 (truth scratch)**: the recorded earlier MJPEG run showed `NG Scratch score=0.56 findings=1`, 8.8 ms, and an annotated evidence PNG was written. At the current calibration the PNG scores 0.44; the agent's residual policy now routes this part to Quarantine (`residual_after_reinspection`) instead of clearing it (§8.2), while the desktop single-pass verdict at 0.60 still rejects it.
- **P0401 (truth scratch)**: the recorded MJPEG run showed `NG Spot score=0.38 findings=2`; the current PNG evaluation gives `NG Spot score=0.33 findings=3`. Thresholding split the scratch into fragments; both have aspect < 3, so the classifier chose *spot*. The part is still rejected, but the reported class is wrong. This is the same mechanism as §8.3, reproduced in the operator UI and kept as evidence rather than retouched.

The MJPEG run re-encodes the source, so scores and focus differ from the PNG evaluation (P0401: 0.38 vs 0.33; the Laplacian focus score also drops after JPEG re-encoding); the verdict and class do not. An example of the NG evidence written to disk is `docs/images/15_surface_evidence.png` (synthetic scratch demo sample).

---

## 9. AWS architecture

```
Edge (Windows)                          AWS
─────────────                           ───
Benchmark --aws
  ├─ evidence/*.jpg  ────────────────▶  S3  (versioned, SSE, 90-day lifecycle)
  ├─ evaluation.json ────────────────▶  S3
  ├─ agent-summary.json ─────────────▶  S3
  └─ invoke ─────────────────────────▶  Lambda vpv-defect-aggregator
                                          ├─▶ CloudWatch: PartsInspected,
                                          │                PartsRejected,
                                          │                ItemsRequiringReview
                                          └─▶ returns batch summary
  └─ SNS publish (quarantine > 0) ───▶  SNS vpv-review → email
```

- **S3** is the evidence lake; objects are keyed by date and mode by the existing `S3Service`.
- **Lambda** is intentionally small: it aggregates, emits metrics and returns a summary. Keeping inference at the edge avoids shipping frames to the cloud and keeps the loop under 10 ms.
- **CloudWatch** carries the operational signal a plant already monitors.
- **SNS** is the human-approval channel for quarantined parts.

Deployment is one CloudFormation stack (`infra/template.yaml`), with the Lambda code inline so no build step or artifact bucket is required. See `infra/README.md`.

**Verification status:** the AWS path compiles against `AWSSDK.S3` / `AWSSDK.Lambda` / `AWSSDK.SimpleNotificationService` and has a dry-run mode that produces `artifacts/aws-receipt.json`. No AWS credentials were available in the build environment, so the live upload/invoke/publish path is **not yet verified end to end**. `infra/README.md` lists the exact commands and acceptance checks; the receipt records the upload list, Lambda response and SNS message id once credentials are supplied.

### 9.0 Multi-cloud extension

The desktop **Cloud** panel now exposes provider-neutral services beyond the AWS-only benchmark path:

- **Object storage** — S3-compatible providers via one S3 client (AWS S3, Alibaba Cloud OSS, Tencent
  COS, Huawei OBS, Cloudflare R2, Backblaze B2, DigitalOcean Spaces, Wasabi, GCS S3-HMAC, MinIO /
  custom endpoints) plus Azure Blob container SAS through direct BlockBlob PUTs. Features: explicit
  health checks during initialization, screenshot/recording/report uploads with extension-derived MIME
  types, presigned/SAS URLs, paginated listing and optional key prefix.
- **Alert push** — DingTalk, WeCom, Feishu/Lark, Slack, Microsoft Teams and generic Bearer webhooks,
  including DingTalk/Feishu HMAC sign URL generation and business error-code handling.
- **Cloud vision inference** — KServe v2 / Triton / OVMS HTTP protocol (OpenCV preprocessing to an NCHW
  FP32 RGB tensor, top-1 label/confidence; optional bearer token) and a generic JSON image endpoint.
- **AWS IoT Core** now requires a device certificate and private key (the broken unauthenticated
  fallback was removed); Lambda keeps the function name captured during initialization.

Headless `CloudTests` cover the provider catalog/factory, Azure PUT/list/health paths, alert payloads
and signatures, KServe v2 tensor/request/response handling and generic JSON inference against fake HTTP
handlers. No real third-party cloud accounts, inference gateways or chat webhooks were contacted in CI.
Full guide: [`CLOUD.md`](CLOUD.md).

### 9.1 System integration interfaces

The console exposes settled production-line results through four local/outbound surfaces (full
reference: [`INTEGRATION.md`](INTEGRATION.md)):

| Surface | Default | Contract |
|---|---|---|
| Loopback REST + OpenAPI + SSE | `http://127.0.0.1:8099` | `GET /api/v1/health`, `/openapi.json`, `/api/v1/status`, `/api/v1/results/latest`, `/api/v1/results?limit=N`, `/api/v1/events` (SSE); optional bearer token |
| HTTP webhook | disabled until URL set | `POST` event JSON, optional bearer token, 5 s timeout |
| MQTT 3.1.1 publisher | disabled | JSON mode topic `{TopicPrefix}/{deviceId}/result`; Sparkplug B mode topic `spBv1.0/{groupId}/DDATA/{edgeNodeId}/{deviceId}` with protobuf DDATA payload; QoS 0; optional TLS/user+password |
| JSONL audit log | `%LOCALAPPDATA%/VirtualPathVision/audit.jsonl` | `{timestampUtc, level, message}` per application log entry, single background writer |

All transports share `InspectionResultEvent` (`schemaVersion: "1.0"`, camelCase, UTC ISO-8601):
`eventId`, `timestampUtc`, `schemaVersion`, `deviceId`, `source`, `sn`, `passed`, `verdict`,
`stableFrames`, `confidence`, `defectType`, `defectDesc`, `passedCount`, `failedCount`, `yieldRate`,
optional `workOrderId`. Delivery is best-effort per event: the in-memory ring buffer is updated
synchronously, while webhook and MQTT sends run off the capture thread with failure reporting but no
persistent retry queue.

MES reporting from the Production Line card logs in via `POST /api/auth/login`, caches the JWT in
memory, re-authenticates once on `401`, sends the required `workOrderId` in
`CreateQualityRecordDTO`, and finishes with `/api/quality/record/{id}/pass` or `/fail`. Passwords
and JWTs are never written to disk or logs.

**Verification status:** covered by headless tests against fake HTTP/TCP gateways and brokers
(`IntegrationTests`, `InteropTests`); not yet verified against a live MQTT broker, secure OPC UA
server, running `virtual-path-mes` stack or real cameras/PLCs. Still unimplemented: OPC UA Server,
GenICam / GigE Vision / USB3 Vision / ONVIF, EtherNet/IP / PROFINET / MC Protocol / FINS / ADS /
SECS-GEM, glTF / ROS 2 exchange, TensorRT / Triton serving and Windows Event Log / Syslog /
OpenTelemetry export. Sparkplug B support is DDATA-only (no NBIRTH/DBIRTH/STATE lifecycle).

---

## 10. Limitations

1. **Synthetic benchmark.** Textures are simpler than real brushed metal; specular highlights, oil films and stamping marks are not modelled. The zero-false-alarm result should not be extrapolated to a real line without a pilot.
2. **One part per frame.** The pipeline assumes the part is the largest bright contour. Multiple parts or a dark-on-dark scene would need a different localization step.
3. **Grayscale.** Color information is discarded; the console's color tool remains the right choice for color-coded parts.
4. **Edge exclusion** (17 px) is a real blind spot, documented in §8.4.
5. **AWS live path unverified** (see §9).
6. **No model training.** This is classical OpenCV, chosen for determinism, explainability and ~102 FPS on CPU. A learned segmenter would likely improve stain recall, at the cost of a training set and a GPU.
7. **Integration delivery is best-effort.** Webhook and MQTT deliveries are attempted once per event off the capture thread; there is no persistent outbox or retry queue. The loopback API is unauthenticated unless `Integration.Api.Token` is set and has no TLS.
8. **Hardware and vendor-protocol gaps.** Real S7/Modbus RTU hardware, live MES, secure OPC UA servers and MQTT brokers are not commissioned in this repository; OPC UA Server, GenICam/GigE/USB3 Vision/ONVIF, EtherNet/IP, PROFINET, MC Protocol, FINS, ADS, SECS-GEM, glTF and TensorRT/Triton are not implemented.
9. **Cloud provider matrix is validated locally only.** Multi-cloud storage, alert push and cloud inference are implemented against real HTTP/S3 SDKs and covered by fake-handler tests, but live accounts for Alibaba OSS, Tencent COS, Huawei OBS, R2, B2, Spaces, Wasabi, GCS, MinIO, Azure Blob, chat webhooks and KServe/Triton endpoints have not been verified in CI. Built-in cloud inference decodes top-1 classification outputs; detection/segmentation decoding is not included.

---

## 11. Reproducibility

```powershell
# 1) Build
dotnet build VirtualPathVision.sln

# 2) Tests (943 headless/off-screen assertions across production-line, inspection, image-processing, PLC, 3D, integration, interop, cloud, camera-bridge, feasibility, PLC result-binding, Modbus TCP loopback, multi-camera, live CameraBridge, soak/load, UI-controller, WPF UI-smoke and localization-parity suites; no cloud credentials/hardware required)
dotnet run --project VirtualPathVision.Tests

# 3) Dataset → evaluation → agent loop → dry-run AWS
dotnet run --project VirtualPathVision.Benchmark -- all

# 4) Real AWS (requires credentials and the stack from infra/)
$env:AWS_REGION = "ap-northeast-1"
$env:VPV_S3_BUCKET = "<stack output>"
$env:VPV_LAMBDA_FUNCTION = "vpv-defect-aggregator"
$env:VPV_SNS_TOPIC = "<stack output>"
dotnet run --project VirtualPathVision.Benchmark -- aws
```

Artifacts:

| File | Content |
|---|---|
| `artifacts/evaluation.json` / `.md` | full metrics, per-class stats, failure list |
| `artifacts/sweep.json` / `.md` | sensitivity sweep |
| `artifacts/agent-trace.jsonl` | one line per part, every tool call with args + observation |
| `artifacts/agent-summary.json` | action/reason counts, replan count, agreement |
| `artifacts/actuator.log` | emitted actuator commands |
| `artifacts/evidence/*.jpg` | stratified annotated evidence (13 images) |
| `artifacts/aws-receipt.json` | dry-run or live AWS receipt |

Pinned dependencies (net8.0): `OpenCvSharp5 5.1.0.20261220` (+ runtime/win + WpfExtensions), `NModbus 3.0.83`, `OPCFoundation.NetStandard.Opc.Ua.Client/Configuration 1.5.378.210`, `S7netplus 0.20.0`, `ZXing.Net 0.16.11`, `Microsoft.Data.Sqlite 8.0.34`, `Microsoft.Extensions.Configuration.* / DependencyInjection 10.0.16`, `System.Text.Json 10.0.16`, `AWSSDK.S3 4.0.104.12`, `AWSSDK.Lambda 4.0.111.4`, `AWSSDK.SimpleNotificationService 4.0.100.26`; .NET 8. The integration layer uses no extra packages.

A recorded run is committed under [`artifacts/`](../artifacts/) — evaluation, sweep, the full 800-part trace, the actuator log and the AWS dry-run receipt — so the numbers above can be inspected without running the pipeline.

---

## 12. Requirements and evidence map

| Requirement | Where |
|---|---|
| Uses OpenCV 5 for substantive analysis | `DefectDetector` (Otsu, Gaussian scale space, morphology, contours) on `OpenCvSharp5 5.1.0.20261220` |
| Meaningful AWS component | S3 evidence lake + Lambda aggregation + CloudWatch metrics + SNS review alerts (`infra/template.yaml`) |
| Working application | WPF console with 12 processing modes, Surface Defect mode, RTSP/RTMP/HTTP capture + image-sequence replay, MP4/AVI recording, 3D PLY/PCD/OBJ/STL import-export, Modbus TCP/RTU + OPC UA client, MES reporting and loopback REST/OpenAPI/SSE/webhook/MQTT integration; headless benchmark CLI; virtual camera via `VirtualPath-Core` MJPEG |
| System integration | §9.1 and [`INTEGRATION.md`](INTEGRATION.md): REST/OpenAPI/SSE, webhook, MQTT/Sparkplug B DDATA, JSONL audit, MES login/JWT flow |
| Technical report | this document |
| Architecture diagram | `architecture.svg` / `ARCHITECTURE.md` |
| Evaluation with failure cases | §7–§8, `artifacts/evaluation.json`, evidence grid |
| Reproducible build | §11, pinned versions, fixed dataset seed |

---

## 13. What we would do with more time

1. Run the same benchmark on a real line camera and compare the synthetic-to-real gap.
2. Replace the coarse stain scale with a small U-Net trained on the synthetic data plus 50 real labelled parts; keep the classical path as a fallback.
3. Store both re-inspection passes in one evidence bundle and require an explicit `cleared` justification; residual candidates are already quarantined, but a cleared part should still retain both frames.
4. Ship the agent trace to AWS as structured events (Firehose → Athena) instead of only JSON files, so quality engineers can query "show me every part cleared by re-inspection".
5. Add a durable outbox/replay queue (and QoS 1 / full Sparkplug B birth lifecycle) behind the integration hub for deployments that cannot tolerate best-effort webhook or MQTT delivery.
