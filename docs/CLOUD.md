# Multi-cloud services guide

Virtual Path Vision's **Cloud** page provides provider-neutral services for vision workflows:

```mermaid
flowchart LR
    FRAME["Camera frame / evidence"] --> STORE["Object storage<br/>S3 / OSS / COS / OBS / R2 / B2 / Spaces / Wasabi / GCS / MinIO / Azure SAS"]
    FRAME --> INFER["Cloud vision inference<br/>KServe v2 / Triton or Generic JSON"]
    RESULT["Production line / manual alert"] --> NOTIFY["Alert push<br/>DingTalk / WeCom / Feishu / Slack / Teams / Generic webhook"]
    STORE --> S3URL["Object keys + presigned / SAS URL"]
    INFER --> TOP1["Top-1 label + confidence (raw outputs retained)"]
```

All three services are implemented with real HTTP/S3 SDK calls and **no extra NuGet packages**. They are
covered by headless unit tests against fake HTTP handlers; **live provider accounts have not been
exercised in CI** (no cloud credentials are available in this repository), so validate credentials and
buckets in your environment before production use.

---

## 1. Cloud page controls

1. **Object storage card** — choose a provider preset, endpoint, bucket, region and optional credentials.
   Click **Initialize All**; the client performs a real health check and only shows *Connected* after it
   passes.
2. **Cloud Alert Push card** — choose a provider, paste the webhook URL and optional secret/token, then
   click **Send Alert**. It sends the current mode, detection counter, defect counter, station name and
   timestamp.
3. **Cloud Vision Inference card** — choose `KServe v2 / Triton` or `Generic JSON (base64 image)`, enter
   the endpoint/model/labels, then click **Run Cloud Inference**. It takes the current preview frame from
   the Home page, encodes it and posts it to the configured endpoint.
4. **AWS IoT Core / AWS Lambda cards** — retained for Alexa-style AWS-specific flows:
   - IoT Core requires a real X.509 device certificate **and** private key; there is no unauthenticated
     fallback (missing certificates fail initialization with a clear error).
   - Lambda invokes the function entered at initialization time.

The panel works in both themes and EN/中文. It stacks vertically on narrow windows.

---

## 2. Object storage (`ICloudStorageService`)

Two implementations exist, selected by `CloudStorageFactory.Create(CloudStorageOptions)`:

- **`S3Service`** — AWS SDK S3 client configured with `ServiceURL` / `ForcePathStyle` /
  `AuthenticationRegion` for any S3-compatible endpoint (also standard AWS S3).
- **`AzureBlobStorageService`** — Azure Blob Storage using a container SAS URL and BlockBlob `PUT`
  requests (works with Azure global and Azure China SAS URLs).

### Provider presets

| Provider id | Display | Endpoint template | Default region | Default path-style | Auth notes |
|---|---|---|---|---|---|
| `aws-s3` | Amazon S3 (AWS) | SDK managed (empty) | `us-east-1` | false | SDK default chain (env / profile / SSO / instance role) or explicit keys |
| `aliyun-oss` | 阿里云 OSS (S3 API) | `https://oss-{region}.aliyuncs.com` | `cn-hangzhou` | false | AccessKey/SecretKey |
| `tencent-cos` | 腾讯云 COS (S3 API) | `https://cos.{region}.myqcloud.com` | `ap-guangzhou` | false | SecretId/SecretKey; bucket names include APPID |
| `huawei-obs` | 华为云 OBS (S3 API) | `https://obs.{region}.myhuaweicloud.com` | `cn-north-4` | false | Access Key/Secret Key |
| `cloudflare-r2` | Cloudflare R2 (S3 API) | `https://<account-id>.r2.cloudflarestorage.com` | `auto` | true | Replace `<account-id>` in endpoint; R2 API token keys |
| `backblaze-b2` | Backblaze B2 (S3 API) | `https://s3.{region}.backblazeb2.com` | `us-west-004` | false | B2 application key |
| `digitalocean-spaces` | DigitalOcean Spaces (S3 API) | `https://{region}.digitaloceanspaces.com` | `nyc3` | false | Spaces access/secret keys |
| `wasabi` | Wasabi (S3 API) | `https://s3.{region}.wasabisys.com` | `us-east-1` | false | Wasabi access/secret keys |
| `google-gcs` | Google Cloud Storage (S3 HMAC) | `https://storage.googleapis.com` | `auto` | true | GCS HMAC access ID/secret |
| `minio` | MinIO / 自建 S3 | `http://127.0.0.1:9000` | `us-east-1` | true | MinIO access/secret keys |
| `custom-s3` | Custom S3-compatible | user supplied | `us-east-1` | true | Any S3-compatible gateway |
| `azure-blob-sas` | Azure Blob (Container SAS) | `https://<account>.blob.core.windows.net/<container>?<SAS>` | — | — | Container SAS URL in Endpoint; bucket field ignored |

