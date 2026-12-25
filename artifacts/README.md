# Inspection artifacts

Deterministic outputs from the 800-part synthetic benchmark and the agentic re-inspection loop. Regenerate with:

```powershell
dotnet run --project VirtualPathVision.Benchmark -- all
```

## Results

| File | Content |
|---|---|
| `evaluation.json` | Full metrics, per-class results and failure list |
| `evaluation.md` | Human-readable metric tables |
| `sweep.json` / `sweep.md` | Sensitivity sweep |
| `agent-summary.json` | Final action counts and ground-truth agreement |
| `agent-trace.jsonl` | One JSONL record per part; every tool call with arguments, observation and reason code |
| `actuator.log` | Deterministic pass/reject/quarantine/escalate actuator trace |
| `aws-receipt.json` | Dry-run AWS receipt; no live deployment |
| `evidence/` | 13 annotated pass/reject/quarantine/escalate evidence images |

> **Historical path note:** `evaluation.json` was generated from the earlier standalone checkout
> (`D:\Engineering-Project\virtual-path-vision\benchmark\dataset`), so its `DatasetDir` field
> records that historical location. It is intentionally left unchanged as provenance for the
> committed numbers; re-running `dotnet run --project VirtualPathVision.Benchmark -- all` from
> the current checkout regenerates the artifact with the current dataset path.

## Headline metrics

- Precision **100.00%**, Recall **86.00%**, F1 **92.47%**, image accuracy **93.00%**
- Defect-class accuracy **89.24%**, mean IoU **0.618**
- p50 **9.29 ms**, p95 **13.75 ms**, **101.7 FPS**
- **276/800** parts had a vision-driven re-inspection; **92.88%** agreement with ground truth
- Final actions: 455 pass, 198 reject, 146 quarantine, 1 escalate

## Scope

- The benchmark is **synthetic**, generated from a fixed seed.
- The detector excludes a **17 px** border around the part; defects there are not inspected.
- AWS is a **dry-run receipt only**. The CloudFormation template is in `infra/template.yaml`; live deployment is not claimed.
- The physical USB/MSMF camera path, real network streams, and live MES/PLC hardware integration are not commissioned in this demo. The MES client and loopback/webhook/MQTT integration code are covered only by headless tests against local fake endpoints/brokers; see `docs/INTEGRATION.md`.

See `docs/TECHNICAL_REPORT.md` for the full design and failure analysis.
