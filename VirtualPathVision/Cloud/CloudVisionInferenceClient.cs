using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OpenCvSharp;

namespace VirtualPathVision.Cloud;

/// <summary>Configuration for cloud/edge vision inference.</summary>
public sealed class CloudInferenceOptions
{
    /// <summary><c>kserve_v2</c> (Triton / KServe / OVMS / KServe-compatible gateways) or <c>generic_json</c>.</summary>
    public string Protocol { get; set; } = CloudVisionInferenceClient.ProtocolKserveV2;
    public string Endpoint { get; set; } = "";
    public string Model { get; set; } = "";
    public string ModelVersion { get; set; } = "";
    public string InputName { get; set; } = "input";
    public string OutputName { get; set; } = "";
    public int InputWidth { get; set; } = 224;
    public int InputHeight { get; set; } = 224;
    public bool NormalizeImageNet { get; set; } = true;
    /// <summary>Comma-separated class labels; empty means <c>class_{index}</c>.</summary>
    public string Labels { get; set; } = "";
    public string ApiToken { get; set; } = "";
    public int TimeoutMilliseconds { get; set; } = 10000;
}

public sealed record CloudInferenceResult(
    bool Success,
    string Protocol,
    string Model,
    string Label,
    double Confidence,
    int ClassIndex,
    IReadOnlyList<double> Outputs,
    string? RawResponse,
    string? Error,
    int StatusCode,
    long ElapsedMilliseconds);

/// <summary>
/// Real cloud/edge vision inference over HTTP using two open protocols:
/// <list type="bullet">
/// <item><b>KServe v2 / Triton HTTP</b>: preprocesses an encoded image to an NCHW
///   FP32 RGB tensor (ImageNet normalization optional) and posts to
///   <c>{endpoint}/v2/models/{model}[/versions/{version}]/infer</c>, then parses
///   the output tensor and top-1 class.</item>
/// <item><b>Generic JSON</b>: posts <c>{model, image_base64, image_mime}</c> to the
///   configured endpoint and flexibly reads <c>label/confidence</c> fields.</item>
/// </list>
/// Works with cloud inference gateways and self-hosted Triton/KServe/OVMS endpoints.
/// </summary>
public sealed class CloudVisionInferenceClient : IDisposable
{
    public const string ProtocolKserveV2 = "kserve_v2";
    public const string ProtocolGenericJson = "generic_json";

    private readonly CloudInferenceOptions _options;
    private readonly string _protocol;
    private readonly string _endpoint;
    private readonly string _model;
    private readonly string _modelVersion;
    private readonly string _inputName;
    private readonly string _outputName;
    private readonly int _width;
    private readonly int _height;
    private readonly bool _normalize;
    private readonly string[] _labels;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly int _timeoutMs;
    private bool _disposed;

    public string Protocol => _protocol;
    public string Model => _model;

