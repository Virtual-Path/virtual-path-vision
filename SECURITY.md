# Security Policy

## Supported Versions

| Version | Supported |
|---|---|
| 3.x (current) | :white_check_mark: |
| < 3.0 | :x: |

## Reporting a Vulnerability

**Please do not open a public issue for security problems.**

Report suspected vulnerabilities privately via GitHub's
[Security Advisories](https://github.com/virtual-path/virtual-path-vision/security/advisories/new)
(*Security* → *Report a vulnerability*), or by contacting the maintainers directly.

Please include:

- A description of the issue and its impact
- Steps to reproduce (or a proof-of-concept)
- Affected version / commit
- Any suggested mitigation

You can expect an acknowledgement within a few days. Once a fix is available we
will coordinate disclosure and credit you (unless you prefer to stay anonymous).

## Scope Notes

This desktop application can hold credentials for third-party services (AWS and other cloud storage providers, alert webhooks, inference gateways, OPC UA, Modbus, serial scanners). When reporting, please **redact** any real keys, tokens, SAS URLs, webhook URLs or endpoints from logs and screenshots.

Runtime data such as `user_settings.json` (language / theme / window state) is
stored next to the executable and contains no secrets.

### MES gateway credentials and JWT

The production-line card signs in to the MES gateway with a username/password
(see the [MES gateway contract](README.md#mes-gateway-contract)). How they are handled:

- The password is entered through a password box; the password and the issued JWT
  are held as plaintext **in process memory only**
- **Never** written to disk, `user_settings.json`, `appsettings.json`, or the
  application log
- The password is sent only to `POST /api/auth/login`; the JWT is sent only as
  `Authorization: Bearer <JWT>` to the configured MES gateway
- On `401` the client logs in again once (failed logins enter a 15 s cooldown), and a
  second `401` is rejected without looping
- The client fields are cleared on dispose

Plaintext-in-memory storage is a known limitation, not an oversight: there is no OS
credential store integration. Do not paste production credentials or tokens into a
bug report.

### Local API, webhook and MQTT settings

The optional integration interfaces (`Integration` section of `appsettings.json`) read
their secrets from that file when configured:

- `Integration.Api.Token` — optional bearer token for the loopback REST/SSE server.
  Health and OpenAPI routes are public; all other routes require the token when set.
  The server binds `127.0.0.1` only and has no TLS. Without a token, any local process
  can read inspection results.
- `Integration.Webhook.Token` — optional bearer token sent to the configured webhook URL.
- `Integration.Mqtt.Username` / `Integration.Mqtt.Password` — optional MQTT credentials,
  sent only in the MQTT CONNECT packet. TLS validates the broker certificate using the
  OS trust store (no option to skip validation).
- Events sent to webhooks, MQTT and the local API include workpiece identifiers,
  verdicts, defect descriptions, counters and the configured `workOrderId`. Only send
  them to trusted endpoints.
- Restrict file permissions on `appsettings.json` (or avoid putting shared secrets in
  it) on multi-user machines. Tokens and MQTT passwords are not written to logs.

### Cloud storage, alert push and inference credentials

The `Cloud` section of `appsettings.json` (or the password/text boxes in the **Cloud** page)
configures multi-cloud services:

- **Storage**: `Cloud.StorageAccessKey` / `Cloud.StorageSecretKey` (also `Cloud.StorageEndpoint`,
  which can be an Azure container SAS URL). For AWS S3 and most providers, leaving keys empty uses the
  AWS SDK default credential chain or the provider's environment/profile. Explicit keys entered in the
  UI stay in memory; keys placed in `appsettings.json` must be protected with file permissions.
  Azure SAS URLs are bearer credentials by themselves and expire according to the SAS policy.
- **Alert push**: `Cloud.NotifyWebhookUrl`, `Cloud.NotifySecret` (DingTalk/Feishu request-signing
  secret) and `Cloud.NotifyToken` (generic webhook bearer token). Webhook URLs often embed bot keys.
- **Cloud inference**: `Cloud.InferenceEndpoint`, `Cloud.InferenceApiToken` (sent as
  `Authorization: Bearer` to the configured inference gateway). Input frames are sent to that endpoint,
  so only configure trusted gateways.
- **AWS IoT Core** uses `AWS.IoTCertificatePath` / `AWS.IoTPrivateKeyPath` (or the default
  `certs/` folder). Both certificate and private key are required; the previous unauthenticated
  fallback was removed.
- None of these secrets are written to application/audit logs. Error text returned by providers
  (for example HTTP error bodies) may be logged and should be treated as potentially sensitive.
- The committed `artifacts/aws-receipt.json` is a dry-run receipt; live AWS receipts must be handled
  according to your organisation's data policy.

### Audit log

`Integration.Audit` (enabled by default) writes application log entries to
`%LOCALAPPDATA%/VirtualPathVision/audit.jsonl` as JSON Lines. Entries can contain file
paths, workpiece IDs, configured endpoints and MES/gateway response bodies (never
passwords or JWTs). Treat the file as production data, secure it appropriately, and
disable or redirect it with `Integration.Audit.Enabled` / `Path` if required.

### Network stream source

A "Network Stream" source now accepts a protocol selection (`http`, `https`, `rtsp`,
`rtmp`), host/port/path fields, or a complete stream URL pasted into the host/path box
(including `rtsp://user:pass@host/...`). The URL is passed to OpenCV; treat it as
untrusted input — there is no allow-list, and a wrong scheme/path surfaces only as a
connection failure. Stream URLs are not persisted to `user_settings.json`; avoid
embedding credentials in the URL on shared machines and keep them out of screenshots
and bug reports.