Preset endpoints are editable. If the endpoint box is left empty for `aliyun-oss`, `tencent-cos`, or
`huawei-obs`, the client expands `{region}` automatically. S3-compatible requests use checksum mode
`WHEN_REQUIRED` for better compatibility with non-AWS providers.

### Upload behaviour

- **Screenshots**: `detections/{yyyy-MM-dd}/{HHmmss-fff}_{mode}_{random}.jpg`, JPEG via OpenCV.
- **Recordings**: `recordings/{yyyy-MM-dd}/{HHmmss-fff}_{random}.{ext}` where extension and MIME type
  come from the source file (`.mp4` → `video/mp4`, `.avi` → `video/avi`, `.mov` → `video/quicktime`, …).
- **Reports**: `reports/{yyyy-MM-dd}/{normalized name}.json`; path parts and duplicate `.json` suffixes
  are normalized (`../dir/eval.json` → `eval.json`).
- Optional `Cloud.StorageKeyPrefix` prefixes every generated key.
- `GetPreSignedUrl(key)` returns a 1-hour S3 presigned URL, or the equivalent SAS URL for Azure.
- `ListObjectsAsync(prefix)` lists all keys (S3 pagination or Azure continuation markers).
- `HealthCheckAsync()`:
  - S3-compatible: `GetBucketLocation`, falling back to `ListObjectsV2(MaxKeys=1)`; a pure
    `AccessDenied` on list is treated as reachable (valid credentials, missing ListBucket permission)
    while invalid keys, bad signatures and missing buckets fail.
  - Azure: `HEAD` on a probe blob; `404`/`200` means the SAS signature was accepted, `403` means failure.

### Configuration

```json
"Cloud": {
  "StorageProvider": "aliyun-oss",
  "StorageEndpoint": "",
  "StorageBucket": "my-vision-bucket",
  "StorageRegion": "cn-hangzhou",
  "StorageForcePathStyle": false,
  "StorageAccessKey": "",
  "StorageSecretKey": "",
  "StorageKeyPrefix": ""
}
```

Legacy `AWS.Region` and `AWS.S3Bucket` are used as fallbacks when the corresponding `Cloud.Storage*`
values are empty.

### Notes and limitations

- Some providers require path-style or virtual-hosted style depending on account/bucket setup; toggle
  **Path-style requests** if uploads return `NoSuchBucket`/TLS hostname errors.
- `Cloud.StorageAccessKey` / `StorageSecretKey` are optional; AWS prefers the SDK default credential
  chain. When keys are entered in the UI they stay in memory only. If placed in `appsettings.json`,
  restrict file permissions.
- Azure container SAS must include the permissions you need (`r` for reads/health/list, `w` for uploads,
  `l` for listing). SAS expiry is controlled by Azure, not by this app.
- S3-compatible support relies on each provider's S3 API compatibility; features not implemented by a
  provider (for example `GetBucketLocation`) are handled by the health-check fallback. Validate against
  your provider before production.

---

## 3. Alert push (`CloudNotificationService`)

| Provider id | Display | Payload | Optional secret/token |
|---|---|---|---|
| `dingtalk` | 钉钉机器人 (DingTalk) | `msgtype: markdown` | `Secret`: appends `timestamp` + `sign` (Base64 HMAC-SHA256 of `timestamp\nsecret` with `secret` key) |
| `wecom` | 企业微信 (WeCom) | `msgtype: markdown` | Webhook URL already contains the bot key |
| `feishu` | 飞书 / Lark | `msg_type: text` | `Secret`: appends `timestamp` + `sign` (Base64 HMAC-SHA256 with key `timestamp\nsecret`) |
| `slack` | Slack Incoming Webhook | `{"text": "..."}` | — |
| `teams` | Microsoft Teams | MessageCard (`@type`, `themeColor`, `title`, `text`) | — |
| `generic` | 通用 Webhook (Bearer) | `{source, type, severity, title, message, timestampUtc}` | `Token`: `Authorization: Bearer <token>` |

- HTTP timeout defaults to 5 seconds (`TimeoutMilliseconds`, clamped 500–60000).
- DingTalk/WeCom/Feishu responses are checked for business errors (`errcode` / `code` non-zero) even
  when HTTP status is 200.
- Failures return `CloudNotifyResult` with provider, status, error and response snippet; the UI logs the
  provider/status and never logs the secret or token.
- Delivery is single-attempt (best effort); there is no queue or retry loop.

```json
"Cloud": {
  "NotifyProvider": "dingtalk",
  "NotifyWebhookUrl": "https://oapi.dingtalk.com/robot/send?access_token=...",
  "NotifySecret": "",
  "NotifyToken": ""
}
```

---

## 4. Cloud vision inference (`CloudVisionInferenceClient`)

### KServe v2 / Triton (`kserve_v2`)

- URL: `{endpoint}/v2/models/{model}[/versions/{version}]/infer`.
- Preprocessing: decode image (PNG/JPEG/BMP/WebP) with OpenCV, resize to the configured square input
  (default 224, clamped 16–2048), convert BGR→RGB, build FP32 NCHW tensor `[1,3,H,W]` with
  ImageNet mean/std normalization by default (`Cloud.InferenceNormalizeImageNet`).
