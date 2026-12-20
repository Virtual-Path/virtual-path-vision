using System.Globalization;
using System.IO;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using OpenCvSharp;

namespace VirtualPathVision.Cloud
{
    /// <summary>
    /// 云对象存储服务（默认 AWS S3，也支持阿里云 OSS、腾讯云 COS、华为云 OBS、
    /// Cloudflare R2、Backblaze B2、DigitalOcean Spaces、Wasabi、GCS HMAC、MinIO
    /// 以及其他 S3 兼容网关）。
    ///
    /// 对象键仍按类别/日期分目录：detections/、recordings/、reports/，
    /// 可选 KeyPrefix 统一加前缀。凭据可来自 AWS SDK 默认链，或通过
    /// <see cref="CloudStorageOptions"/> 传入 AccessKey/SecretKey（仅保存在内存）。
    /// </summary>
    public class S3Service : ICloudStorageService
    {
        private readonly IAmazonS3 _s3Client;
        private readonly string _bucketName;
        private readonly string _providerName;
        private readonly string _keyPrefix;
        private readonly bool _ownsClient;
        private bool _disposed;

        /// <summary>S3 上传成功事件</summary>
        public event Action<string>? OnUploadSuccess;

        /// <summary>S3 上传失败事件</summary>
        public event Action<string, Exception>? OnUploadError;

        public string ProviderName => _providerName;
        public string BucketName => _bucketName;

        /// <summary>
        /// 初始化 AWS S3 服务（SDK 默认凭据链）。
        /// </summary>
        /// <param name="region">AWS 区域（如 "ap-northeast-1"）</param>
        /// <param name="bucketName">S3 存储桶名称</param>
        public S3Service(string region, string bucketName)
            : this(new CloudStorageOptions
            {
                Provider = CloudStorageCatalog.AwsS3,
                Region = region,
                Bucket = bucketName
            })
        {
        }

        /// <summary>
        /// 按提供商配置初始化对象存储（S3 兼容或任意自定义 Endpoint）。
        /// </summary>
        public S3Service(CloudStorageOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            var preset = CloudStorageCatalog.Get(options.Provider);
            if (preset.Id == CloudStorageCatalog.AzureBlobSas)
                throw new ArgumentException("Azure Blob 请使用 AzureBlobStorageService / CloudStorageFactory", nameof(options));
            if (string.IsNullOrWhiteSpace(options.Bucket))
                throw new ArgumentException("S3 存储桶名称不能为空", nameof(options));

            bool hasAccess = !string.IsNullOrWhiteSpace(options.AccessKey);
            bool hasSecret = !string.IsNullOrWhiteSpace(options.SecretKey);
            if (hasAccess != hasSecret)
                throw new ArgumentException("Access Key 与 Secret Key 必须同时提供", nameof(options));

            string region = string.IsNullOrWhiteSpace(options.Region)
                ? preset.DefaultRegion
                : options.Region.Trim();
            string endpoint = (options.Endpoint ?? "").Trim().TrimEnd('/');

            var config = new AmazonS3Config
            {
                Timeout = TimeSpan.FromSeconds(30),
                MaxErrorRetry = 3,
                ForcePathStyle = options.ForcePathStyle,
                // 非 AWS S3 兼容服务通常不支持新版 SDK 默认的额外 CRC 校验头
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };

            if (preset.Id == CloudStorageCatalog.AwsS3 && endpoint.Length == 0)
            {
                config.RegionEndpoint = ResolveRegion(region);
            }
            else
            {
                if (endpoint.Length == 0)
                    endpoint = CloudStorageCatalog.ResolveEndpoint(preset, region).TrimEnd('/');
                if (endpoint.Length == 0 ||
                    !Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    throw new ArgumentException($"无效的 S3 兼容 Endpoint: {options.Endpoint}", nameof(options));
                }
                if (region.Length == 0) region = "us-east-1";
                config.ServiceURL = endpoint;
                config.AuthenticationRegion = region;
                config.UseHttp = uri.Scheme == Uri.UriSchemeHttp;
            }

            AWSCredentials? credentials = null;
            if (hasAccess)
            {
                credentials = !string.IsNullOrWhiteSpace(options.SessionToken)
                    ? new SessionAWSCredentials(options.AccessKey.Trim(), options.SecretKey.Trim(), options.SessionToken.Trim())
                    : new BasicAWSCredentials(options.AccessKey.Trim(), options.SecretKey.Trim());
            }

            _s3Client = credentials != null
                ? new AmazonS3Client(credentials, config)
                : new AmazonS3Client(config);
            _bucketName = options.Bucket.Trim();
            _providerName = preset.DisplayName;
            _keyPrefix = (options.KeyPrefix ?? "").Trim().Trim('/');
            _ownsClient = true;
        }

