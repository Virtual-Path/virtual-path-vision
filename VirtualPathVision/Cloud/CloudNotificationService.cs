using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VirtualPathVision.Cloud;

/// <summary>Supported alert-push webhook providers (domestic and international).</summary>
public sealed record CloudNotifyProviderPreset(string Id, string DisplayName, string Hint)
{
    public override string ToString() => DisplayName;
}

public static class CloudNotifyCatalog
{
    public const string DingTalk = "dingtalk";
    public const string WeCom = "wecom";
    public const string Feishu = "feishu";
    public const string Slack = "slack";
    public const string Teams = "teams";
    public const string Generic = "generic";

    public static IReadOnlyList<CloudNotifyProviderPreset> All { get; } = new[]
    {
        new CloudNotifyProviderPreset(DingTalk, "钉钉机器人 (DingTalk)", "自定义机器人 Webhook；加签密钥可选（Secret 字段）"),
        new CloudNotifyProviderPreset(WeCom, "企业微信 (WeCom)", "群机器人 Webhook；key 已包含在 URL 中"),
        new CloudNotifyProviderPreset(Feishu, "飞书 / Lark (Feishu)", "自定义机器人 Webhook；签名校验密钥可选（Secret 字段）"),
        new CloudNotifyProviderPreset(Slack, "Slack Incoming Webhook", "Incoming Webhook URL"),
        new CloudNotifyProviderPreset(Teams, "Microsoft Teams", "Incoming Webhook / Workflows URL（MessageCard 格式）"),
        new CloudNotifyProviderPreset(Generic, "通用 Webhook (Bearer)", "POST JSON；可选 Bearer Token（Token 字段）")
    };

    public static CloudNotifyProviderPreset Get(string? id)
    {
        string key = string.IsNullOrWhiteSpace(id) ? Generic : id.Trim();
        var preset = All.FirstOrDefault(p => string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
        return preset ?? throw new ArgumentException($"未知的云通知提供商: {id}", nameof(id));
    }
}

public sealed class CloudNotifyOptions
{
    public string Provider { get; set; } = CloudNotifyCatalog.Generic;
    public string WebhookUrl { get; set; } = "";
    public string Secret { get; set; } = "";
    public string Token { get; set; } = "";
    public int TimeoutMilliseconds { get; set; } = 5000;
}

public sealed record CloudNotifyResult(bool Success, int StatusCode, string Provider, string? Error = null, string? ResponseBody = null);

/// <summary>
/// Sends inspection/quality alerts to DingTalk, WeCom, Feishu/Lark, Slack, Microsoft Teams
/// or a generic JSON webhook. Real HTTP POST with optional provider signing
/// (DingTalk/Feishu) and generic bearer token. Secrets are never logged.
/// </summary>
public sealed class CloudNotificationService : IDisposable
{
    private readonly CloudNotifyOptions _options;
    private readonly string _providerId;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly int _timeoutMs;
    private bool _disposed;