    public CloudVisionInferenceClient(CloudInferenceOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _protocol = NormalizeProtocol(options.Protocol);
        if (string.IsNullOrWhiteSpace(options.Endpoint) ||
            !Uri.TryCreate(options.Endpoint.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("推理 Endpoint 必须是 http/https 绝对 URL", nameof(options));
        _endpoint = options.Endpoint.Trim();
        _model = (options.Model ?? "").Trim();
        if (_protocol == ProtocolKserveV2 && _model.Length == 0)
            throw new ArgumentException("KServe v2 协议需要填写模型名称", nameof(options));
        _modelVersion = (options.ModelVersion ?? "").Trim();
        _inputName = string.IsNullOrWhiteSpace(options.InputName) ? "input" : options.InputName.Trim();
        _outputName = (options.OutputName ?? "").Trim();
        _width = Math.Clamp(options.InputWidth <= 0 ? 224 : options.InputWidth, 16, 2048);
        _height = Math.Clamp(options.InputHeight <= 0 ? 224 : options.InputHeight, 16, 2048);
        _normalize = options.NormalizeImageNet;
        _labels = (options.Labels ?? "")
            .Split(new[] { ',', '，', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        _timeoutMs = Math.Clamp(options.TimeoutMilliseconds, 500, 120000);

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

    public static string NormalizeProtocol(string? protocol) =>
        string.Equals((protocol ?? "").Trim(), ProtocolGenericJson, StringComparison.OrdinalIgnoreCase)
            ? ProtocolGenericJson
            : ProtocolKserveV2;

    public static string BuildInferUrl(CloudInferenceOptions options)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        string endpoint = options.Endpoint.Trim().TrimEnd('/');
        if (NormalizeProtocol(options.Protocol) == ProtocolGenericJson)
            return endpoint;
        string model = options.Model.Trim().Trim('/');
        if (model.Length == 0) throw new ArgumentException("KServe v2 需要模型名称", nameof(options));
        string url = $"{endpoint}/v2/models/{Uri.EscapeDataString(model)}";
        if (!string.IsNullOrWhiteSpace(options.ModelVersion))
            url += $"/versions/{Uri.EscapeDataString(options.ModelVersion.Trim())}";
        return url + "/infer";
    }

    /// <summary>Converts a BGR Mat into an NCHW RGB FP32 tensor (optionally ImageNet-normalized).</summary>
    public static float[] BuildTensor(Mat bgr, int width, int height, bool normalizeImageNet = true)
    {
        if (bgr == null || bgr.Empty()) throw new ArgumentException("图像为空", nameof(bgr));
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        using var resized = new Mat();
        Cv2.Resize(bgr, resized, new Size(width, height), 0, 0, InterpolationFlags.Linear);
        using var rgb = new Mat();
        Cv2.CvtColor(resized, rgb, ColorConversionCodes.BGR2RGB);

        float[] mean = normalizeImageNet ? new[] { 0.485f, 0.456f, 0.406f } : new[] { 0f, 0f, 0f };
        float[] std = normalizeImageNet ? new[] { 0.229f, 0.224f, 0.225f } : new[] { 1f, 1f, 1f };
        int hw = width * height;
        float[] tensor = new float[3 * hw];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Vec3b px = rgb.At<Vec3b>(y, x);
                int offset = y * width + x;
                for (int c = 0; c < 3; c++)
                    tensor[c * hw + offset] = ((px[c] / 255f) - mean[c]) / std[c];
            }
        }
        return tensor;
    }

    public async Task<CloudInferenceResult> InferAsync(byte[] encodedImage, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var sw = Stopwatch.StartNew();
        if (encodedImage == null || encodedImage.Length == 0)
            return Failure("图像字节为空", 0, sw.ElapsedMilliseconds);

        string url;
        byte[] requestBody;
        try
        {
            using Mat bgr = Cv2.ImDecode(encodedImage, ImreadModes.Color);
            if (bgr.Empty())
                return Failure("无法解码输入图像（支持 PNG/JPEG/BMP/WebP）", 0, sw.ElapsedMilliseconds);

            url = BuildInferUrl(_options);
            if (_protocol == ProtocolKserveV2)
            {
                float[] tensor = BuildTensor(bgr, _width, _height, _normalize);
                var input = new Dictionary<string, object?>
                {
                    ["name"] = _inputName,
                    ["shape"] = new[] { 1, 3, _height, _width },
                    ["datatype"] = "FP32",
                    ["data"] = tensor
                };
                var payload = new Dictionary<string, object?>
                {
                    ["inputs"] = new object[] { input }
                };
                if (_outputName.Length > 0)
                    payload["outputs"] = new object[] { new Dictionary<string, object?> { ["name"] = _outputName } };
                requestBody = JsonSerializer.SerializeToUtf8Bytes(payload);
            }
            else
            {
                string mime = encodedImage.Length >= 4 &&
                              encodedImage[0] == 0x89 && encodedImage[1] == 0x50 &&
                              encodedImage[2] == 0x4E && encodedImage[3] == 0x47
                    ? "image/png"
                    : "image/jpeg";
                var payload = new Dictionary<string, object?>
                {
                    ["model"] = _model,
                    ["image_base64"] = Convert.ToBase64String(encodedImage),
                    ["image_mime"] = mime
                };
                requestBody = JsonSerializer.SerializeToUtf8Bytes(payload);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failure($"请求构造失败: {ex.Message}", 0, sw.ElapsedMilliseconds);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Content = new ByteArrayContent(requestBody);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (!string.IsNullOrWhiteSpace(_options.ApiToken))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiToken.Trim());

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_timeoutMs);
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            int status = (int)response.StatusCode;
            string raw = body.Length > 2000 ? body[..2000] : body;

            if (!response.IsSuccessStatusCode)
            {
                string snippet = body.Length > 300 ? body[..300] : body;
                return Failure($"HTTP {status}: {snippet}".Trim(), status, sw.ElapsedMilliseconds, raw);
            }

            return _protocol == ProtocolKserveV2
                ? ParseKserve(body, status, raw, sw.ElapsedMilliseconds)
                : ParseGeneric(body, status, raw, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            string message = ex is OperationCanceledException ? $"请求超时（{_timeoutMs}ms）" : ex.Message;
            return Failure(message, 0, sw.ElapsedMilliseconds);
        }
    }

    private CloudInferenceResult ParseKserve(string body, int status, string raw, long elapsed)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Failure("KServe 响应不是 JSON 对象", status, elapsed, raw);
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(err.GetString()))
                return Failure(err.GetString()!, status, elapsed, raw);
            if (!root.TryGetProperty("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Array ||
                outputs.GetArrayLength() == 0)
                return Failure("KServe 响应缺少 outputs 数组", status, elapsed, raw);

            JsonElement chosen = outputs[0];
            if (_outputName.Length > 0)
            {
                foreach (var candidate in outputs.EnumerateArray())
                {
                    if (candidate.ValueKind == JsonValueKind.Object &&
                        candidate.TryGetProperty("name", out var name) &&
                        string.Equals(name.GetString(), _outputName, StringComparison.Ordinal))
                    {
                        chosen = candidate;
                        break;
                    }
                }
            }
            string outputName = chosen.TryGetProperty("name", out var on) && on.ValueKind == JsonValueKind.String
                ? on.GetString() ?? ""
                : "";
            if (!chosen.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Array)
                return Failure("KServe 输出缺少 data 数组", status, elapsed, raw);

            var values = new List<double>();
            foreach (var item in dataEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out double v))
                    values.Add(v);
                else if (item.ValueKind == JsonValueKind.String &&
                         double.TryParse(item.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                    values.Add(parsed);
            }
            if (values.Count == 0)
                return Failure("KServe 输出 data 为空", status, elapsed, raw);

            int bestIndex = 0;
            double best = values[0];
            for (int i = 1; i < values.Count; i++)
            {
                if (values[i] > best)
                {
                    best = values[i];
                    bestIndex = i;
                }
            }
            string label;
            if (_labels.Length > 0)
                label = bestIndex < _labels.Length ? _labels[bestIndex] : $"class_{bestIndex}";
            else if (values.Count == 1 && outputName.Length > 0)
                label = outputName;
            else
                label = $"class_{bestIndex}";

            return new CloudInferenceResult(true, _protocol, _model, label, best, bestIndex,
                values, raw, null, status, elapsed);
        }
        catch (JsonException ex)
        {
            return Failure($"KServe 响应解析失败: {ex.Message}", status, elapsed, raw);
        }
    }