        /// <summary>
        /// 使用预配置的 S3 客户端初始化（用于依赖注入）。
        /// 该构造函数不拥有传入的客户端，调用方负责其生命周期，Dispose 不会释放它。
        /// </summary>
        public S3Service(IAmazonS3 s3Client, string bucketName)
        {
            _s3Client = s3Client ?? throw new ArgumentNullException(nameof(s3Client));
            if (string.IsNullOrWhiteSpace(bucketName))
                throw new ArgumentException("S3 存储桶名称不能为空", nameof(bucketName));
            _bucketName = bucketName.Trim();
            _providerName = "Injected S3 client";
            _keyPrefix = "";
            _ownsClient = false;
        }

        /// <summary>
        /// 上传检测截图到对象存储。
        /// 路径格式：detections/{yyyy-MM-dd}/{HHmmss-fff}_{mode}_{唯一后缀}.jpg
        /// </summary>
        public async Task<string> UploadDetectionScreenshotAsync(Mat frame, string mode)
        {
            ThrowIfDisposed();
            if (frame is null || frame.Empty())
                throw new ArgumentException("检测结果帧为空，无法上传到 S3", nameof(frame));

            string key = GenerateKey("detections", mode, "jpg");

            // Mat → byte[]，编码失败时不能再上传 0 字节的假 JPEG
            if (!Cv2.ImEncode(".jpg", frame, out byte[] imageBytes) || imageBytes.Length == 0)
                throw new InvalidOperationException(
                    $"OpenCV 图像编码失败（.jpg），已中止上传（帧尺寸: {frame.Width}x{frame.Height}）");

            using var stream = new MemoryStream(imageBytes);
            var request = new PutObjectRequest
            {
                BucketName = _bucketName,
                Key = key,
                InputStream = stream,
                ContentType = "image/jpeg",
                Metadata =
                {
                    ["detection-mode"] = mode,
                    ["timestamp"] = DateTime.UtcNow.ToString("O")
                }
            };

            await ExecuteUploadAsync(request, key);
            return key;
        }

        /// <summary>
        /// 上传视频录像文件到对象存储。扩展名与 Content-Type 由源文件决定（支持 MP4 / AVI 等）。
        /// </summary>
        public async Task<string> UploadRecordingAsync(string filePath)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("录像文件路径不能为空", nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException("录像文件不存在，无法上传到 S3", filePath);

            string ext = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
            if (ext.Length == 0) ext = "bin";
            string key = GenerateKey("recordings", null, ext);

            var request = new PutObjectRequest
            {
                BucketName = _bucketName,
                Key = key,
                FilePath = filePath,
                ContentType = ResolveContentType(filePath)
            };

            await ExecuteUploadAsync(request, key);
            return key;
        }

        /// <summary>
        /// 上传文本报告（JSON）到对象存储。
        /// 路径格式：reports/{yyyy-MM-dd}/{reportName}.json
        /// </summary>
        public async Task<string> UploadReportAsync(string reportJson, string reportName)
        {
            ThrowIfDisposed();
            string date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string key = $"reports/{date}/{NormalizeReportName(reportName)}";
            if (_keyPrefix.Length > 0) key = $"{_keyPrefix}/{key}";
            byte[] data = System.Text.Encoding.UTF8.GetBytes(reportJson ?? "");

            using var stream = new MemoryStream(data);
            var request = new PutObjectRequest
            {
                BucketName = _bucketName,
                Key = key,
                InputStream = stream,
                ContentType = "application/json"
            };

            await ExecuteUploadAsync(request, key);
            return key;
        }

        /// <summary>
        /// 生成预签名 URL（有效期 1 小时），用于临时访问 S3 对象。
        /// </summary>
        public string GetPreSignedUrl(string objectKey)
        {
            ThrowIfDisposed();

            var request = new GetPreSignedUrlRequest
            {
                BucketName = _bucketName,
                Key = objectKey,
                Expires = DateTime.UtcNow.AddHours(1)
            };
            return _s3Client.GetPreSignedURL(request);
        }

