using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenCvSharp;

namespace VirtualPathVision.AI;

/// <summary>
/// Optional sidecar manifest for a YOLO ONNX model. Looks for
/// <c>&lt;model&gt;.json</c>, <c>&lt;model&gt;.manifest.json</c> or
/// <c>&lt;model without extension&gt;.json</c> next to the ONNX file.
/// Supported keys: <c>classNames</c> (array), <c>names</c> (index -&gt; label map),
/// <c>inputSize</c> or <c>inputWidth</c>/<c>inputHeight</c>,
/// <c>confidenceThreshold</c>, <c>nmsThreshold</c>.
/// </summary>
public sealed class YoloModelManifest
{
    public string[]? ClassNames { get; set; }
    public Dictionary<string, string>? Names { get; set; }
    public int? InputSize { get; set; }
    public int? InputWidth { get; set; }
    public int? InputHeight { get; set; }
    public float? ConfidenceThreshold { get; set; }
    public float? NmsThreshold { get; set; }

    public string[]? ResolveClassNames()
    {
        if (ClassNames is { Length: > 0 })
            return ClassNames.Select(c => c ?? "").ToArray();
        if (Names is { Count: > 0 })
        {
            var ordered = Names
                .Select(kv => (Ok: int.TryParse(kv.Key, out int i), Index: i, Label: kv.Value))
                .Where(x => x.Ok && x.Index >= 0)
                .OrderBy(x => x.Index)
                .ToList();
            if (ordered.Count > 0)
            {
                int max = ordered[^1].Index;
                var labels = new string[max + 1];
                for (int i = 0; i < labels.Length; i++) labels[i] = $"class_{i}";
                foreach (var item in ordered) labels[item.Index] = item.Label ?? $"class_{item.Index}";
                return labels;
            }
        }
        return null;
    }

    public Size? ResolveInputSize()
    {
        int w = InputWidth ?? InputSize ?? 0;
        int h = InputHeight ?? InputSize ?? 0;
        if (w <= 0 || h <= 0) return null;
        return new Size(Math.Clamp(w, 32, 4096), Math.Clamp(h, 32, 4096));
    }

    public static string? FindSidecar(string modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) return null;
        string[] candidates =
        {
            modelPath + ".json",
            Path.ChangeExtension(modelPath, ".manifest.json"),
            Path.ChangeExtension(modelPath, ".json")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Loads a manifest if a sidecar exists. Returns null when absent or invalid;
    /// <paramref name="error"/> is non-null only when a found sidecar is invalid.
    /// </summary>
    public static YoloModelManifest? TryLoad(string modelPath, out string? error)
    {
        error = null;
        string? sidecar = FindSidecar(modelPath);
        if (sidecar == null) return null;
        try
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };
            var manifest = JsonSerializer.Deserialize<YoloModelManifest>(
                File.ReadAllText(sidecar), options);
            if (manifest == null)
            {
                error = $"Model manifest is empty: {Path.GetFileName(sidecar)}";
                return null;
            }
            return manifest;
        }
        catch (Exception ex)
        {
            error = $"Invalid model manifest {Path.GetFileName(sidecar)}: {ex.Message}";
            return null;
        }
    }
}
