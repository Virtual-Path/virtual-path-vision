using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public readonly record struct CameraIntrinsics(float Fx, float Fy, float Cx, float Cy)
{
    public Vector3 Unproject(float u, float v, float z)
        => new((u - Cx) * z / Fx, (v - Cy) * z / Fy, z);

    public (float U, float V) Project(Vector3 p)
    {
        if (MathF.Abs(p.Z) < 1e-8f) return (0f, 0f);
        return (Fx * p.X / p.Z + Cx, Fy * p.Y / p.Z + Cy);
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
