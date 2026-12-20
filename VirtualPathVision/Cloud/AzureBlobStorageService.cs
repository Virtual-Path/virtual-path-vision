using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using OpenCvSharp;

namespace VirtualPathVision.Cloud;

/// <summary>
/// Azure Blob Storage 上传实现：使用容器级 SAS URL（包含写入/读取权限），
/// 通过 BlockBlob PUT 上传截图、录像与 JSON 报告。无需 Shared Key 签名，
/// 兼容 Azure 国际版与由世纪互联运营的 Azure 中国版（只要 SAS URL 可用）。
/// 注意：SAS 有效期由生成 SAS 时决定；<see cref="GetPreSignedUrl"/> 直接返回带 SAS 的对象 URL。
/// </summary>
public sealed class AzureBlobStorageService : ICloudStorageService
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _containerSasUrl;
    private readonly string _basePath;
    private readonly string _sasQuery;
    private readonly string _queryString;
    private readonly string _containerName;
    private readonly string _keyPrefix;
    private bool _disposed;

    public string ProviderName => "Azure Blob (Container SAS)";
    public string BucketName => _containerName;

    public event Action<string>? OnUploadSuccess;
    public event Action<string, Exception>? OnUploadError;

    public AzureBlobStorageService(string containerSasUrl, string keyPrefix = "", HttpClient? httpClient = null)
    {
        if (!TryParseContainerSas(containerSasUrl, out string basePath, out string query, out string containerName))
            throw new ArgumentException("Azure Blob 需要包含 SAS 查询参数的容器 URL（https://<account>.blob.core.windows.net/<container>?<SAS>）",
                nameof(containerSasUrl));

        _containerSasUrl = containerSasUrl.Trim();
        _basePath = basePath;
        _sasQuery = query;
        _queryString = query.TrimStart('?');
        _containerName = containerName;
        _keyPrefix = (keyPrefix ?? "").Trim().Trim('/');

        if (httpClient != null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _ownsHttpClient = true;
        }
    }

    private static bool TryParseContainerSas(string? containerSasUrl, out string basePath, out string sasQuery, out string containerName)
    {
        basePath = "";
        sasQuery = "";
        containerName = "";
        if (string.IsNullOrWhiteSpace(containerSasUrl)) return false;
        string trimmed = containerSasUrl.Trim();
        int q = trimmed.IndexOf('?');
        if (q <= 0 || q == trimmed.Length - 1) return false;
        string before = trimmed[..q].TrimEnd('/');
        string query = trimmed[(q + 1)..];
        if (!Uri.TryCreate(before, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;
        string path = uri.AbsolutePath.Trim('/');
        if (path.Length == 0) return false;
        int slash = path.LastIndexOf('/');
        containerName = Uri.UnescapeDataString(slash >= 0 ? path[(slash + 1)..] : path);
        basePath = before;
        sasQuery = "?" + query;
        return containerName.Length > 0;
    }

    /// <summary>把容器 SAS URL 与对象键拼成完整 Blob URL（对象键按路径段做 URL 编码，保留 SAS 参数）。</summary>
    public static string BuildBlobUrl(string containerSasUrl, string objectKey)
    {
        if (!TryParseContainerSas(containerSasUrl, out string basePath, out string sasQuery, out _))
            throw new ArgumentException("无效的 Azure 容器 SAS URL", nameof(containerSasUrl));
        return basePath + "/" + EncodeKey(objectKey) + sasQuery;
    }

    private static string EncodeKey(string objectKey)
    {
        string key = (objectKey ?? "").Trim().TrimStart('/');
        if (key.Length == 0)
            throw new ArgumentException("对象键不能为空", nameof(objectKey));
        return string.Join("/", key.Split('/').Select(Uri.EscapeDataString));
    }

    public async Task<string> UploadDetectionScreenshotAsync(Mat frame, string mode)
    {
        ThrowIfDisposed();
        if (frame is null || frame.Empty())
            throw new ArgumentException("检测结果帧为空，无法上传到 Azure Blob", nameof(frame));
        if (!Cv2.ImEncode(".jpg", frame, out byte[] imageBytes) || imageBytes.Length == 0)
            throw new InvalidOperationException(
                $"OpenCV 图像编码失败（.jpg），已中止上传（帧尺寸: {frame.Width}x{frame.Height}）");

        string key = GenerateKey("detections", mode, "jpg");
        await UploadBytesAsync(key, imageBytes, "image/jpeg").ConfigureAwait(false);
        return key;
    }

    public async Task<string> UploadRecordingAsync(string filePath)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("录像文件路径不能为空", nameof(filePath));
        if (!File.Exists(filePath))
            throw new FileNotFoundException("录像文件不存在，无法上传到 Azure Blob", filePath);

        string ext = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
        if (ext.Length == 0) ext = "bin";
        string key = GenerateKey("recordings", null, ext);
        byte[] bytes = await File.ReadAllBytesAsync(filePath).ConfigureAwait(false);
        await UploadBytesAsync(key, bytes, S3Service.ResolveContentType(filePath)).ConfigureAwait(false);
        return key;
    }

    public async Task<string> UploadReportAsync(string reportJson, string reportName)
    {
        ThrowIfDisposed();
        string date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string key = ApplyPrefix($"reports/{date}/{S3Service.NormalizeReportName(reportName)}");
        byte[] bytes = Encoding.UTF8.GetBytes(reportJson ?? "");
        await UploadBytesAsync(key, bytes, "application/json").ConfigureAwait(false);
        return key;
    }

    private async Task UploadBytesAsync(string key, byte[] bytes, string contentType)
    {
        ThrowIfDisposed();
        string url = BuildBlobUrl(_containerSasUrl, key);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, url);
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            request.Headers.TryAddWithoutValidation("x-ms-blob-type", "BlockBlob");
            request.Headers.TryAddWithoutValidation("x-ms-version", "2021-12-02");

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseContentRead)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (body.Length > 300) body = body[..300];
                throw new HttpRequestException(
                    $"Azure Blob 上传失败: HTTP {(int)response.StatusCode} {body}".Trim());
            }
        }
        catch (Exception ex)
        {
            OnUploadError?.Invoke(key, ex);
            throw;
        }

        OnUploadSuccess?.Invoke(key);
    }

    public string GetPreSignedUrl(string objectKey)
    {
        ThrowIfDisposed();
        return BuildBlobUrl(_containerSasUrl, objectKey);
    }

    public async Task<List<string>> ListObjectsAsync(string prefix)
    {
        ThrowIfDisposed();
        var keys = new List<string>();
        string? marker = null;
        int guard = 0;
        do
        {
            var query = new StringBuilder("restype=container&comp=list&maxresults=1000");
            string fullPrefix = ApplyPrefix(prefix ?? "");
            if (fullPrefix.Length > 0)
                query.Append("&prefix=").Append(Uri.EscapeDataString(fullPrefix));
            if (!string.IsNullOrEmpty(marker))
                query.Append("&marker=").Append(Uri.EscapeDataString(marker));

            string url = $"{_basePath}?{query}&{_queryString}";
            using var response = await _httpClient.GetAsync(url).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (body.Length > 300) body = body[..300];
                throw new HttpRequestException($"Azure Blob 列表失败: HTTP {(int)response.StatusCode} {body}".Trim());
            }

            string xml = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var doc = XDocument.Parse(xml);
            foreach (var blob in doc.Descendants().Where(e => e.Name.LocalName == "Blob"))
            {
                string? name = blob.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value;
                if (!string.IsNullOrEmpty(name)) keys.Add(name);
            }
            marker = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "NextMarker")?.Value;
            if (string.IsNullOrWhiteSpace(marker)) marker = null;
        } while (marker != null && guard++ < 1000);

        return keys;
    }

    /// <summary>
    /// Azure SAS 健康探测：对不存在的探针对象发 HEAD，404 表示 SAS 签名被接受
    /// （仅对象不存在），403 表示 SAS 无效/过期，网络异常返回 false。
    /// </summary>
    public async Task<bool> HealthCheckAsync()
    {
        ThrowIfDisposed();
        try
        {
            string url = BuildBlobUrl(_containerSasUrl, "__vpv_health_probe__");
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            int code = (int)response.StatusCode;
            return code == 200 || code == 404;
        }
        catch
        {
            return false;
        }
    }

    private string GenerateKey(string category, string? mode, string ext)
    {
        DateTime now = DateTime.UtcNow;
        string date = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string time = now.ToString("HHmmss-fff", CultureInfo.InvariantCulture);
        string suffix = string.IsNullOrEmpty(mode) ? "" : $"_{mode}";
        string unique = Guid.NewGuid().ToString("N")[..6];
        return ApplyPrefix($"{category}/{date}/{time}{suffix}_{unique}.{ext}");
    }

    private string ApplyPrefix(string key)
    {
        string trimmed = (key ?? "").TrimStart('/');
        return _keyPrefix.Length == 0 ? trimmed : $"{_keyPrefix}/{trimmed}";
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AzureBlobStorageService));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttpClient) _httpClient.Dispose();
        GC.SuppressFinalize(this);
    }
}