    private CloudInferenceResult ParseGeneric(string body, int status, string raw, long elapsed)
    {
        string label = "";
        double confidence = 0;
        int classIndex = -1;
        var outputs = new List<double>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(err.GetString()))
                    return Failure(err.GetString()!, status, elapsed, raw);

                foreach (string key in new[] { "label", "class", "prediction", "result", "defect", "top1" })
                {
                    if (!root.TryGetProperty(key, out var el)) continue;
                    if (el.ValueKind == JsonValueKind.String) { label = el.GetString() ?? ""; break; }
                    if (el.ValueKind == JsonValueKind.Number) { label = el.ToString(); break; }
                }
                foreach (string key in new[] { "confidence", "score", "probability", "conf" })
                {
                    if (root.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.Number &&
                        el.TryGetDouble(out double d))
                    {
                        confidence = d;
                        break;
                    }
                }
                if (root.TryGetProperty("class_index", out var idxEl) && idxEl.TryGetInt32(out int ci))
                    classIndex = ci;
                if (root.TryGetProperty("outputs", out var outs) && outs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in outs.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out double d)) outputs.Add(d);
                }
                else if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in data.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out double d)) outputs.Add(d);
                }
                if (label.Length == 0 && outputs.Count > 0)
                {
                    int best = 0;
                    for (int i = 1; i < outputs.Count; i++) if (outputs[i] > outputs[best]) best = i;
                    classIndex = best;
                    confidence = outputs[best];
                    label = _labels.Length > 0 && best < _labels.Length ? _labels[best] : $"class_{best}";
                }
            }
        }
        catch (JsonException)
        {
            label = body.Length > 120 ? body[..120] : body;
        }
        if (label.Length == 0)
        {
            string trimmed = body.Trim();
            label = trimmed.Length > 120 ? trimmed[..120] : trimmed;
        }
        return new CloudInferenceResult(true, _protocol, _model, label, confidence, classIndex,
            outputs, raw, null, status, elapsed);
    }

    private CloudInferenceResult Failure(string error, int status, long elapsed, string? raw = null)
        => new(false, _protocol, _model, "", 0, -1, Array.Empty<double>(), raw, error, status, elapsed);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttpClient) _httpClient.Dispose();
        GC.SuppressFinalize(this);
    }
}
