using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class PointCloudNormals
{
    public static Vector3[] Estimate(IReadOnlyList<Vector3> points, KdTree3D tree, int k = 10)
    {
        if (points == null) throw new ArgumentNullException(nameof(points));
        if (tree == null) throw new ArgumentNullException(nameof(tree));
        if (k < 3) k = 3;
        var normals = new Vector3[points.Count];
        var neighbours = new List<Vector3>(k + 1);
        for (int i = 0; i < points.Count; i++)
        {
            var nearest = tree.KNearest(points[i], k, i);
            neighbours.Clear();
            foreach (var n in nearest) neighbours.Add(points[n.Index]);
            if (neighbours.Count < 3) { normals[i] = Vector3.UnitZ; continue; }
            double cx = 0, cy = 0, cz = 0;
            foreach (var p in neighbours) { cx += p.X; cy += p.Y; cz += p.Z; }
            cx /= neighbours.Count; cy /= neighbours.Count; cz /= neighbours.Count;
            var centroid = new Vector3((float)cx, (float)cy, (float)cz);
            var cov = LinearAlgebra.Covariance(neighbours, centroid);
            LinearAlgebra.JacobiEigen(cov, out var values, out var vectors);
            int min = 0;
            for (int j = 1; j < 3; j++) if (values[j] < values[min]) min = j;
            var nrm = new Vector3((float)vectors[0, min], (float)vectors[1, min], (float)vectors[2, min]);
            normals[i] = nrm.LengthSquared() > 1e-12f ? Vector3.Normalize(nrm) : Vector3.UnitZ;
        }
        return normals;
    }

    public static PointCloud3D AttachNormals(PointCloud3D cloud, int k = 10)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        var clone = cloud.Clone();
        if (clone.Count == 0) { clone.Normals = new List<Vector3>(); return clone; }
        var tree = new KdTree3D(clone.Points);
        var normals = Estimate(clone.Points, tree, k);
        clone.Normals = new List<Vector3>(normals);
        return clone;
    }
}
