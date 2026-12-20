using System;
using System.Collections.Generic;
using System.Linq;

namespace VirtualPathVision.Cloud;

/// <summary>
/// Describes one object-storage provider option shown in the UI / accepted by
/// <see cref="CloudStorageOptions.Provider"/>. Most providers are S3-compatible;
/// Azure Blob uses a container SAS URL.
/// </summary>
public sealed record CloudStorageProviderPreset(
    string Id,
    string DisplayName,
    string EndpointTemplate,
    string DefaultRegion,
    bool ForcePathStyle,
    string Notes)
{
    public override string ToString() => DisplayName;
}

/// <summary>Catalog of built-in international and Chinese cloud object-storage providers.</summary>
public static class CloudStorageCatalog
{
    public const string AwsS3 = "aws-s3";
    public const string AliyunOss = "aliyun-oss";
    public const string TencentCos = "tencent-cos";
    public const string HuaweiObs = "huawei-obs";
    public const string CloudflareR2 = "cloudflare-r2";
    public const string BackblazeB2 = "backblaze-b2";
    public const string DigitalOceanSpaces = "digitalocean-spaces";
    public const string Wasabi = "wasabi";
    public const string GoogleGcs = "google-gcs";
    public const string Minio = "minio";
    public const string CustomS3 = "custom-s3";
    public const string AzureBlobSas = "azure-blob-sas";

    public static IReadOnlyList<CloudStorageProviderPreset> All { get; } = new[]
    {
        new CloudStorageProviderPreset(AwsS3, "Amazon S3 (AWS)", "", "us-east-1", false,
            "AWS Signature V4 via the SDK default credential chain (env / profile / SSO / instance role) or the optional keys above."),
        new CloudStorageProviderPreset(AliyunOss, "阿里云 OSS (S3 API)", "https://oss-{region}.aliyuncs.com", "cn-hangzhou", false,
            "Alibaba Cloud OSS S3-compatible endpoint. Region example: cn-hangzhou, cn-shanghai, cn-beijing."),
        new CloudStorageProviderPreset(TencentCos, "腾讯云 COS (S3 API)", "https://cos.{region}.myqcloud.com", "ap-guangzhou", false,
            "Tencent Cloud COS S3-compatible endpoint. Use the full bucket name including APPID (name-1250000000)."),
        new CloudStorageProviderPreset(HuaweiObs, "华为云 OBS (S3 API)", "https://obs.{region}.myhuaweicloud.com", "cn-north-4", false,
            "Huawei Cloud OBS S3-compatible endpoint. Region example: cn-north-4, cn-east-3."),
        new CloudStorageProviderPreset(CloudflareR2, "Cloudflare R2 (S3 API)", "https://<account-id>.r2.cloudflarestorage.com", "auto", true,
            "Replace <account-id> in the endpoint; signing region is auto; path-style is enabled."),
        new CloudStorageProviderPreset(BackblazeB2, "Backblaze B2 (S3 API)", "https://s3.{region}.backblazeb2.com", "us-west-004", false,
            "B2 S3-compatible endpoint; region is the B2 region such as us-west-004."),
        new CloudStorageProviderPreset(DigitalOceanSpaces, "DigitalOcean Spaces (S3 API)", "https://{region}.digitaloceanspaces.com", "nyc3", false,
            "Spaces S3-compatible endpoint; region example: nyc3, sgp1, fra1."),
        new CloudStorageProviderPreset(Wasabi, "Wasabi (S3 API)", "https://s3.{region}.wasabisys.com", "us-east-1", false,
            "Wasabi S3-compatible endpoint."),
        new CloudStorageProviderPreset(GoogleGcs, "Google Cloud Storage (S3 HMAC)", "https://storage.googleapis.com", "auto", true,
            "GCS XML API with an HMAC key pair; enter the HMAC access ID/secret above."),
        new CloudStorageProviderPreset(Minio, "MinIO / 自建 S3", "http://127.0.0.1:9000", "us-east-1", true,
            "Self-hosted MinIO or another S3-compatible gateway; edit endpoint, bucket, access key and secret key."),
        new CloudStorageProviderPreset(CustomS3, "Custom S3-compatible", "", "us-east-1", true,
            "Any S3-compatible endpoint (Ceph RGW, local gateway, private cloud); path-style enabled by default."),
        new CloudStorageProviderPreset(AzureBlobSas, "Azure Blob (Container SAS)", "https://<account>.blob.core.windows.net/<container>?<SAS>", "", false,
            "Paste a container SAS URL in Endpoint. Uploads use PUT with x-ms-blob-type: BlockBlob; Bucket field is ignored.")
    };

    public static CloudStorageProviderPreset Get(string? id)
    {
        string key = string.IsNullOrWhiteSpace(id) ? AwsS3 : id.Trim();
        var preset = All.FirstOrDefault(p => string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
        return preset ?? throw new ArgumentException($"未知的云存储提供商: {id}", nameof(id));
    }

    /// <summary>Expands <c>{region}</c> in an endpoint template. Placeholders like &lt;account-id&gt; stay for the user to edit.</summary>
    public static string ResolveEndpoint(CloudStorageProviderPreset preset, string? region)
    {
        if (preset == null) throw new ArgumentNullException(nameof(preset));
        if (string.IsNullOrWhiteSpace(preset.EndpointTemplate)) return "";
        string effectiveRegion = string.IsNullOrWhiteSpace(region) ? preset.DefaultRegion : region.Trim();
        return preset.EndpointTemplate.Replace("{region}", effectiveRegion, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Configuration for one object-storage client (S3-compatible or Azure Blob SAS).</summary>
public sealed class CloudStorageOptions
{
    public string Provider { get; set; } = CloudStorageCatalog.AwsS3;
    public string Bucket { get; set; } = "";
    public string Region { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public bool ForcePathStyle { get; set; }
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string SessionToken { get; set; } = "";
    public string KeyPrefix { get; set; } = "";

    public bool IsAzureBlobSas =>
        string.Equals(Provider, CloudStorageCatalog.AzureBlobSas, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Creates the concrete storage client for the selected provider.</summary>
public static class CloudStorageFactory
{
    public static ICloudStorageService Create(CloudStorageOptions options)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        var preset = CloudStorageCatalog.Get(options.Provider);

        if (preset.Id == CloudStorageCatalog.AzureBlobSas)
        {
            if (string.IsNullOrWhiteSpace(options.Endpoint))
                throw new ArgumentException("Azure Blob 需要容器 SAS URL（Endpoint）", nameof(options));
            return new AzureBlobStorageService(options.Endpoint, options.KeyPrefix);
        }

        if (string.IsNullOrWhiteSpace(options.Bucket))
            throw new ArgumentException("Bucket / 容器名称不能为空", nameof(options));

        return new S3Service(options);
    }
}
