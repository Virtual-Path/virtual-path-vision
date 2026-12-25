using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace VirtualPathVision.Feasibility;

/// <summary>One planned synthetic sample: label, optional defect type and nominal physical size.</summary>
public sealed record SyntheticSamplePlan(
    int Index,
    bool IsDefect,
    string Label,
    string DefectType,
    double? SizeMm,
    int Seed);

/// <summary>
/// Deterministic generator of labelled feasibility samples (640×480 grayscale, millimetre-scaled
/// defects). Used when a feasibility request does not point at a dataset folder or a live camera.
/// A bright brushed workpiece sits on a dark background and each defect sample carries a dark
/// scratch, spot or stain drawn at the requested physical size via <c>pixelsPerMm</c>; clean
/// samples carry no defect. The same request (seed, sampleCount, defectSpec) always produces
/// pixel-identical images.
/// </summary>
public static class SyntheticFeasibilityGenerator
{
    public const int Width = 640;
    public const int Height = 480;

    public static readonly IReadOnlyList<string> DefaultDefectTypes = new[] { "scratch", "spot", "stain" };

    /// <summary>Builds the deterministic sample plan: ~25% clean, the rest spread over the defect types and size classes.</summary>
    public static IReadOnlyList<SyntheticSamplePlan> Plan(
        int sampleCount,
        IReadOnlyList<string>? defectTypes,
        int seed,
        double minSizeMm,
        double maxSizeMm)
    {
        if (sampleCount < 0) throw new ArgumentOutOfRangeException(nameof(sampleCount));
        if (minSizeMm <= 0 || double.IsNaN(minSizeMm) || double.IsInfinity(minSizeMm))
            throw new ArgumentOutOfRangeException(nameof(minSizeMm));
        if (maxSizeMm < minSizeMm || double.IsNaN(maxSizeMm) || double.IsInfinity(maxSizeMm))
            throw new ArgumentOutOfRangeException(nameof(maxSizeMm));

        if (sampleCount == 0) return Array.Empty<SyntheticSamplePlan>();

        var types = NormalizeTypes(defectTypes);
        var sizeClasses = BuildSizeClasses(minSizeMm, maxSizeMm);

        int cleanCount;
        if (sampleCount == 1) cleanCount = 1;
        else cleanCount = Math.Clamp((int)Math.Round(sampleCount * 0.25, MidpointRounding.AwayFromZero), 1, sampleCount - 1);
        int defectTotal = sampleCount - cleanCount;

        var counts = new int[types.Count];
        for (int i = 0; i < defectTotal; i++)
            counts[i % types.Count]++;

        // Defect queue: size class outer loop, type inner loop -> each type exercises every size class.
        var defects = new List<(string Type, double Size)>(defectTotal);
        int maxCount = counts.Length == 0 ? 0 : counts.Max();
        for (int j = 0; j < maxCount; j++)
        {
            for (int t = 0; t < types.Count; t++)
            {
                if (j < counts[t])
                    defects.Add((types[t], sizeClasses[j % sizeClasses.Count]));
            }
        }

        // Merge clean and defect samples evenly (Bresenham-style spacing of clean samples).
        var plans = new SyntheticSamplePlan[sampleCount];
        int defectIndex = 0, cleanIndex = 0;
        for (int i = 0; i < sampleCount; i++)
        {
            long cleanBefore = (long)i * cleanCount / sampleCount;
            long cleanAfter = (long)(i + 1) * cleanCount / sampleCount;
            bool takeClean = cleanIndex < cleanCount && cleanAfter > cleanBefore;
            int sampleSeed = unchecked(seed + i * 7919);
            if (takeClean)
            {
                plans[i] = new SyntheticSamplePlan(i, false, "good", "good", null, sampleSeed);
                cleanIndex++;
            }
            else
            {
                var (type, size) = defects[defectIndex++];
                plans[i] = new SyntheticSamplePlan(i, true, type, type, size, sampleSeed);
            }
        }

        return plans;
    }

    /// <summary>Renders one planned sample. The caller owns the returned 8-bit grayscale <see cref="Mat"/>.</summary>
    public static Mat Render(SyntheticSamplePlan sample, double pixelsPerMm = 20.0)
    {
        if (sample == null) throw new ArgumentNullException(nameof(sample));
        if (pixelsPerMm <= 0 || double.IsNaN(pixelsPerMm) || double.IsInfinity(pixelsPerMm))
            throw new ArgumentOutOfRangeException(nameof(pixelsPerMm));

        var rng = new Random(sample.Seed);
        var image = new Mat(Height, Width, MatType.CV_8UC1, Scalar.All(32));

        const int partW = 400, partH = 300;
        int partX = (Width - partW) / 2 + rng.Next(-10, 11);
        int partY = (Height - partH) / 2 + rng.Next(-8, 9);
        var part = new Rect(partX, partY, partW, partH);
        Cv2.Rectangle(image, part, Scalar.All(190), -1);

        if (sample.IsDefect && sample.SizeMm.HasValue)
        {
            double sizePx = Math.Max(1.0, sample.SizeMm.Value * pixelsPerMm);
            const int margin = 56;
            int innerX = partX + margin;
            int innerY = partY + margin;
            int innerW = partW - 2 * margin;
            int innerH = partH - 2 * margin;
            int centerX = innerX + rng.Next(0, Math.Max(1, innerW));
            int centerY = innerY + rng.Next(0, Math.Max(1, innerH));

            switch (ShapeOf(sample.DefectType))
            {
                case "scratch":
                    DrawScratch(image, rng, centerX, centerY, sizePx);
                    break;
                case "stain":
                    DrawStain(image, rng, centerX, centerY, sizePx);
                    break;
                default:
                    DrawSpot(image, rng, centerX, centerY, sizePx);
                    break;
            }
        }

        // Deterministic sensor noise (sigma 3.5 gray levels) keeps focus metrics in a realistic
        // range and exercises the detector's response smoothing on every sample.
        AddSensorNoise(image, sample.Seed, sigma: 3.5);
        return image;
    }

