using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class Clustering
{
    /// <summary>
    /// Euclidean connected-components clustering: points within eps of each other belong
    /// to the same cluster. Clusters smaller than minPoints are discarded.
    /// </summary>
    public static List<PointCloud3D> Euclidean(PointCloud3D cloud, float eps, int minPoints = 1)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (eps <= 0f) throw new ArgumentOutOfRangeException(nameof(eps));
        var clusters = new List<PointCloud3D>();
        int n = cloud.Count;
        if (n == 0) return clusters;

        float cellSize = eps;
        var grid = new Dictionary<(long, long, long), List<int>>();
        for (int i = 0; i < n; i++)
        {
            var p = cloud.Points[i];
            var key = ((long)MathF.Floor(p.X / cellSize),
                       (long)MathF.Floor(p.Y / cellSize),
                       (long)MathF.Floor(p.Z / cellSize));
            if (!grid.TryGetValue(key, out var list))
            {
                list = new List<int>();
                grid[key] = list;
            }
            list.Add(i);
        }

        var visited = new bool[n];
        var queue = new Queue<int>();
        float epsSq = eps * eps;
        for (int start = 0; start < n; start++)
        {
            if (visited[start]) continue;
            visited[start] = true;
            queue.Enqueue(start);
            var members = new List<int>();
            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                members.Add(current);
                var p = cloud.Points[current];
                long cx = (long)MathF.Floor(p.X / cellSize);
                long cy = (long)MathF.Floor(p.Y / cellSize);
                long cz = (long)MathF.Floor(p.Z / cellSize);
                for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                for (long dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var cell)) continue;
                    foreach (int j in cell)
                    {
                        if (visited[j]) continue;
                        var q = cloud.Points[j];
                        float ddx = q.X - p.X, ddy = q.Y - p.Y, ddz = q.Z - p.Z;
                        if (ddx * ddx + ddy * ddy + ddz * ddz <= epsSq)
                        {
                            visited[j] = true;
                            queue.Enqueue(j);
                        }
                    }
                }
            }
            if (members.Count >= minPoints)
                clusters.Add(cloud.Subset(members));
        }

        clusters.Sort((a, b) => b.Count.CompareTo(a.Count));
        return clusters;
    }
}
