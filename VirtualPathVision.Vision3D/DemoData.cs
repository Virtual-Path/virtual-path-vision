using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class DemoData
{
    public static (DepthFrame Depth, CameraIntrinsics Camera) CreateDemoScene(int width = 192, int height = 144)
    {
        if (width < 160 || height < 120) throw new ArgumentOutOfRangeException(nameof(width));
        var camera = new CameraIntrinsics(300f, 300f, width * 0.5f, height * 0.5f);
        var data = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float floor = 640f + (x - width * 0.5f) * 0.09f + (y - height * 0.5f) * 0.05f;
                float z = floor;
                if (x >= 30 && x < 70 && y >= 30 && y < 75) z -= 45f;
                else if ((x - 130) * (x - 130) + (y - 45) * (y - 45) <= 24 * 24) z -= 62f;
                else if (x >= 100 && x < 160 && y >= 95 && y < 112) z -= 30f;

                uint hash = (uint)(x * 73856093) ^ (uint)(y * 19349663);
                float noise = (hash % 1000) / 1000f - 0.5f;
                data[y * width + x] = z + noise * 1.2f;
            }
        }
        return (new DepthFrame(width, height, data), camera);
    }

    /// <summary>Asymmetric stepped block used by the surface-matching demo and tests.</summary>
    public static PointCloud3D CreateSteppedModel()
    {
        var points = new List<Vector3>();
        AddBoxShell(points, new Vector3(-40, -25, 0), new Vector3(40, 25, 12), 5f);
        AddBoxShell(points, new Vector3(-40, -25, 12), new Vector3(0, 25, 32), 5f);
        AddBoxShell(points, new Vector3(12, -10, 12), new Vector3(34, 10, 22), 5f);
        return new PointCloud3D(RemoveNearDuplicates(points, 0.1f));
    }

    private static List<Vector3> RemoveNearDuplicates(List<Vector3> points, float tolerance)
    {
        var seen = new HashSet<(long, long, long)>();
        var unique = new List<Vector3>(points.Count);
        float inv = 1f / Math.Max(tolerance, 1e-5f);
        foreach (var p in points)
        {
            var key = ((long)MathF.Round(p.X * inv), (long)MathF.Round(p.Y * inv), (long)MathF.Round(p.Z * inv));
            if (seen.Add(key)) unique.Add(p);
        }
        return unique;
    }

    private static void AddBoxShell(List<Vector3> points, Vector3 min, Vector3 max, float spacing)
    {
        float nx = Math.Max(1f, MathF.Round((max.X - min.X) / spacing));
        float ny = Math.Max(1f, MathF.Round((max.Y - min.Y) / spacing));
        float nz = Math.Max(1f, MathF.Round((max.Z - min.Z) / spacing));
        for (int i = 0; i <= (int)nx; i++)
        {
            float x = min.X + (max.X - min.X) * i / nx;
            for (int j = 0; j <= (int)ny; j++)
            {
                float y = min.Y + (max.Y - min.Y) * j / ny;
                points.Add(new Vector3(x, y, min.Z));
                points.Add(new Vector3(x, y, max.Z));
            }
        }
        for (int i = 0; i <= (int)nx; i++)
        {
            float x = min.X + (max.X - min.X) * i / nx;
            for (int k = 0; k <= (int)nz; k++)
            {
                float z = min.Z + (max.Z - min.Z) * k / nz;
                points.Add(new Vector3(x, min.Y, z));
                points.Add(new Vector3(x, max.Y, z)); // only if y range
            }
        }
        for (int j = 0; j <= (int)ny; j++)
        {
            float y = min.Y + (max.Y - min.Y) * j / ny;
            for (int k = 0; k <= (int)nz; k++)
            {
                float z = min.Z + (max.Z - min.Z) * k / nz;
                points.Add(new Vector3(min.X, y, z));
                points.Add(new Vector3(max.X, y, z));
            }
        }
    }
}
