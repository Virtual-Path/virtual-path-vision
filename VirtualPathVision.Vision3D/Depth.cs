using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public readonly record struct CameraIntrinsics(float Fx, float Fy, float Cx, float Cy,
    float K1 = 0f, float K2 = 0f, float P1 = 0f, float P2 = 0f)
{
    public bool HasDistortion => K1 != 0f || K2 != 0f || P1 != 0f || P2 != 0f;

    private (double X, double Y) UndistortNormalized(double xd, double yd)
    {
        if (!HasDistortion) return (xd, yd);
        double x = xd, y = yd;
        for (int i = 0; i < 12; i++)
        {
            double r2 = x * x + y * y;
            double radial = 1.0 + K1 * r2 + K2 * r2 * r2;
            if (Math.Abs(radial) < 1e-9) radial = 1e-9;
            double dx = 2.0 * P1 * x * y + P2 * (r2 + 2.0 * x * x);
            double dy = P1 * (r2 + 2.0 * y * y) + 2.0 * P2 * x * y;
            double nx = (xd - dx) / radial;
            double ny = (yd - dy) / radial;
            if (Math.Abs(nx - x) < 1e-10 && Math.Abs(ny - y) < 1e-10) { x = nx; y = ny; break; }
            x = nx; y = ny;
        }
        return (x, y);
    }

    public Vector3 Unproject(float u, float v, float z)
    {
        double xd = (u - Cx) / Fx;
        double yd = (v - Cy) / Fy;
        var (x, y) = UndistortNormalized(xd, yd);
        return new Vector3((float)(x * z), (float)(y * z), z);
    }

    public (float U, float V) Project(Vector3 p)
    {
        if (MathF.Abs(p.Z) < 1e-8f) return (0f, 0f);
        double x = p.X / p.Z;
        double y = p.Y / p.Z;
        if (HasDistortion)
        {
            double r2 = x * x + y * y;
            double radial = 1.0 + K1 * r2 + K2 * r2 * r2;
            double xd = x * radial + 2.0 * P1 * x * y + P2 * (r2 + 2.0 * x * x);
            double yd = y * radial + P1 * (r2 + 2.0 * y * y) + 2.0 * P2 * x * y;
            x = xd; y = yd;
        }
        return ((float)(Fx * x + Cx), (float)(Fy * y + Cy));
    }
}

public sealed class ColorFrame
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Rgb { get; }

    public ColorFrame(int width, int height, byte[] rgb)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (rgb == null) throw new ArgumentNullException(nameof(rgb));
        if (rgb.Length != width * height * 3) throw new ArgumentException("RGB buffer length mismatch.");
        Width = width;
        Height = height;
        Rgb = rgb;
    }
}

/// <summary>Row-major depth image. Values are in millimetres; values &lt;= 0 are invalid.</summary>
public sealed class DepthFrame
{
    public int Width { get; }
    public int Height { get; }
    public float[] Depth { get; }

    public DepthFrame(int width, int height, float[] depth)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (depth == null) throw new ArgumentNullException(nameof(depth));
        if (depth.Length != width * height) throw new ArgumentException("Depth buffer length mismatch.");
        Width = width;
        Height = height;
        Depth = depth;
    }

    public float GetDepth(int x, int y) => Depth[y * Width + x];

    public override string ToString() => $"{Width}x{Height}";
}
