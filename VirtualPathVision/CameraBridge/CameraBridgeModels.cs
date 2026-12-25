using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using VirtualPathVision.Vision3D;

namespace VirtualPathVision.CameraBridge;

/// <summary>Camera pose reported by the Virtual-Path-Core camera bridge (<c>/cam1/intrinsics</c>).</summary>
public sealed record CameraBridgePose(
    double[] Position,
    double[] Front,
    double[] Right,
    double[] Up);

/// <summary>
/// Intrinsics document served at <c>GET /cam1/intrinsics</c> by Virtual-Path-Core's CameraBridge.
/// Matches the wire contract: <c>width, height, fx, fy, cx, cy, near, far, depthUnit, depthScale,
/// camera { position, front, right, up }</c>. The optional <c>model</c>, <c>focalLengthMm</c> and
/// <c>workingDistanceMm</c> fields are accepted when a bridge or fixture supplies them (the
/// feasibility report's <c>cameraSpec</c> can then be filled from live capture).
/// </summary>
public sealed class CameraBridgeIntrinsics
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public int Width { get; init; }
    public int Height { get; init; }
    public double Fx { get; init; }
    public double Fy { get; init; }
    public double Cx { get; init; }
    public double Cy { get; init; }
    public double Near { get; init; }
    public double Far { get; init; }
    public string DepthUnit { get; init; } = "mm";
    public double DepthScale { get; init; } = 1.0;
    public CameraBridgePose? Camera { get; init; }
    public string? Model { get; init; }
    public double? FocalLengthMm { get; init; }
    public double? WorkingDistanceMm { get; init; }

    /// <summary>Converts to the framework-free 3D vision pinhole intrinsics (no distortion).</summary>
    public CameraIntrinsics ToCameraIntrinsics()
        => new((float)Fx, (float)Fy, (float)Cx, (float)Cy);

    public string ToJson(bool indented = false)
        => JsonSerializer.Serialize(this, new JsonSerializerOptions(JsonOptions) { WriteIndented = indented });

    /// <summary>Parses and validates an intrinsics JSON document.</summary>
    /// <exception cref="CameraBridgeException">The payload is not a valid intrinsics document.</exception>
    public static CameraBridgeIntrinsics Parse(string json)
    {
        if (!TryParse(json, out var intrinsics, out string? error))
            throw new CameraBridgeException("Invalid CameraBridge intrinsics JSON: " + error, transient: false);
        return intrinsics!;
    }

    public static bool TryParse(string json, out CameraBridgeIntrinsics? intrinsics, out string? error)
    {
        intrinsics = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "empty payload";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "root must be an object";
                return false;
            }

            if (!TryGetNumber(root, "width", out double width) || width <= 0 || width != Math.Floor(width))
            {
                error = "width must be a positive integer";
                return false;
            }
            if (!TryGetNumber(root, "height", out double height) || height <= 0 || height != Math.Floor(height))
            {
                error = "height must be a positive integer";
                return false;
            }
            if (!TryGetNumber(root, "fx", out double fx) || fx <= 0)
            {
                error = "fx must be positive";
                return false;
            }
            if (!TryGetNumber(root, "fy", out double fy) || fy <= 0)
            {
                error = "fy must be positive";
                return false;
            }
            if (!TryGetNumber(root, "cx", out double cx))
            {
                error = "cx is required";
                return false;
            }
            if (!TryGetNumber(root, "cy", out double cy))
            {
                error = "cy is required";
                return false;
            }

            double near = TryGetNumber(root, "near", out double n) ? n : 0.0;
            double far = TryGetNumber(root, "far", out double f) ? f : 0.0;
            string depthUnit = TryGetString(root, "depthUnit", out string? unit) && !string.IsNullOrWhiteSpace(unit)
                ? unit!
                : "mm";
            if (!depthUnit.Equals("mm", StringComparison.OrdinalIgnoreCase))
            {
                error = $"unsupported depthUnit '{depthUnit}' (expected 'mm')";
                return false;
            }
            double depthScale = TryGetNumber(root, "depthScale", out double ds) ? ds : 1.0;
            if (depthScale <= 0)
            {
                error = "depthScale must be positive";
                return false;
            }

            CameraBridgePose? pose = null;
            if (root.TryGetProperty("camera", out var cam) && cam.ValueKind == JsonValueKind.Object)
            {
                double[]? position = ReadVector(cam, "position");
                double[]? front = ReadVector(cam, "front");
                double[]? right = ReadVector(cam, "right");
                double[]? up = ReadVector(cam, "up");
                if (position != null && front != null && right != null && up != null)
                    pose = new CameraBridgePose(position, front, right, up);
            }

            string? model = TryGetString(root, "model", out string? m) && !string.IsNullOrWhiteSpace(m) ? m : null;
            double? focalLength = TryGetNumber(root, "focalLengthMm", out double fl) && fl > 0 ? fl : null;
            double? workingDistance = TryGetNumber(root, "workingDistanceMm", out double wd) && wd > 0 ? wd : null;

            intrinsics = new CameraBridgeIntrinsics
            {
                Width = (int)width,
                Height = (int)height,
                Fx = fx,
                Fy = fy,
                Cx = cx,
                Cy = cy,
                Near = near,
                Far = far,
                DepthUnit = "mm",
                DepthScale = depthScale,
                Camera = pose,
                Model = model,
                FocalLengthMm = focalLength,
                WorkingDistanceMm = workingDistance
            };
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryGetNumber(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number)
            return false;
        return el.TryGetDouble(out value) && !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static bool TryGetString(JsonElement obj, string name, out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String)
            return false;
        value = el.GetString();
        return true;
    }

    private static double[]? ReadVector(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != 3)
            return null;
        var values = new double[3];
        for (int i = 0; i < 3; i++)
        {
            if (el[i].ValueKind != JsonValueKind.Number || !el[i].TryGetDouble(out values[i]))
                return null;
            if (double.IsNaN(values[i]) || double.IsInfinity(values[i]))
                return null;
        }
        return values;
    }

    public override string ToString()
        => string.Create(CultureInfo.InvariantCulture, $"{Width}x{Height} fx={Fx:F1} fy={Fy:F1} cx={Cx:F1} cy={Cy:F1}");
}