    private static void AddSensorNoise(Mat image, int seed, double sigma)
    {
        int count = image.Width * image.Height;
        var noise = new short[count];
        var rng = new Random(unchecked(seed * 31 + 17));
        for (int i = 0; i < count; i += 2)
        {
            double u1 = 1.0 - rng.NextDouble();
            double u2 = rng.NextDouble();
            double magnitude = sigma * Math.Sqrt(-2.0 * Math.Log(u1));
            noise[i] = (short)Math.Round(magnitude * Math.Cos(2.0 * Math.PI * u2));
            if (i + 1 < count)
                noise[i + 1] = (short)Math.Round(magnitude * Math.Sin(2.0 * Math.PI * u2));
        }

        using var noiseMat = new Mat(image.Height, image.Width, MatType.CV_16SC1);
        noiseMat.SetArray(noise);
        using var image16 = new Mat();
        image.ConvertTo(image16, MatType.CV_16SC1);
        Cv2.Add(image16, noiseMat, image16);
        image16.ConvertTo(image, MatType.CV_8UC1);
    }

    private static void DrawScratch(Mat image, Random rng, int cx, int cy, double lengthPx)
    {
        double length = Math.Clamp(lengthPx, 2.0, 80.0);
        double angle = 0.15 + rng.NextDouble() * (Math.PI - 0.30);
        int dx = (int)Math.Round(Math.Cos(angle) * length / 2.0);
        int dy = (int)Math.Round(Math.Sin(angle) * length / 2.0);
        if (Math.Abs(dy) < 1) dy = dy < 0 ? -1 : 1;
        int thickness = 3;
        Cv2.Line(image, new Point(cx - dx, cy - dy), new Point(cx + dx, cy + dy),
            Scalar.All(55), thickness, LineTypes.Link8);
    }

    private static void DrawSpot(Mat image, Random rng, int cx, int cy, double diameterPx)
    {
        int radius = Math.Max(1, (int)Math.Round(Math.Clamp(diameterPx, 2.0, 80.0) / 2.0));
        Cv2.Circle(image, new Point(cx, cy), radius, Scalar.All(55), -1, LineTypes.Link8);
    }

    private static void DrawStain(Mat image, Random rng, int cx, int cy, double diameterPx)
    {
        int rx = Math.Max(2, (int)Math.Round(Math.Clamp(diameterPx, 4.0, 80.0) / 2.0));
        int ry = Math.Max(2, (int)Math.Round(rx * 0.8));
        double angle = rng.NextDouble() * 180.0;
        Cv2.Ellipse(image, new Point(cx, cy), new Size(rx, ry), angle, 0, 360, Scalar.All(60), -1, LineTypes.Link8);

        int x0 = Math.Max(0, cx - rx - 6);
        int y0 = Math.Max(0, cy - ry - 6);
        int x1 = Math.Min(image.Width, cx + rx + 6);
        int y1 = Math.Min(image.Height, cy + ry + 6);
        int w = x1 - x0, h = y1 - y0;
        if (w > 3 && h > 3)
        {
            using var roi = new Mat(image, new Rect(x0, y0, w, h));
            using var blurred = new Mat();
            Cv2.GaussianBlur(roi, blurred, new Size(5, 5), 1.4);
            blurred.CopyTo(roi);
        }
    }

    private static string ShapeOf(string defectType)
    {
        string name = (defectType ?? string.Empty).ToLowerInvariant();
        if (name.Contains("scratch") || name.Contains("crack") || name.Contains("line")) return "scratch";
        if (name.Contains("stain") || name.Contains("smudge") || name.Contains("blob")) return "stain";
        return "spot";
    }

    private static List<string> NormalizeTypes(IReadOnlyList<string>? defectTypes)
    {
        var result = new List<string>();
        if (defectTypes != null)
        {
            foreach (string raw in defectTypes)
            {
                string name = (raw ?? string.Empty).Trim().ToLowerInvariant();
                if (name.Length == 0) continue;
                if (!result.Contains(name, StringComparer.OrdinalIgnoreCase)) result.Add(name);
            }
        }
        if (result.Count == 0) result.AddRange(DefaultDefectTypes);
        return result;
    }

    private static List<double> BuildSizeClasses(double minSizeMm, double maxSizeMm)
    {
        if (Math.Abs(maxSizeMm - minSizeMm) < 1e-9)
            return new List<double> { Math.Round(minSizeMm, 4) };
        return new List<double>
        {
            Math.Round(minSizeMm, 4),
            Math.Round((minSizeMm + maxSizeMm) / 2.0, 4),
            Math.Round(maxSizeMm, 4)
        };
    }
}
