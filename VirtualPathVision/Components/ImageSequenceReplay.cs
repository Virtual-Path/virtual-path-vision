using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VirtualPathVision.Components;

/// <summary>
/// Enumerates image-sequence replay folders in deterministic file-name order.
/// Supports the common still-image formats OpenCV can decode on Windows.
/// </summary>
public static class ImageSequenceReplay
{
    private static readonly string[] Extensions =
        { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".webp" };

    public static bool IsSupportedImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        return Extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<string> Enumerate(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return Array.Empty<string>();

        return Directory.EnumerateFiles(directory)
            .Where(IsSupportedImage)
            .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