    public CloudNotificationService(CloudNotifyOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _providerId = CloudNotifyCatalog.Get(options.Provider).Id;
        if (string.IsNullOrWhiteSpace(options.WebhookUrl) ||
            !Uri.TryCreate(options.WebhookUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("通知 Webhook 必须是 http/https 绝对 URL", nameof(options));
        _timeoutMs = Math.Clamp(options.TimeoutMilliseconds, 500, 60000);

        if (httpClient != null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(_timeoutMs + 1000) };
            _ownsHttpClient = true;
        }
    }

    public string Provider => _providerId;

    /// <summary>DingTalk 签名：Base64(HMAC-SHA256(secret, timestamp + "\n" + secret))。</summary>
    public static string ComputeDingTalkSign(string secret, long timestampMs)
    {
        byte[] key = Encoding.UTF8.GetBytes(secret);
        byte[] data = Encoding.UTF8.GetBytes($"{timestampMs.ToString(CultureInfo.InvariantCulture)}\n{secret}");
        using var hmac = new HMACSHA256(key);
        return Convert.ToBase64String(hmac.ComputeHash(data));
    }

    /// <summary>飞书签名：Base64(HMAC-SHA256(timestamp + "\n" + secret, ""))。</summary>
    public static string ComputeFeishuSign(string secret, long timestampSeconds)
    {
        byte[] key = Encoding.UTF8.GetBytes($"{timestampSeconds.ToString(CultureInfo.InvariantCulture)}\n{secret}");
        using var hmac = new HMACSHA256(key);
        return Convert.ToBase64String(hmac.ComputeHash(Array.Empty<byte>()));
    }

    public string BuildRequestUrl(DateTimeOffset timestamp)
    {
        string url = _options.WebhookUrl.Trim();
        if (string.IsNullOrEmpty(_options.Secret)) return url;

        if (_providerId == CloudNotifyCatalog.DingTalk)
        {
            long ts = timestamp.ToUnixTimeMilliseconds();
            string sign = ComputeDingTalkSign(_options.Secret, ts);
            return AppendQuery(url, $"timestamp={ts.ToString(CultureInfo.InvariantCulture)}&sign={Uri.EscapeDataString(sign)}");
        }
        if (_providerId == CloudNotifyCatalog.Feishu)
        {
            long ts = timestamp.ToUnixTimeSeconds();
            string sign = ComputeFeishuSign(_options.Secret, ts);
            return AppendQuery(url, $"timestamp={ts.ToString(CultureInfo.InvariantCulture)}&sign={Uri.EscapeDataString(sign)}");
        }
        return url;
    }

    public string BuildPayloadJson(string title, string message, int severity, DateTimeOffset timestamp)
    {
        string safeTitle = title ?? "";
        string safeMessage = message ?? "";
        object payload = _providerId switch
        {
            CloudNotifyCatalog.DingTalk => new Dictionary<string, object?>
            {
                ["msgtype"] = "markdown",
                ["markdown"] = new Dictionary<string, object?>
                {
                    ["title"] = safeTitle,
                    ["text"] = $"### {safeTitle}\n\n{safeMessage}"
                }
            },
            CloudNotifyCatalog.WeCom => new Dictionary<string, object?>
            {
                ["msgtype"] = "markdown",
                ["markdown"] = new Dictionary<string, object?>
                {
                    ["content"] = $"### {safeTitle}\n{safeMessage}"
                }
            },
            CloudNotifyCatalog.Feishu => new Dictionary<string, object?>
            {
                ["msg_type"] = "text",
                ["content"] = new Dictionary<string, object?> { ["text"] = $"{safeTitle}\n{safeMessage}" }
            },
            CloudNotifyCatalog.Slack => new Dictionary<string, object?>
            {
                ["text"] = $"{safeTitle}\n{safeMessage}"
            },
            CloudNotifyCatalog.Teams => new Dictionary<string, object?>
            {
                ["@type"] = "MessageCard",
                ["@context"] = "http://schema.org/extensions",
                ["summary"] = safeTitle,
                ["themeColor"] = severity >= 4 ? "D93025" : "0A84FF",
                ["title"] = safeTitle,
                ["text"] = safeMessage
            },
            _ => new Dictionary<string, object?>
            {
                ["source"] = "VirtualPathVision",
                ["type"] = "inspection-alert",
                ["severity"] = Math.Clamp(severity, 1, 5),
                ["title"] = safeTitle,
                ["message"] = safeMessage,
                ["timestampUtc"] = timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public async Task<CloudNotifyResult> SendAlertAsync(string title, string message, int severity = 3,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var now = DateTimeOffset.UtcNow;
        string url;
        string json;
        try
        {
            url = BuildRequestUrl(now);
            json = BuildPayloadJson(title, message, severity, now);
        }
        catch (Exception ex)
        {
            return new CloudNotifyResult(false, 0, _providerId, ex.Message);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (_providerId == CloudNotifyCatalog.Generic && !string.IsNullOrWhiteSpace(_options.Token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.Token.Trim());

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_timeoutMs);
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (body.Length > 1000) body = body[..1000];
            int status = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                string snippet = body.Length > 200 ? body[..200] : body;
                return new CloudNotifyResult(false, status, _providerId,
                    $"HTTP {status}: {snippet}".Trim(), body);
            }

            if (_providerId is CloudNotifyCatalog.DingTalk or CloudNotifyCatalog.WeCom or CloudNotifyCatalog.Feishu &&
                TryGetBusinessError(body, out string? businessError))
            {
                return new CloudNotifyResult(false, status, _providerId, businessError, body);
            }

            return new CloudNotifyResult(true, status, _providerId, null, body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CloudNotifyResult(false, 0, _providerId, ex.Message);
        }
    }

    private static bool TryGetBusinessError(string body, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(body)) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("errcode", out var errcode) && errcode.ValueKind == JsonValueKind.Number &&
                errcode.TryGetInt64(out long code) && code != 0)
            {
                string message = root.TryGetProperty("errmsg", out var msg) ? msg.ToString() : "";
                error = $"errcode={code}: {message}".Trim();
                return true;
            }
            if (root.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number &&
                codeEl.TryGetInt64(out long c) && c != 0)
            {
                string message = root.TryGetProperty("msg", out var msg) ? msg.ToString()
                    : root.TryGetProperty("message", out var m) ? m.ToString() : "";
                error = $"code={c}: {message}".Trim();
                return true;
            }
        }
        catch (JsonException)
        {
            // Non-JSON success bodies (Slack "ok", Teams, generic) are valid.
        }
        return false;
    }

    private static string AppendQuery(string url, string query)
    {
        int hash = url.IndexOf('#');
        string fragment = hash >= 0 ? url[hash..] : "";
        string body = hash >= 0 ? url[..hash] : url;
        string separator = body.Contains('?') ? "&" : "?";
        return body + separator + query + fragment;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttpClient) _httpClient.Dispose();
        GC.SuppressFinalize(this);
    }
}
