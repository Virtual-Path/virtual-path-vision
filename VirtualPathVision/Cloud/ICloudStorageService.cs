using OpenCvSharp;

namespace VirtualPathVision.Cloud;

/// <summary>
/// Provider-neutral object storage contract used by the Cloud panel and CLI:
/// evidence screenshots, recordings, JSON reports, presigned URLs, listing
/// and a connectivity/permission health check.
/// </summary>
public interface ICloudStorageService : System.IDisposable
{
    string ProviderName { get; }
    string BucketName { get; }

    event System.Action<string>? OnUploadSuccess;
    event System.Action<string, System.Exception>? OnUploadError;

    System.Threading.Tasks.Task<string> UploadDetectionScreenshotAsync(Mat frame, string mode);
    System.Threading.Tasks.Task<string> UploadRecordingAsync(string filePath);
    System.Threading.Tasks.Task<string> UploadReportAsync(string reportJson, string reportName);
    string GetPreSignedUrl(string objectKey);
    System.Threading.Tasks.Task<System.Collections.Generic.List<string>> ListObjectsAsync(string prefix);
    System.Threading.Tasks.Task<bool> HealthCheckAsync();
}
