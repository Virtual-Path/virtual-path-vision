# Architecture

![Architecture](architecture.svg)

Editable source: [`architecture.svg`](architecture.svg). The Mermaid version below is the same graph in text form.

```mermaid
flowchart LR
    subgraph EDGE["Edge · Windows"]
        CAM["USB camera<br/>MSMF 640×480"]
        VCAM["VirtualPath-Core<br/>headless render → MJPEG /cam1"]
        CAP["OpenCV 5 VideoCapture"]
        DET["DefectDetector<br/>Otsu mask · σ3 / σ8<br/>contours · score"]
        AG["InspectionAgent<br/>re-acquire · reinspect<br/>quarantine · reject · pass"]
        ACT["Actuator / MES"]
        TRACE["agent-trace.jsonl"]
    end

    subgraph EVAL["Benchmark"]
        DS["SyntheticDataset<br/>800 labelled parts"]
        ER["EvaluationRunner<br/>P / R / F1 / p95 / IoU"]
    end

    subgraph AWS["AWS"]
        S3["S3 evidence lake<br/>versioned · SSE · 90 d"]
        L["Lambda<br/>vpv-defect-aggregator"]
        CW["CloudWatch<br/>PartsInspected<br/>ItemsRequiringReview"]
        SNS["SNS<br/>review alerts"]
    end

    CAM --> CAP
    VCAM --> CAP
    CAP --> DET --> AG --> ACT
    AG -. "every call" .-> TRACE
    DS --> ER
    DET --> ER
    AG --> S3
    ER --> S3
    AG --> L --> CW
    L --> SNS
```

## Component contracts

| Component | Input | Output | Contract |
|---|---|---|---|
| `DefectDetector.Detect` | `Mat` (gray or BGR), `DetectorOptions` | `InspectionResult` | pure, no state, thread-safe |
| `InspectionAgent.Inspect` | part id, `Mat`, optional re-acquire callback | `AgentOutcome` | at most 2 inspect calls, at most 1 re-acquire |
| `ILineActuator.ApplyAsync` | `AgentOutcome` | command receipt | idempotent per part id |
| `EvaluationRunner.Run` | dataset dir + options | `EvaluationReport` | deterministic for a fixed dataset and options |
| `S3Service.UploadDetectionScreenshotAsync` | frame + mode | object key | key includes date and mode |

## Desktop integration architecture

The WPF console embeds both the inspection pipeline and a package-independent integration layer
under `VirtualPathVision/Integration/` (no additional NuGet packages). The desktop event flow is:

```mermaid
flowchart LR
    subgraph ACQ["Acquisition (capture thread)"]
        UVC["Local camera (index)"]
        NET["Network stream<br/>RTSP/RTMP/HTTP URL"]
        SEQ["Replay<br/>video file or image folder"]
        REC["RecordingComponent<br/>MP4/H264 → mp4v/MJPG → AVI"]
    end

    subgraph LINE["Production line orchestration"]
        PLS["ProductionLineService<br/>stability filter + counters"]
        MES["MesClient<br/>login → JWT → 401 re-login"]
    end

    subgraph INT["IntegrationHub (background fan-out)"]
        STORE["InspectionResultStore<br/>ring buffer 200 + channels"]
        API["LocalApiServer<br/>127.0.0.1 REST / OpenAPI 3 / SSE"]
        HOOK["WebhookPublisher<br/>HTTP POST JSON"]
        MQTT["MqttPublisher<br/>MQTT 3.1.1 / Sparkplug B DDATA"]
        AUDIT["AuditLogWriter<br/>JSON Lines"]
    end

    UVC --> PLS
    NET --> PLS
    SEQ --> PLS
    UVC --> REC
    PLS -- "settled piece" --> HUB["IntegrationHub.Publish"]
    PLS --> MES
    HUB --> STORE --> API
    HUB --> HOOK
    HUB --> MQTT
    LOG["AppLogger"] --> AUDIT
```

| Component | Input | Output | Contract |
|---|---|---|---|
| `VideoStreamUrl` / `ImageSequenceReplay` | panel fields or folder path | stream URL / sorted image list | pure helpers, unit-tested |
| `ProductionLineService` | detections + timestamp | `PieceResult` events | 3-frame stability, thread-safe counters |
| `MesClient` | piece + `workOrderId` | gateway record id / `MesReportResult` | login + cached JWT, 401 retry once, 4xx no retry |
| `IntegrationHub.Publish` | `InspectionResultEvent` | store entry + async deliveries | synchronous ring-buffer add, non-blocking fan-out |
| `LocalApiServer` | `GET` + optional bearer token | JSON / SSE stream | loopback only, OpenAPI 3.0.3 |
| `WebhookPublisher` | event | HTTP POST | JSON body, optional bearer, 5 s timeout, single attempt |
| `MqttPublisher` | event | MQTT PUBLISH | clean-session MQTT 3.1.1, QoS 0, JSON or Sparkplug B DDATA protobuf |
| `AuditLogWriter` | `AppLogger` entries | JSONL file | single background writer, UTC timestamps |

### Event contract

Every interface carries `InspectionResultEvent` (`schemaVersion: "1.0"`, camelCase, UTC ISO-8601
`timestampUtc`): `eventId`, `timestampUtc`, `schemaVersion`, `deviceId`, `source`, `sn`, `passed`,
`verdict`, `stableFrames`, `confidence`, `defectType`, `defectDesc`, `passedCount`, `failedCount`,
`yieldRate`, optional `workOrderId`. See [`INTEGRATION.md`](INTEGRATION.md) for route, topic and
config details.

### Integration threading and failure containment

