using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class Downsampling
{
    /// <summary>Voxel-grid downsampling: replace all points in one voxel by their centroid.</summary>
    public static PointCloud3D VoxelGrid(PointCloud3D cloud, float voxelSize)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (voxelSize <= 0f) throw new ArgumentOutOfRangeException(nameof(voxelSize));
        var result = new PointCloud3D();
        if (cloud.Count == 0) return result;

        bool hasColors = cloud.Colors != null && cloud.Colors.Count == cloud.Count;
        if (hasColors) result.Colors = new List<Vector3>();
        var cells = new Dictionary<(long, long, long), Accumulator>();
        for (int i = 0; i < cloud.Count; i++)
        {
            var p = cloud.Points[i];
            var key = ((long)MathF.Floor(p.X / voxelSize),
                       (long)MathF.Floor(p.Y / voxelSize),
                       (long)MathF.Floor(p.Z / voxelSize));
            if (!cells.TryGetValue(key, out var acc))
            {
                acc = new Accumulator();
                cells[key] = acc;
            }
            acc.Point += p;
            if (hasColors) acc.Color += cloud.Colors![i];
            acc.Count++;
        }

        foreach (var acc in cells.Values)
        {
            float inv = 1f / acc.Count;
            result.Points.Add(acc.Point * inv);
            if (hasColors) result.Colors!.Add(acc.Color * inv);
        }
        return result;
    }

    private sealed class Accumulator
    {
        public Vector3 Point;
        public Vector3 Color;
        public int Count;
    }

    /// <summary>Keep every n-th point (deterministic uniform sampling).</summary>
    public static PointCloud3D Uniform(PointCloud3D cloud, int step = 2)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (step < 1) step = 1;
        var result = new PointCloud3D();
        for (int i = 0; i < cloud.Count; i += step)
            result.Points.Add(cloud.Points[i]);
        return result;
    }
}
