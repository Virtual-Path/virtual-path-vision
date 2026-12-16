using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class PointCloudSegmentation
{
    public static PointCloud3D CropBox(PointCloud3D cloud, Vector3 min, Vector3 max)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        var idx = new List<int>();
        for (int i = 0; i < cloud.Count; i++)
        {
            var p = cloud.Points[i];
            if (p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y && p.Z >= min.Z && p.Z <= max.Z)
                idx.Add(i);
        }
        return cloud.Subset(idx);
    }

    /// <summary>Crop a box defined in a local ROI pose; returns points in original coordinates.</summary>
    public static PointCloud3D CropBoxByPose(PointCloud3D cloud, Matrix4x4 roiPose, Vector3 min, Vector3 max)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        var inverse = Rigid3D.Invert(roiPose);
        var idx = new List<int>();
        for (int i = 0; i < cloud.Count; i++)
        {
            var local = Vector3.Transform(cloud.Points[i], inverse);
            if (local.X >= min.X && local.X <= max.X && local.Y >= min.Y && local.Y <= max.Y && local.Z >= min.Z && local.Z <= max.Z)
                idx.Add(i);
        }
        return cloud.Subset(idx);
    }

    public static PointCloud3D CropSphere(PointCloud3D cloud, Vector3 center, float radius)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (radius <= 0f) throw new ArgumentOutOfRangeException(nameof(radius));
        float rSq = radius * radius;
        var idx = new List<int>();
        for (int i = 0; i < cloud.Count; i++)
            if (Vector3.DistanceSquared(cloud.Points[i], center) <= rSq) idx.Add(i);
        return cloud.Subset(idx);
    }

    public static PointCloud3D CropDepthRange(PointCloud3D cloud, float minZ, float maxZ)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        var idx = new List<int>();
        for (int i = 0; i < cloud.Count; i++)
        {
            float z = cloud.Points[i].Z;
            if (z >= minZ && z <= maxZ) idx.Add(i);
        }
        return cloud.Subset(idx);
    }

    public static bool[] MaskByDepthRange(DepthFrame depth, float minZ, float maxZ)
    {
        var mask = new bool[depth.Width * depth.Height];
        for (int i = 0; i < depth.Depth.Length; i++)
        {
            float z = depth.Depth[i];
            mask[i] = z > 0f && z >= minZ && z <= maxZ;
        }
        return mask;
    }

    public static PointCloud3D RemovePlaneInliers(PointCloud3D cloud, PlaneFitResult fit, float threshold)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (fit == null) throw new ArgumentNullException(nameof(fit));
        var inlierSet = new HashSet<int>(fit.InlierIndices);
        var idx = new List<int>();
        for (int i = 0; i < cloud.Count; i++)
            if (!inlierSet.Contains(i) && fit.Plane.Distance(cloud.Points[i]) > threshold) idx.Add(i);
        return cloud.Subset(idx);
    }
}