- `ProductionLineService.OnPieceSettled` runs on the capture thread; the event is built there and
  `IntegrationHub.Publish` only enqueues background work, so slow HTTP/MQTT endpoints never block
  frame processing.
- The store and SSE fan-out are updated synchronously before network deliveries begin.
- Webhook/MQTT failures are reported through `IntegrationHub.OnError`, `LastError` and the log;
  they do not stop subsequent events. No persistent retry queue exists.
- Local API binding failure is non-fatal: the hub records an error and keeps the rest of the app
  running.
- MES credentials/JWT and MQTT passwords are held in memory / read from config; they are not
  written to logs. The local API is loopback-only with an optional bearer token and no TLS.

### Cloud services architecture

The Cloud page composes three independent services (no extra NuGet packages; full reference in
[`CLOUD.md`](CLOUD.md)):

| Component | Input | Output | Contract |
|---|---|---|---|
| `CloudStorageFactory` → `S3Service` / `AzureBlobStorageService` | provider preset, endpoint, bucket/container SAS, optional keys | object key / URL / object list / health bool | `ICloudStorageService`; uploads screenshots, MP4/AVI recordings and JSON reports |
| `CloudNotificationService` | provider, webhook URL, optional secret/token | `CloudNotifyResult` | DingTalk/WeCom/Feishu/Slack/Teams/generic; provider signing and business-code checks |
| `CloudVisionInferenceClient` | KServe v2 or generic JSON endpoint + encoded frame | `CloudInferenceResult` (top-1 label/confidence + raw outputs) | OpenCV NCHW preprocessing; optional Bearer token |
| `S3Service` / `IoTService` / `LambdaClient` | AWS legacy config (CLI + Cloud page) | uploads, IoT mTLS publish, Lambda invoke | IoT requires client certificate + private key |

- Cloud initialization runs health checks and keeps each service's failure isolated; failed services
  are disposed and disabled instead of showing a false Connected state.
- Cloud HTTP/S3 calls are covered by fake-handler unit tests (`CloudTests`); live third-party accounts
  and inference gateways are not contacted in CI.

## Determinism

- Dataset: `seed = 20261026 + index × 7919`, per-sample `Random(seed)`; no wall-clock, no unordered iteration.
- Detector: fixed kernel sizes and thresholds derived only from `DetectorOptions`.
- Evaluation: single-threaded `foreach` over the label file order.
- Agent: fixed rule order; the only dynamic input is the frame.

Same code + same seed ⇒ identical `evaluation.json`. The checksum of the 800-image dataset is stable across runs; it is regenerated rather than committed.

## Data contracts

### `labels.jsonl`

```json
{"file":"images/0000.png","label":"good","bbox":null,"seed":20261026}
{"file":"images/0400.png","label":"scratch","bbox":[273,153,36,32],"seed":20577902}
```

### `agent-trace.jsonl`

One JSON object per part:

```json
{
  "partId": "P0401",
  "action": "Reject",
  "reasonCode": "confirmed_by_reinspection",
  "visionChangedAction": true,
  "totalMs": 18.782,
  "final": { "ng": true, "defect": "Stain", "score": 0.2926, "focus": 413.96 },
  "steps": [
    { "index": 0, "tool": "inspect", "args": { "sensitivity": 0.6, "contrastBoost": false }, "observation": "...", "reasonCode": null },
    { "index": 1, "tool": "inspect", "args": { "sensitivity": 0.85, "contrastBoost": true }, "observation": "...", "reasonCode": "ambiguous_defect" }
  ]
}
```

`reasonCode` values: `part_not_found`, `low_focus`, `image_unusable`, `near_threshold`, `ambiguous_defect`, `stain_requires_review`, `high_confidence_defect`, `confirmed_by_reinspection`, `residual_after_reinspection`, `cleared_by_reinspection`, `clear_after_reinspection`, `clean`.

### `agent-summary.json`

```json
{
  "total": 800,
  "byAction": { "Pass": 455, "Reject": 198, "Quarantine": 146, "Escalate": 1 },
  "byReason": { "clean": 455, "high_confidence_defect": 35, "stain_requires_review": 34,
                "confirmed_by_reinspection": 163, "residual_after_reinspection": 112,
                "image_unusable": 1 },
  "visionChangedAction": 276,
  "agreementWithTruth": 0.92875,
  "tracePath": "agent-trace.jsonl",
  "evidenceCount": 13
}
```

## Threading and lifetime

- Detection is synchronous and CPU-bound; the desktop app calls it from the capture thread, never from the UI thread.
- The agent's re-acquire callback is synchronous by design; a production integration would make it async and time-boxed.
- AWS uploads happen after the inspection loop, so cloud latency never blocks a conveyor decision.
- `S3Service` / `LambdaClient` are disposed by the CLI after the run; the WPF app keeps them for its lifetime.

## Failure containment

| Failure | Containment |
|---|---|
| Frame unreadable | agent escalates, no actuator action |
| No part found | agent re-acquires once, then escalates |
| Ambiguous score | re-inspection; only cleared if the second pass leaves no candidates, residual candidates are quarantined for review |
| Cloud unavailable | upload failure is recorded in `aws-receipt.json`; local evidence remains |
| Lambda error | run still exits 0 after local artifacts are written (AWS step reports the error and writes an error receipt) |

## AWS well-architected notes

- **Security:** no credentials in code; bucket blocks public access, SSE at rest, IAM role scoped to `cloudwatch:PutMetricData`.
- **Cost:** 90-day expiry, 128 MB Lambda, no GPU, no always-on service.
- **Reliability:** S3 versioning; the edge keeps local artifacts so a cloud outage does not lose evidence.
- **Operational excellence:** CloudWatch metrics are the same counters the edge reports, so dashboards match the trace.