        /// <summary>列出指定前缀下的所有对象键。</summary>
        public async Task<List<string>> ListObjectsAsync(string prefix)
        {
            ThrowIfDisposed();

            var keys = new List<string>();
            var request = new ListObjectsV2Request
            {
                BucketName = _bucketName,
                Prefix = ApplyPrefix(prefix),
                MaxKeys = 1000
            };

            ListObjectsV2Response response;
            do
            {
                response = await _s3Client.ListObjectsV2Async(request);
                keys.AddRange(response.S3Objects.Select(o => o.Key));
                request.ContinuationToken = response.NextContinuationToken;
            } while (response.IsTruncated == true);

            return keys;
        }

        /// <summary>
        /// 检查存储桶是否可访问。优先 GetBucketLocation；若 S3 兼容服务不支持或
        /// 凭据只有对象写/读权限（AccessDenied），回退到 ListObjectsV2(MaxKeys=1)
        /// 探测。若回退也仅返回 AccessDenied，说明 Endpoint 与签名已被服务识别，
        /// 视为连通（仅缺 ListBucket 权限）；InvalidAccessKeyId / 签名错误 / 无桶仍失败。
        /// </summary>
        public async Task<bool> HealthCheckAsync()
        {
            ThrowIfDisposed();
            try
            {
                await _s3Client.GetBucketLocationAsync(_bucketName);
                return true;
            }
            catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
            {
                return await ProbeListAccessAsync();
            }
            catch
            {
                return await ProbeListAccessAsync();
            }
        }

        private async Task<bool> ProbeListAccessAsync()
        {
            try
            {
                await _s3Client.ListObjectsV2Async(new ListObjectsV2Request
                {
                    BucketName = _bucketName,
                    MaxKeys = 1
                });
                return true;
            }
            catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.Forbidden &&
                                               string.Equals(ex.ErrorCode, "AccessDenied", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 执行上传。事件在 try/catch 之外触发，订阅者异常不会被误报为上传失败。
        /// </summary>
        private async Task ExecuteUploadAsync(PutObjectRequest request, string key)
        {
            ThrowIfDisposed();

            try
            {
                await _s3Client.PutObjectAsync(request);
            }
            catch (Exception ex)
            {
                OnUploadError?.Invoke(key, ex);
                throw;
            }

            OnUploadSuccess?.Invoke(key);
        }

        /// <summary>按扩展名返回常见媒体 MIME 类型（供 S3/OSS/COS 等对象存储使用）。</summary>
        public static string ResolveContentType(string filePath)
        {
            string ext = Path.GetExtension(filePath ?? "").ToLowerInvariant();
            return ext switch
            {
                ".mp4" or ".m4v" => "video/mp4",
                ".mov" => "video/quicktime",
                ".avi" => "video/avi",
                ".mkv" => "video/x-matroska",
                ".webm" => "video/webm",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".bmp" => "image/bmp",
                ".json" => "application/json",
                _ => "application/octet-stream"
            };
        }

        /// <summary>规范化报告名：去掉目录分隔符并避免追加重复的 .json 后缀。</summary>
        public static string NormalizeReportName(string? reportName)
        {
            string name = (reportName ?? "").Trim().Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name[(slash + 1)..];
            if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                name = name[..^5];
            if (name.Length == 0) name = "report";
            return name + ".json";
        }

        /// <summary>生成对象键：类别/日期/毫秒时间+模式+随机后缀；可选统一 KeyPrefix。</summary>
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

        /// <summary>
        /// 解析区域端点。区域无效时抛出明确异常，避免 SDK 静默回退到默认区域。
        /// </summary>
        private static Amazon.RegionEndpoint ResolveRegion(string region)
        {
            if (string.IsNullOrWhiteSpace(region))
                throw new ArgumentException("AWS 区域不能为空", nameof(region));

            var endpoint = Amazon.RegionEndpoint.GetBySystemName(region);
            if (endpoint is null)
                throw new ArgumentException($"未知的 AWS 区域: '{region}'", nameof(region));

            return endpoint;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(S3Service));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 依赖注入的客户端由调用方负责释放，此处只释放自身创建的实例
            if (_ownsClient)
                _s3Client?.Dispose();

            GC.SuppressFinalize(this);
        }
    }
}
