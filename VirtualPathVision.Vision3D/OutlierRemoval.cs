using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class OutlierRemoval
{
    /// <summary>Remove points whose mean distance to k neighbours exceeds mean + multiplier * stddev.</summary>
    public static PointCloud3D Statistical(PointCloud3D cloud, int k = 20, float stdDevMultiplier = 1.0f)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (k < 1) k = 1;
        if (cloud.Count <= k) return cloud.Clone();

        var tree = new KdTree3D(cloud.Points);
        var means = new double[cloud.Count];
        double sum = 0.0;
        for (int i = 0; i < cloud.Count; i++)
        {
            var neighbours = tree.KNearest(cloud.Points[i], k + 1, i);
            double total = 0.0;
            int used = 0;
            foreach (var n in neighbours)
            {
                if (n.Index == i) continue;
                total += Math.Sqrt(n.DistanceSquared);
                used++;
                if (used >= k) break;
            }
            double mean = used > 0 ? total / used : 0.0;
            means[i] = mean;
            sum += mean;
        }

        double avg = sum / cloud.Count;
        double variance = 0.0;
        for (int i = 0; i < cloud.Count; i++)
        {
            double d = means[i] - avg;
            variance += d * d;
        }
        double std = Math.Sqrt(variance / cloud.Count);
        double limit = avg + stdDevMultiplier * Math.Max(std, 1e-9);

        var indices = new List<int>(cloud.Count);
        for (int i = 0; i < cloud.Count; i++)
            if (means[i] <= limit) indices.Add(i);
        return cloud.Subset(indices);
    }

    /// <summary>Remove points with fewer than minNeighbours other points inside radius.</summary>
    public static PointCloud3D Radius(PointCloud3D cloud, float radius, int minNeighbours = 3)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (radius <= 0f) throw new ArgumentOutOfRangeException(nameof(radius));
        if (minNeighbours < 0) minNeighbours = 0;

        var tree = new KdTree3D(cloud.Points);
        var indices = new List<int>(cloud.Count);
        var hits = new List<int>();
        for (int i = 0; i < cloud.Count; i++)
        {
            tree.RadiusSearch(cloud.Points[i], radius, hits);
            int count = 0;
            foreach (int idx in hits) if (idx != i) count++;
            if (count >= minNeighbours) indices.Add(i);
        }
        return cloud.Subset(indices);
    }
}
