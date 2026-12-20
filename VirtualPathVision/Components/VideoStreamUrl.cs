using System;

namespace VirtualPathVision.Components;

/// <summary>
/// Builds a network stream URL for OpenCV from the Camera panel fields.
/// Accepts either host/port/path fields or a complete stream URL pasted into
/// the host or path box (for example <c>rtsp://user:pass@host/stream</c>).
/// </summary>
public static class VideoStreamUrl
{
    private static readonly string[] SupportedSchemes = { "http", "https", "rtsp", "rtsps", "rtmp", "rtmps" };

    public static bool TryGetFullUrl(string? value, out string fullUrl)
    {
        fullUrl = "";
        if (string.IsNullOrWhiteSpace(value)) return false;

        string trimmed = value.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)) return false;
        if (string.IsNullOrWhiteSpace(uri.Host)) return false;

        string scheme = uri.Scheme.ToLowerInvariant();
        if (Array.IndexOf(SupportedSchemes, scheme) < 0) return false;
        fullUrl = trimmed;
        return true;
    }

    public static string Build(string? scheme, string? hostOrIp, string? port, string? path)
    {
        if (TryGetFullUrl(hostOrIp, out string full)) return full;
        if (TryGetFullUrl(path, out full)) return full;

        string proto = string.IsNullOrWhiteSpace(scheme)
            ? "http"
            : scheme.Trim().TrimEnd(':', '/').ToLowerInvariant();
        if (Array.IndexOf(SupportedSchemes, proto) < 0) proto = "http";

        string host = (hostOrIp ?? "").Trim().Trim('/');
        if (host.Length == 0) return "";

        // If the host field contains an explicit host:port already, do not append a second port.
        string portPart = "";
        if (!string.IsNullOrWhiteSpace(port) && !host.Contains(':', StringComparison.Ordinal))
            portPart = ":" + port.Trim();

        string p = (path ?? "").Trim();
        if (p.Length == 0) p = "/";
        if (!p.StartsWith('/')) p = "/" + p;

        return $"{proto}://{host}{portPart}{p}";
    }
}