- Request JSON:

  ```json
  {
    "inputs": [{
      "name": "input",
      "shape": [1, 3, 224, 224],
      "datatype": "FP32",
      "data": [ ... ]
    }]
  }
  ```

  Optional `"outputs": [{"name": "<output>"}]` when an output name is configured.
- Response parsing: `outputs[]` array (`data` numeric array); top-1 index/score becomes `Label` and
  `Confidence`, with configurable comma-separated class `Labels` (fallback `class_{index}`). Raw outputs
  are returned in `CloudInferenceResult.Outputs`.
- Errors: non-2xx HTTP, `"error"` fields, malformed JSON and timeouts return `Success=false` with details.

### Generic JSON (`generic_json`)

- POSTs `{ "model": "...", "image_base64": "...", "image_mime": "image/png|image/jpeg" }` directly to the
  endpoint with optional `Authorization: Bearer <token>`.
- Reads `label`/`class`/`prediction`/`result`/`defect`/`top1`, `confidence`/`score`/`probability`/`conf`,
  and optional `class_index`; if only `data`/`outputs` numeric arrays are returned, maps argmax using
  configured labels. Non-JSON text responses are preserved as the label/raw body.

### Configuration

```json
"Cloud": {
  "InferenceProtocol": "kserve_v2",
  "InferenceEndpoint": "http://127.0.0.1:8000",
  "InferenceModel": "defect-cls",
  "InferenceInputSize": 224,
  "InferenceLabels": "ok,scratch,dent",
  "InferenceApiToken": "",
  "InferenceNormalizeImageNet": true
}
```

### Limitations

- Built-in output decoding is top-1 classification; detection boxes, segmentation masks and token
  classification are not decoded (raw output arrays are still available from the client API).
- The UI uses the current preview frame and a 15-second timeout; for custom preprocessing or batching
  call `CloudVisionInferenceClient` directly.
- Live cloud inference endpoints (Triton/KServe/OVMS/domestic gateways) are not exercised in CI; fake
  HTTP tests verify URL building, tensor layout, request payloads and response parsing.

---

## 5. AWS IoT Core and Lambda (retained)

- **IoT Core** (`AWS.IoTEndpoint`, `AWS.IoTTopicPrefix`, `AWS.IoTCertificatePath`, `AWS.IoTPrivateKeyPath`):
  uses X.509 mutual TLS + HTTP Data Plane publish. Both certificate and private key are required; the
  old “no certificate” fallback was removed because IoT Core rejects unauthenticated publishes.
- **Lambda** (`AWS.LambdaFunctionName`): RequestResponse and async Event invocation; non-200 status and
  `FunctionError` fail RequestResponse calls. Cloud Panel sends `{mode, detections}`.
- **CLI benchmark `aws`**: uploads evidence/report JSON to S3, invokes Lambda and publishes SNS when
  quarantine/escalation counts exist; see [`infra/README.md`](../infra/README.md). Without credentials or
  without `VPV_S3_BUCKET`, use `--dry-run` (the committed receipt is dry-run only).
- CloudFormation template: [`infra/template.yaml`](../infra/template.yaml) (versioned/SSE/90-day S3,
  Lambda aggregator + CloudWatch metrics, SNS topic + optional email subscription).

---

## 6. Security

- UI password boxes (`Secret`, `Token`, storage keys) stay in memory; if the `Cloud.*` keys are populated
  in `appsettings.json`, treat that file as sensitive and restrict permissions.
- None of the cloud secrets are written to application logs or audit logs.
- All cloud requests use HTTPS unless an explicit `http://` S3-compatible endpoint (for example local
  MinIO) is entered.
- Azure SAS URLs and alert webhook URLs are bearer credentials by themselves; avoid pasting them into bug
  reports or screenshots.
- Cloud alert messages include station name, mode and counters; review what is acceptable to share with
  each chat provider.

---

## 7. Verification

```powershell
# Build + all headless tests (includes fake-HTTP tests for Azure, notifications, KServe/Generic inference)
dotnet run --project VirtualPathVision.Tests/VirtualPathVision.Tests.csproj

# Local benchmark dry-run (no network)
dotnet run --project VirtualPathVision.Benchmark -- aws --dry-run
```

`VirtualPathVision.Tests/CloudTests.cs` covers:

- provider catalog, endpoint expansion, factory selection and validation;
- S3 content-type/report-name helpers and missing-file rejection;
- Azure SAS URL building, upload headers/body/events, listing, health checks and error paths;
- DingTalk/Feishu signing, WeCom/Slack/Teams/Generic payloads, bearer token, business error codes and
  HTTP failures;
- KServe v2 URL/tensor construction, request shape/data, top-1 parsing, error responses;
- Generic JSON request/response round-trip and label fallback.

Not covered by CI: real cloud accounts/providers, live Triton/KServe/OVMS/domestic inference gateways,
real DingTalk/WeCom/Feishu/Slack/Teams deliveries, and AWS IoT Core mTLS.
