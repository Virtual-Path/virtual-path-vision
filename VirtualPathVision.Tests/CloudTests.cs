using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using VirtualPathVision.Cloud;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Headless tests for the multi-cloud layer: provider catalog/factory,
    /// S3 helpers, Azure Blob SAS uploads/list/health, alert push providers
    /// and KServe v2 / generic JSON vision inference.
    /// </summary>
    internal static class CloudTests
    {
        private static int _passed;
        private static int _failed;

        private static void Check(string name, bool condition, string detail = "")
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine($"  PASS  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
            else
            {
                _failed++;
                Console.WriteLine($"  FAIL  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
        }

        public static int Run()
        {
            Console.WriteLine("=== cloud services tests ===");
            _passed = 0;
            _failed = 0;

            CatalogAndFactory_SelectProviders();
            S3Helpers_ContentTypesReportsAndValidation();
            AzureBlob_UploadListHealthAndFailures();
            Notify_BuildsProviderPayloadsAndSignatures();
            Notify_ReportsBusinessAndHttpErrors();
            Inference_BuildsTensorsAndUrls();
            Inference_KserveV2RoundTripAndErrors();
            Inference_GenericJsonRoundTrip();

            Console.WriteLine($"=== cloud tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        // ---- Storage catalog / factory ------------------------------------

        private static void CatalogAndFactory_SelectProviders()
        {
            var ids = CloudStorageCatalog.All.Select(p => p.Id).ToList();
            Check("cloud storage: catalog includes domestic providers",
                ids.Contains("aliyun-oss") && ids.Contains("tencent-cos") && ids.Contains("huawei-obs"),
                string.Join(",", ids));
            Check("cloud storage: catalog includes international providers",
                ids.Contains("aws-s3") && ids.Contains("cloudflare-r2") && ids.Contains("google-gcs") &&
                ids.Contains("azure-blob-sas") && ids.Contains("minio"));

            var aliyun = CloudStorageCatalog.Get("aliyun-oss");
            Check("cloud storage: resolves OSS endpoint for region",
                CloudStorageCatalog.ResolveEndpoint(aliyun, "cn-shanghai") == "https://oss-cn-shanghai.aliyuncs.com",
                CloudStorageCatalog.ResolveEndpoint(aliyun, "cn-shanghai"));
            var tencent = CloudStorageCatalog.Get("tencent-cos");
            Check("cloud storage: resolves COS endpoint for region",
                CloudStorageCatalog.ResolveEndpoint(tencent, "") == "https://cos.ap-guangzhou.myqcloud.com",
                CloudStorageCatalog.ResolveEndpoint(tencent, ""));
            var huawei = CloudStorageCatalog.Get("huawei-obs");
            Check("cloud storage: resolves OBS endpoint for region",
                CloudStorageCatalog.ResolveEndpoint(huawei, "cn-east-3") == "https://obs.cn-east-3.myhuaweicloud.com");
            Check("cloud storage: presets set path-style defaults",
                CloudStorageCatalog.Get("minio").ForcePathStyle &&
                CloudStorageCatalog.Get("cloudflare-r2").ForcePathStyle &&
                !CloudStorageCatalog.Get("aws-s3").ForcePathStyle);

            bool unknownThrew = false;
            try { CloudStorageCatalog.Get("nope"); } catch (ArgumentException) { unknownThrew = true; }
            Check("cloud storage: unknown provider rejected", unknownThrew);

            using (var oss = CloudStorageFactory.Create(new CloudStorageOptions
            {
                Provider = "aliyun-oss",
                Bucket = "vision-bucket",
                Region = "cn-hangzhou",
                AccessKey = "ak",
                SecretKey = "sk"
            }))
            {
                Check("cloud storage: factory creates S3-compatible OSS client",
                    oss is S3Service && oss.ProviderName.Contains("OSS") && oss.BucketName == "vision-bucket",
                    $"{oss.GetType().Name}/{oss.ProviderName}");
            }

            using (var custom = CloudStorageFactory.Create(new CloudStorageOptions
            {
                Provider = "custom-s3",
                Bucket = "evidence",
                Endpoint = "http://127.0.0.1:9000",
                Region = "us-east-1",
                ForcePathStyle = true,
                AccessKey = "minioadmin",
                SecretKey = "minioadmin"
            }))
            {
                Check("cloud storage: factory creates custom S3 endpoint client",
                    custom is S3Service && custom.ProviderName == "Custom S3-compatible");
            }

            var sasUrl = "https://acct.blob.core.windows.net/vision?sv=2022-11-02&sig=abc";
            using (var azure = CloudStorageFactory.Create(new CloudStorageOptions
            {
                Provider = "azure-blob-sas",
                Endpoint = sasUrl
            }))
            {
                Check("cloud storage: factory creates Azure SAS client",
                    azure is AzureBlobStorageService && azure.ProviderName.Contains("Azure"));
            }

            bool keyPairThrew = false;
            try
            {
                using var _ = CloudStorageFactory.Create(new CloudStorageOptions
                {
                    Provider = "aliyun-oss", Bucket = "b", Region = "cn-hangzhou", AccessKey = "only-ak"
                });
            }
            catch (ArgumentException) { keyPairThrew = true; }
            Check("cloud storage: access key without secret rejected", keyPairThrew);

            bool missingBucket = false;
            try { using var _ = CloudStorageFactory.Create(new CloudStorageOptions { Provider = "aws-s3", Bucket = "" }); }
            catch (ArgumentException) { missingBucket = true; }
            Check("cloud storage: S3 provider requires bucket", missingBucket);

            bool missingSas = false;
            try { using var _ = CloudStorageFactory.Create(new CloudStorageOptions { Provider = "azure-blob-sas", Endpoint = "https://acct.blob.core.windows.net/c" }); }
            catch (ArgumentException) { missingSas = true; }
            Check("cloud storage: Azure provider requires SAS query", missingSas);
        }

        private static void S3Helpers_ContentTypesReportsAndValidation()
        {
            Check("s3: recording content types follow extension",
                S3Service.ResolveContentType("clip.mp4") == "video/mp4" &&
                S3Service.ResolveContentType("clip.AVI") == "video/avi" &&
                S3Service.ResolveContentType("clip.mov") == "video/quicktime" &&
                S3Service.ResolveContentType("report.json") == "application/json" &&
                S3Service.ResolveContentType("blob.xyz") == "application/octet-stream");
            Check("s3: report name strips paths and duplicate .json",
                S3Service.NormalizeReportName("../dir/evaluation-1.json") == "evaluation-1.json" &&
                S3Service.NormalizeReportName("summary") == "summary.json" &&
                S3Service.NormalizeReportName("") == "report.json" &&
                S3Service.NormalizeReportName("EVAL.JSON") == "EVAL.json");

            using var svc = new S3Service(new CloudStorageOptions
            {
                Provider = "custom-s3",
                Bucket = "evidence",
                Endpoint = "http://127.0.0.1:9000",
                Region = "us-east-1",
                ForcePathStyle = true,
                AccessKey = "ak",
                SecretKey = "sk"
            });
            bool missingFileThrew = false;
            try
            {
                svc.UploadRecordingAsync(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.mp4"))
                    .GetAwaiter().GetResult();
            }
            catch (FileNotFoundException) { missingFileThrew = true; }
            Check("s3: recording upload rejects missing file before network", missingFileThrew);
        }

        // ---- Azure Blob SAS ------------------------------------------------

        private static void AzureBlob_UploadListHealthAndFailures()
        {
            const string sasUrl = "https://acct.blob.core.windows.net/vision?sv=2022-11-02&sr=c&sig=abc%2Bdef";
            Check("azure: builds encoded blob URL preserving SAS",
                AzureBlobStorageService.BuildBlobUrl(sasUrl, "detections/2026/a b.jpg") ==
                "https://acct.blob.core.windows.net/vision/detections/2026/a%20b.jpg?sv=2022-11-02&sr=c&sig=abc%2Bdef",
                AzureBlobStorageService.BuildBlobUrl(sasUrl, "detections/2026/a b.jpg"));
            bool invalidThrew = false;
            try { AzureBlobStorageService.BuildBlobUrl("https://acct.blob.core.windows.net/vision", "x"); }
            catch (ArgumentException) { invalidThrew = true; }
            Check("azure: URL without SAS rejected", invalidThrew);

            var handler = new FakeHttpHandler((req, body) =>
            {
                if (req.Method == HttpMethod.Get)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            "<?xml version=\"1.0\"?><EnumerationResults><Blobs>" +
                            "<Blob><Name>reports/2026/a.json</Name></Blob>" +
                            "<Blob><Name>reports/2026/b.json</Name></Blob>" +
                            "</Blobs><NextMarker /></EnumerationResults>",
                            Encoding.UTF8, "application/xml")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.Created);
            });
            using var http = new HttpClient(handler);
            using var azure = new AzureBlobStorageService(sasUrl, keyPrefix: "plant1", httpClient: http);
            var succeeded = new List<string>();
            azure.OnUploadSuccess += key => succeeded.Add(key);

            string reportKey = azure.UploadReportAsync("{\"ok\":true}", "evaluation-1.json")
                .GetAwaiter().GetResult();
            var put = handler.Requests.Last();
            Check("azure: report PUT hits container/prefix path with SAS",
                put.Method == "PUT" &&
                put.Url.StartsWith("https://acct.blob.core.windows.net/vision/plant1/reports/", StringComparison.Ordinal) &&
                put.Url.Contains("/evaluation-1.json?sv=2022-11-02&sr=c&sig=abc%2Bdef"),
                put.Url);
            Check("azure: report PUT uses BlockBlob + JSON content type",
                put.Header("x-ms-blob-type") == "BlockBlob" &&
                (put.Header("Content-Type") ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase),
                $"{put.Header("x-ms-blob-type")} / {put.Header("Content-Type")}");
            Check("azure: report body and success event",
                Encoding.UTF8.GetString(put.Body) == "{\"ok\":true}" && succeeded.Contains(reportKey));

            string dir = Path.Combine(Path.GetTempPath(), "vpv-tests", $"cloud-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string mp4 = Path.Combine(dir, "clip.mp4");
                File.WriteAllBytes(mp4, new byte[] { 1, 2, 3, 4 });
                string recKey = azure.UploadRecordingAsync(mp4).GetAwaiter().GetResult();
                var recPut = handler.Requests.Last();
                Check("azure: recording uses source mp4 extension and MIME",
                    recPut.Url.Contains("/recordings/") && recPut.Url.Contains(".mp4?") &&
                    (recPut.Header("Content-Type") ?? "").StartsWith("video/mp4", StringComparison.OrdinalIgnoreCase) &&
                    recPut.Body.SequenceEqual(new byte[] { 1, 2, 3, 4 }) &&
                    recKey.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase),
                    recPut.Url);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }

            var listed = azure.ListObjectsAsync("reports/").GetAwaiter().GetResult();
            Check("azure: lists blobs from XML response",
                listed.SequenceEqual(new[] { "reports/2026/a.json", "reports/2026/b.json" }),
                string.Join(",", listed));
            var listReq = handler.Requests.Last();
            Check("azure: list request carries restype/comp/prefix + SAS",
                listReq.Url.Contains("restype=container&comp=list") &&
                listReq.Url.Contains("prefix=plant1%2Freports%2F") &&
                listReq.Url.Contains("sig=abc%2Bdef"), listReq.Url);

            var health404 = new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
            using (var h404 = new HttpClient(health404))
            using (var az = new AzureBlobStorageService(sasUrl, httpClient: h404))
                Check("azure: health check treats 404 probe as SAS accepted",
                    az.HealthCheckAsync().GetAwaiter().GetResult());
            var health403 = new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden));
            using (var h403 = new HttpClient(health403))
            using (var az = new AzureBlobStorageService(sasUrl, httpClient: h403))
                Check("azure: health check rejects 403",
                    !az.HealthCheckAsync().GetAwaiter().GetResult());

            var failing = new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("AuthenticationFailed")
            });
            using (var hf = new HttpClient(failing))
            using (var az = new AzureBlobStorageService(sasUrl, httpClient: hf))
            {
                var errorKeys = new List<string>();
                az.OnUploadError += (key, _) => errorKeys.Add(key);
                bool threw = false;
                try { az.UploadReportAsync("{}", "x").GetAwaiter().GetResult(); }
                catch (HttpRequestException) { threw = true; }
                Check("azure: upload failure raises error event and throws", threw && errorKeys.Count == 1);
            }

            var png = MakeTinyPng();
            var pngHandler = new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Created));
            using (var hp = new HttpClient(pngHandler))
            using (var az = new AzureBlobStorageService(sasUrl, httpClient: hp))
            using (var mat = Cv2.ImDecode(png, ImreadModes.Color))
            {
                string key = az.UploadDetectionScreenshotAsync(mat, "Canny").GetAwaiter().GetResult();
                var shot = pngHandler.Requests.Last();
                Check("azure: screenshot upload encodes JPEG under detections/",
                    key.Contains("detections/") && key.Contains("Canny") &&
                    (shot.Header("Content-Type") ?? "").StartsWith("image/jpeg", StringComparison.OrdinalIgnoreCase) &&
                    shot.Body.Length > 2 && shot.Body[0] == 0xFF && shot.Body[1] == 0xD8,
                    key);
            }
        }

        // ---- Notification push ---------------------------------------------

        private static void Notify_BuildsProviderPayloadsAndSignatures()
        {
            var ids = CloudNotifyCatalog.All.Select(p => p.Id).ToList();
            Check("notify: catalog includes domestic and international providers",
                ids.Contains("dingtalk") && ids.Contains("wecom") && ids.Contains("feishu") &&
                ids.Contains("slack") && ids.Contains("teams") && ids.Contains("generic"));

            // DingTalk signed
            var dtHandler = new FakeHttpHandler((_, _) => JsonResponse(200, "{\"errcode\":0,\"errmsg\":\"ok\"}"));
            using (var http = new HttpClient(dtHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "dingtalk",
                WebhookUrl = "https://oapi.dingtalk.com/robot/send?access_token=abc",
                Secret = "SEC-ding"
            }, http))
            {
                var res = svc.SendAlertAsync("Alert", "Line A NG", 4).GetAwaiter().GetResult();
                var req = dtHandler.Requests.Last();
                var query = ParseQuery(req.Url);
                var body = JsonDocument.Parse(req.Body).RootElement;
                bool signOk = query.TryGetValue("timestamp", out var ts) &&
                              query.TryGetValue("sign", out var sign) &&
                              sign == CloudNotificationService.ComputeDingTalkSign("SEC-ding", long.Parse(ts));
                Check("notify: DingTalk signs URL and returns success",
                    res.Success && res.Provider == "dingtalk" && signOk, res.Error ?? req.Url);
                Check("notify: DingTalk sends markdown payload",
                    body.GetProperty("msgtype").GetString() == "markdown" &&
                    body.GetProperty("markdown").GetProperty("title").GetString() == "Alert" &&
                    body.GetProperty("markdown").GetProperty("text").GetString()!.Contains("Line A NG"));
            }

            // WeCom
            var wcHandler = new FakeHttpHandler((_, _) => JsonResponse(200, "{\"errcode\":0,\"errmsg\":\"ok\"}"));
            using (var http = new HttpClient(wcHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "wecom",
                WebhookUrl = "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=abc"
            }, http))
            {
                var res = svc.SendAlertAsync("Alert", "Station 1").GetAwaiter().GetResult();
                var body = JsonDocument.Parse(wcHandler.Requests.Last().Body).RootElement;
                Check("notify: WeCom markdown payload",
                    res.Success && body.GetProperty("msgtype").GetString() == "markdown" &&
                    body.GetProperty("markdown").GetProperty("content").GetString()!.Contains("Station 1"));
            }

            // Feishu signed
            var fsHandler = new FakeHttpHandler((_, _) => JsonResponse(200, "{\"code\":0,\"msg\":\"success\"}"));
            using (var http = new HttpClient(fsHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "feishu",
                WebhookUrl = "https://open.feishu.cn/open-apis/bot/v2/hook/abc",
                Secret = "SEC-fs"
            }, http))
            {
                var res = svc.SendAlertAsync("飞书告警", "NG 1").GetAwaiter().GetResult();
                var req = fsHandler.Requests.Last();
                var query = ParseQuery(req.Url);
                bool signOk = query.TryGetValue("timestamp", out var ts) &&
                              query.TryGetValue("sign", out var sign) &&
                              sign == CloudNotificationService.ComputeFeishuSign("SEC-fs", long.Parse(ts));
                var body = JsonDocument.Parse(req.Body).RootElement;
                Check("notify: Feishu signs URL and sends text payload",
                    res.Success && signOk &&
                    body.GetProperty("msg_type").GetString() == "text" &&
                    body.GetProperty("content").GetProperty("text").GetString()!.Contains("NG 1"),
                    res.Error ?? req.Url);
            }

            // Slack
            var slackHandler = new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("ok", Encoding.UTF8, "text/plain")
            });
            using (var http = new HttpClient(slackHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "slack",
                WebhookUrl = "https://hooks.slack.com/services/T/B/X"
            }, http))
            {
                var res = svc.SendAlertAsync("Alert", "Slack NG").GetAwaiter().GetResult();
                var body = JsonDocument.Parse(slackHandler.Requests.Last().Body).RootElement;
                Check("notify: Slack text payload",
                    res.Success && body.GetProperty("text").GetString()!.Contains("Slack NG"));
            }

            // Teams
            var teamsHandler = new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK));
            using (var http = new HttpClient(teamsHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "teams",
                WebhookUrl = "https://example.webhook.office.com/webhookb2/abc"
            }, http))
            {
                var res = svc.SendAlertAsync("Alert", "Teams NG", severity: 5).GetAwaiter().GetResult();
                var body = JsonDocument.Parse(teamsHandler.Requests.Last().Body).RootElement;
                Check("notify: Teams MessageCard payload",
                    res.Success && body.GetProperty("@type").GetString() == "MessageCard" &&
                    body.GetProperty("themeColor").GetString() == "D93025" &&
                    body.GetProperty("text").GetString() == "Teams NG");
            }

            // Generic with bearer
            var genericHandler = new FakeHttpHandler((_, _) => JsonResponse(200, "{\"ok\":true}"));
            using (var http = new HttpClient(genericHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "generic",
                WebhookUrl = "https://alerts.example.com/hook",
                Token = "bearer-token-1"
            }, http))
            {
                var res = svc.SendAlertAsync("Alert", "Generic NG", severity: 4).GetAwaiter().GetResult();
                var req = genericHandler.Requests.Last();
                var body = JsonDocument.Parse(req.Body).RootElement;
                Check("notify: generic webhook sends JSON + bearer token",
                    res.Success && req.Header("Authorization") == "Bearer bearer-token-1" &&
                    body.GetProperty("source").GetString() == "VirtualPathVision" &&
                    body.GetProperty("type").GetString() == "inspection-alert" &&
                    body.GetProperty("severity").GetInt32() == 4 &&
                    body.GetProperty("title").GetString() == "Alert" &&
                    body.GetProperty("message").GetString() == "Generic NG" &&
                    DateTimeOffset.TryParse(body.GetProperty("timestampUtc").GetString(), out _));
            }

            bool badUrl = false;
            try { using var _ = new CloudNotificationService(new CloudNotifyOptions { Provider = "generic", WebhookUrl = "ftp://x" }); }
            catch (ArgumentException) { badUrl = true; }
            Check("notify: non-http webhook rejected", badUrl);
        }

        private static void Notify_ReportsBusinessAndHttpErrors()
        {
            var dingHandler = new FakeHttpHandler((_, _) =>
                JsonResponse(200, "{\"errcode\":310000,\"errmsg\":\"sign not match\"}"));
            using (var http = new HttpClient(dingHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "dingtalk", WebhookUrl = "https://oapi.dingtalk.com/robot/send?access_token=x"
            }, http))
            {
                var res = svc.SendAlertAsync("A", "B").GetAwaiter().GetResult();
                Check("notify: DingTalk errcode reported as failure",
                    !res.Success && (res.Error ?? "").Contains("310000"), res.Error ?? "");
            }

            var wecomHandler = new FakeHttpHandler((_, _) => JsonResponse(200, "{\"errcode\":93000,\"errmsg\":\"invalid webhook\"}"));
            using (var http = new HttpClient(wecomHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "wecom", WebhookUrl = "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=x"
            }, http))
            {
                var res = svc.SendAlertAsync("A", "B").GetAwaiter().GetResult();
                Check("notify: WeCom errcode reported as failure",
                    !res.Success && (res.Error ?? "").Contains("93000"), res.Error ?? "");
            }

            var failHandler = new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("boom")
            });
            using (var http = new HttpClient(failHandler))
            using (var svc = new CloudNotificationService(new CloudNotifyOptions
            {
                Provider = "generic", WebhookUrl = "https://alerts.example.com/hook"
            }, http))
            {
                var res = svc.SendAlertAsync("A", "B").GetAwaiter().GetResult();
                Check("notify: HTTP 500 returned as failure with status",
                    !res.Success && res.StatusCode == 500 && (res.Error ?? "").Contains("500"),
                    res.Error ?? "");
            }
        }

        // ---- Cloud vision inference ----------------------------------------

        private static void Inference_BuildsTensorsAndUrls()
        {
            Check("inference: builds KServe v2 URL with optional version",
                CloudVisionInferenceClient.BuildInferUrl(new CloudInferenceOptions
                {
                    Protocol = "kserve_v2", Endpoint = "https://ai.example.com/", Model = "resnet", ModelVersion = "2"
                }) == "https://ai.example.com/v2/models/resnet/versions/2/infer");
            Check("inference: builds KServe v2 URL without version",
                CloudVisionInferenceClient.BuildInferUrl(new CloudInferenceOptions
                {
                    Protocol = "kserve_v2", Endpoint = "http://127.0.0.1:8000", Model = "defect-cls"
                }) == "http://127.0.0.1:8000/v2/models/defect-cls/infer");
            Check("inference: generic JSON keeps endpoint as-is",
                CloudVisionInferenceClient.BuildInferUrl(new CloudInferenceOptions
                {
                    Protocol = "generic_json", Endpoint = "https://ai.example.com/predict/", Model = "x"
                }) == "https://ai.example.com/predict");

            using var mat = new Mat(2, 2, MatType.CV_8UC3);
            mat.At<Vec3b>(0, 0) = new Vec3b(30, 60, 90); // BGR (0,0) -> RGB (90,60,30) in C0/C1/C2
            mat.At<Vec3b>(0, 1) = new Vec3b(0, 0, 0);
            mat.At<Vec3b>(1, 0) = new Vec3b(255, 255, 255);
            mat.At<Vec3b>(1, 1) = new Vec3b(0, 0, 255);
            float[] tensor = CloudVisionInferenceClient.BuildTensor(mat, 2, 2, normalizeImageNet: false);
            Check("inference: tensor is NCHW RGB [1,3,H,W]",
                tensor.Length == 12 &&
                Math.Abs(tensor[0] - 90f / 255f) < 1e-5f &&
                Math.Abs(tensor[4] - 60f / 255f) < 1e-5f &&
                Math.Abs(tensor[8] - 30f / 255f) < 1e-5f &&
                Math.Abs(tensor[2] - 1f) < 1e-5f &&
                Math.Abs(tensor[3] - 1f) < 1e-5f,
                $"len={tensor.Length}");

            bool missingModel = false;
            try { using var _ = new CloudVisionInferenceClient(new CloudInferenceOptions { Protocol = "kserve_v2", Endpoint = "http://x", Model = "" }); }
            catch (ArgumentException) { missingModel = true; }
            Check("inference: KServe client requires model", missingModel);

            bool badProtocolEndpoint = false;
            try { using var _ = new CloudVisionInferenceClient(new CloudInferenceOptions { Protocol = "kserve_v2", Endpoint = "file:///x", Model = "m" }); }
            catch (ArgumentException) { badProtocolEndpoint = true; }
            Check("inference: non-http endpoint rejected", badProtocolEndpoint);
        }

        private static void Inference_KserveV2RoundTripAndErrors()
        {
            byte[] png = MakeTinyPng();
            var handler = new FakeHttpHandler((_, _) => JsonResponse(200,
                "{\"outputs\":[{\"name\":\"scores\",\"datatype\":\"FP32\",\"shape\":[1,3],\"data\":[0.1,0.8,0.1]}]}"));
            using var http = new HttpClient(handler);
            using var client = new CloudVisionInferenceClient(new CloudInferenceOptions
            {
                Protocol = "kserve_v2",
                Endpoint = "https://infer.example.com/",
                Model = "defect-cls",
                InputWidth = 16,
                InputHeight = 16,
                NormalizeImageNet = false,
                Labels = "ok, scratch, dent",
                ApiToken = "infer-token"
            }, http);
            var res = client.InferAsync(png).GetAwaiter().GetResult();
            var req = handler.Requests.Last();
            using var doc = JsonDocument.Parse(req.Body);
            var input = doc.RootElement.GetProperty("inputs")[0];
            bool shapeOk = input.GetProperty("shape").EnumerateArray().Select(x => x.GetInt32())
                .SequenceEqual(new[] { 1, 3, 16, 16 });
            int dataCount = input.GetProperty("data").GetArrayLength();
            Check("inference: KServe POSTs to /v2/models/{model}/infer with bearer",
                req.Method == "POST" && req.Url == "https://infer.example.com/v2/models/defect-cls/infer" &&
                req.Header("Authorization") == "Bearer infer-token" &&
                (req.Header("Content-Type") ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase),
                req.Url);
            Check("inference: KServe request has named FP32 NCHW tensor",
                input.GetProperty("name").GetString() == "input" &&
                input.GetProperty("datatype").GetString() == "FP32" &&
                shapeOk && dataCount == 1 * 3 * 16 * 16,
                $"shapeOk={shapeOk} data={dataCount}");
            Check("inference: KServe parses top-1 label and confidence",
                res.Success && res.Label == "scratch" && res.ClassIndex == 1 &&
                Math.Abs(res.Confidence - 0.8) < 1e-6 && res.Outputs.Count == 3 &&
                res.Protocol == "kserve_v2", $"{res.Label}/{res.Confidence}");

            var errorFieldHandler = new FakeHttpHandler((_, _) => JsonResponse(200, "{\"error\":\"model not ready\"}"));
            using (var he = new HttpClient(errorFieldHandler))
            using (var c = new CloudVisionInferenceClient(new CloudInferenceOptions
            { Protocol = "kserve_v2", Endpoint = "http://infer.local", Model = "m" }, he))
            {
                var r = c.InferAsync(png).GetAwaiter().GetResult();
                Check("inference: KServe error field returned as failure",
                    !r.Success && (r.Error ?? "").Contains("model not ready"), r.Error ?? "");
            }

            var http503 = new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("overloaded")
            });
            using (var h5 = new HttpClient(http503))
            using (var c = new CloudVisionInferenceClient(new CloudInferenceOptions
            { Protocol = "kserve_v2", Endpoint = "http://infer.local", Model = "m" }, h5))
            {
                var r = c.InferAsync(png).GetAwaiter().GetResult();
                Check("inference: HTTP 503 returned as failure with status",
                    !r.Success && r.StatusCode == 503 && (r.Error ?? "").Contains("503"), r.Error ?? "");
            }

            var emptyHandler = new FakeHttpHandler((_, _) => JsonResponse(200, "{}"));
            using (var h0 = new HttpClient(emptyHandler))
            using (var c = new CloudVisionInferenceClient(new CloudInferenceOptions
            { Protocol = "kserve_v2", Endpoint = "http://infer.local", Model = "m" }, h0))
            {
                var r = c.InferAsync(Array.Empty<byte>()).GetAwaiter().GetResult();
                Check("inference: empty image returns failure without request",
                    !r.Success && emptyHandler.Requests.Count == 0, r.Error ?? "");
            }
        }

        private static void Inference_GenericJsonRoundTrip()
        {
            byte[] png = MakeTinyPng();
            var handler = new FakeHttpHandler((_, _) => JsonResponse(200,
                "{\"label\":\"crack\",\"confidence\":0.93}"));
            using var http = new HttpClient(handler);
            using var client = new CloudVisionInferenceClient(new CloudInferenceOptions
            {
                Protocol = "generic_json",
                Endpoint = "https://vision.example.com/predict",
                Model = "line-model",
                ApiToken = "api-1"
            }, http);
            var res = client.InferAsync(png).GetAwaiter().GetResult();
            var req = handler.Requests.Last();
            using var doc = JsonDocument.Parse(req.Body);
            var root = doc.RootElement;
            Check("inference: generic JSON posts model + base64 image",
                req.Method == "POST" && req.Url == "https://vision.example.com/predict" &&
                req.Header("Authorization") == "Bearer api-1" &&
                root.GetProperty("model").GetString() == "line-model" &&
                root.GetProperty("image_mime").GetString() == "image/png" &&
                Convert.FromBase64String(root.GetProperty("image_base64").GetString()!).SequenceEqual(png),
                req.Url);
            Check("inference: generic JSON parses label/confidence",
                res.Success && res.Label == "crack" && Math.Abs(res.Confidence - 0.93) < 1e-6 &&
                res.Protocol == "generic_json", $"{res.Label}/{res.Confidence}");

            var arraysHandler = new FakeHttpHandler((_, _) => JsonResponse(200, "{\"data\":[0.2,0.6]}"));
            using (var ha = new HttpClient(arraysHandler))
            using (var c = new CloudVisionInferenceClient(new CloudInferenceOptions
            {
                Protocol = "generic_json", Endpoint = "http://vision.local/predict", Labels = "good,bad"
            }, ha))
            {
                var r = c.InferAsync(png).GetAwaiter().GetResult();
                Check("inference: generic JSON array output maps labels",
                    r.Success && r.Label == "bad" && r.ClassIndex == 1 && Math.Abs(r.Confidence - 0.6) < 1e-6,
                    $"{r.Label}/{r.Confidence}");
            }
        }

        // ---- Helpers -------------------------------------------------------

        private static byte[] MakeTinyPng()
        {
            using var mat = new Mat(8, 8, MatType.CV_8UC3, new Scalar(40, 80, 120));
            Cv2.ImEncode(".png", mat, out byte[] bytes);
            return bytes;
        }

        private static HttpResponseMessage JsonResponse(int status, string json)
            => new((HttpStatusCode)status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

        private static Dictionary<string, string> ParseQuery(string url)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            int q = url.IndexOf('?');
            if (q < 0) return result;
            string query = url[(q + 1)..];
            int hash = query.IndexOf('#');
            if (hash >= 0) query = query[..hash];
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                result[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
            return result;
        }

        private sealed record CapturedRequest(string Method, string Url, Dictionary<string, string> Headers, byte[] Body)
        {
            public string? Header(string name)
                => Headers.TryGetValue(name, out string? value) ? value : null;
        }

        private sealed class FakeHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, byte[], HttpResponseMessage> _responder;
            public List<CapturedRequest> Requests { get; } = new();

            public FakeHttpHandler(Func<HttpRequestMessage, byte[], HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                byte[] body = request.Content == null
                    ? Array.Empty<byte>()
                    : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var h in request.Headers)
                    headers[h.Key] = string.Join(",", h.Value);
                if (request.Content != null)
                {
                    foreach (var h in request.Content.Headers)
                        headers[h.Key] = string.Join(",", h.Value);
                }
                Requests.Add(new CapturedRequest(
                    request.Method.Method, request.RequestUri?.ToString() ?? "", headers, body));
                return _responder(request, body);
            }
        }
    }
}
