using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class DepthProcessing
{
    /// <summary>Convert a depth frame to a point cloud using pinhole intrinsics.</summary>
    public static PointCloud3D ToPointCloud(DepthFrame depth, CameraIntrinsics camera, float depthScale = 1f)
        => ToPointCloud(depth, camera, depthScale, null);

    public static PointCloud3D ToPointCloud(DepthFrame depth, CameraIntrinsics camera, float depthScale, ColorFrame? color)
    {
        var cloud = new PointCloud3D();
        if (color != null) cloud.Colors = new List<Vector3>();
        for (int y = 0; y < depth.Height; y++)
        {
            for (int x = 0; x < depth.Width; x++)
            {
                float z = depth.Depth[y * depth.Width + x] * depthScale;
                if (z <= 0f || float.IsNaN(z) || float.IsInfinity(z)) continue;
                var p = camera.Unproject(x, y, z);
                cloud.Points.Add(p);
                if (color != null)
                {
                    int cx = Math.Min(color.Width - 1, (int)((long)x * color.Width / depth.Width));
                    int cy = Math.Min(color.Height - 1, (int)((long)y * color.Height / depth.Height));
                    int ci = (cy * color.Width + cx) * 3;
                    cloud.Colors!.Add(new Vector3(color.Rgb[ci] / 255f, color.Rgb[ci + 1] / 255f, color.Rgb[ci + 2] / 255f));
                }
            }
        }
        return cloud;
    }

    /// <summary>Convert only pixels allowed by the mask.</summary>
    public static PointCloud3D ToPointCloud(DepthFrame depth, bool [] mask, CameraIntrinsics camera, float depthScale = 1f)
    {
        if (mask == null) throw new ArgumentNullException(nameof(mask));
        if (mask.Length != depth.Width * depth.Height) throw new ArgumentException("Mask length mismatch.");
        var cloud = new PointCloud3D();
        for (int y = 0; y < depth.Height; y++)
        {
            for (int x = 0; x < depth.Width; x++)
            {
                int idx = y * depth.Width + x;
                if (!mask[idx]) continue;
                float z = depth.Depth[idx] * depthScale;
                if (z <= 0f || float.IsNaN(z) || float.IsInfinity(z)) continue;
                cloud.Points.Add(camera.Unproject(x, y, z));
            }
        }
        return cloud;
    }

    /// <summary>Median filter on the depth image; invalid pixels are ignored and never invented.</summary>
    public static DepthFrame MedianFilter(DepthFrame source, int radius = 1)
    {
        int w = source.Width, h = source.Height;
        var output = new float[w * h];
        var window = new List<float>( (2 * radius + 1) * (2 * radius + 1) );
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float center = source.Depth[y * w + x];
                if (center <= 0f || float.IsNaN(center)) { output[y * w + x] = 0f; continue; }
                window.Clear();
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int yy = y + dy;
                    if (yy < 0 || yy >= h) continue;
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int xx = x + dx;
                        if (xx < 0 || xx >= w) continue;
                        float d = source.Depth[yy * w + xx];
                        if (d > 0f && !float.IsNaN(d)) window.Add(d);
                    }
                }
                if (window.Count == 0) { output[y * w + x] = 0f; continue; }
                window.Sort();
                output[y * w + x] = window[window.Count / 2];
            }
        }
        return new DepthFrame(w, h, output);
    }

    /// <summary>Edge-preserving bilateral filter on the depth image. Invalid pixels stay invalid.</summary>
    public static DepthFrame BilateralFilter(DepthFrame source, int radius = 2, float sigmaSpace = 2f, float sigmaDepth = 20f)
    {
        if (radius < 1) radius = 1;
        if (sigmaSpace <= 0f) sigmaSpace = 1f;
        if (sigmaDepth <= 0f) sigmaDepth = 10f;
        int w = source.Width, h = source.Height;
        var output = new float[w * h];
        double spaceDenom = 2.0 * sigmaSpace * sigmaSpace;
        double depthDenom = 2.0 * sigmaDepth * sigmaDepth;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float center = source.Depth[y * w + x];
                if (center <= 0f || float.IsNaN(center)) { output[y * w + x] = 0f; continue; }
                double sum = 0.0, weightSum = 0.0;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int yy = y + dy;
                    if (yy < 0 || yy >= h) continue;
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int xx = x + dx;
                        if (xx < 0 || xx >= w) continue;
                        float d = source.Depth[yy * w + xx];
                        if (d <= 0f || float.IsNaN(d)) continue;
                        double dr = d - center;
                        double spatial = (dx * dx + dy * dy) / spaceDenom;
                        double range = dr * dr / depthDenom;
                        double weight = Math.Exp(-spatial - range);
                        sum += weight * d;
                        weightSum += weight;
                    }
                }
                output[y * w + x] = weightSum > 0.0 ? (float)(sum / weightSum) : center;
            }
        }
        return new DepthFrame(w, h, output);
    }
}
