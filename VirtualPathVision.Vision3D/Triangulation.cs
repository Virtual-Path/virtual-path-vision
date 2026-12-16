using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class Triangulation
{
    private readonly record struct P2(double X, double Y);

    private readonly record struct Tri(int A, int B, int C);

    public static TriangleMesh FromDepthFrame(DepthFrame depth, CameraIntrinsics camera,
        float depthScale = 1f, int step = 1, float maxEdgeLength = float.PositiveInfinity)
    {
        if (depth == null) throw new ArgumentNullException(nameof(depth));
        if (step < 1) step = 1;
        int sw = (depth.Width + step - 1) / step;
        int sh = (depth.Height + step - 1) / step;
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        var map = new int[sw * sh];
        for (int i = 0; i < map.Length; i++) map[i] = -1;
        for (int gy = 0; gy < sh; gy++)
        {
            int y = Math.Min(depth.Height - 1, gy * step);
            for (int gx = 0; gx < sw; gx++)
            {
                int x = Math.Min(depth.Width - 1, gx * step);
                float z = depth.Depth[y * depth.Width + x] * depthScale;
                if (z <= 0f || float.IsNaN(z) || float.IsInfinity(z)) continue;
                map[gy * sw + gx] = vertices.Count;
                vertices.Add(camera.Unproject(x, y, z));
            }
        }
        for (int gy = 0; gy < sh - 1; gy++)
        {
            for (int gx = 0; gx < sw - 1; gx++)
            {
                int a = map[gy * sw + gx];
                int b = map[gy * sw + gx + 1];
                int c = map[(gy + 1) * sw + gx];
                int d = map[(gy + 1) * sw + gx + 1];
                if (a >= 0 && b >= 0 && c >= 0) AddIfValid(vertices, indices, a, b, c, maxEdgeLength);
                if (b >= 0 && c >= 0 && d >= 0) AddIfValid(vertices, indices, b, d, c, maxEdgeLength);
            }
        }
        return new TriangleMesh(vertices, indices);
    }

    private static void AddIfValid(List<Vector3> vertices, List<int> indices, int a, int b, int c, float maxEdge)
    {
        if (float.IsFinite(maxEdge))
        {
            if (Vector3.Distance(vertices[a], vertices[b]) > maxEdge) return;
            if (Vector3.Distance(vertices[b], vertices[c]) > maxEdge) return;
            if (Vector3.Distance(vertices[c], vertices[a]) > maxEdge) return;
        }
        indices.Add(a); indices.Add(b); indices.Add(c);
    }

    /// <summary>Delaunay triangulation by projecting the point cloud onto its best-fit plane.</summary>
    public static TriangleMesh TriangulateDelaunay(PointCloud3D cloud, float maxEdgeLength = float.PositiveInfinity)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        var resultVertices = new List<Vector3>(cloud.Points);
        var resultIndices = new List<int>();
        if (cloud.Count < 3) return new TriangleMesh(resultVertices, resultIndices);

        var centroid = cloud.GetCentroid();
        var cov = LinearAlgebra.Covariance(cloud.Points, centroid);
        LinearAlgebra.JacobiEigen(cov, out var values, out var vectors);
        var order = LinearAlgebra.ArgsortAscending(values);
        int iu = order[2], iv = order[1];
        var u = new Vector3((float)vectors[0, iu], (float)vectors[1, iu], (float)vectors[2, iu]);
        var v = new Vector3((float)vectors[0, iv], (float)vectors[1, iv], (float)vectors[2, iv]);
        if (u.LengthSquared() < 1e-12f) u = Vector3.UnitX;
        if (v.LengthSquared() < 1e-12f) v = Vector3.UnitY;
        u = Vector3.Normalize(u);
        v = Vector3.Normalize(v);

        var work = new List<P2>();
        var sourceIndex = new List<int>();
        var seen = new HashSet<(long, long)>();
        for (int i = 0; i < cloud.Count; i++)
        {
            var p = cloud.Points[i] - centroid;
            double x = Vector3.Dot(p, u);
            double y = Vector3.Dot(p, v);
            long kx = (long)Math.Round(x * 1000.0);
            long ky = (long)Math.Round(y * 1000.0);
            if (!seen.Add((kx, ky))) continue;
            work.Add(new P2(x, y));
            sourceIndex.Add(i);
        }
        int m = work.Count;
        if (m < 3) return new TriangleMesh(resultVertices, resultIndices);

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (int i = 0; i < m; i++)
        {
            var p = work[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        double delta = Math.Max(maxX - minX, maxY - minY);
        if (delta <= 1e-9) return new TriangleMesh(resultVertices, resultIndices);
        double midX = (minX + maxX) * 0.5;
        double midY = (minY + maxY) * 0.5;
        double s = delta * 20.0 + 1.0;
        work.Add(new P2(midX - 2.0 * s, midY - s));
        work.Add(new P2(midX + 2.0 * s, midY - s));
        work.Add(new P2(midX, midY + 2.0 * s));

        var triangles = new List<Tri>();
        if (MakeCCW(work, m, m + 1, m + 2, out var super)) triangles.Add(super);

        for (int i = 0; i < m; i++)
        {
            var p = work[i];
            var bad = new List<Tri>();
            foreach (var t in triangles)
                if (InCircle(work[t.A], work[t.B], work[t.C], p)) bad.Add(t);
            if (bad.Count == 0) continue;

            var badSet = new HashSet<Tri>(bad);
            var edges = new Dictionary<(int, int), (int Start, int End)>();
            foreach (var t in bad)
            {
                AddEdge(edges, t.A, t.B);
                AddEdge(edges, t.B, t.C);
                AddEdge(edges, t.C, t.A);
            }
            triangles.RemoveAll(t => badSet.Contains(t));
            foreach (var edge in edges.Values)
            {
                if (MakeCCW(work, edge.Start, edge.End, i, out var nt)) triangles.Add(nt);
            }
        }

        var seenTriangles = new HashSet<(int, int, int)>();
        foreach (var t in triangles)
        {
            if (t.A >= m || t.B >= m || t.C >= m) continue;
            int a = sourceIndex[t.A];
            int b = sourceIndex[t.B];
            int c = sourceIndex[t.C];
            if (float.IsFinite(maxEdgeLength))
            {
                if (Vector3.Distance(resultVertices[a], resultVertices[b]) > maxEdgeLength) continue;
                if (Vector3.Distance(resultVertices[b], resultVertices[c]) > maxEdgeLength) continue;
                if (Vector3.Distance(resultVertices[c], resultVertices[a]) > maxEdgeLength) continue;
            }
            var key = (Math.Min(a, Math.Min(b, c)), a + b + c - Math.Min(a, Math.Min(b, c)) - Math.Max(a, Math.Max(b, c)), Math.Max(a, Math.Max(b, c)));
            if (!seenTriangles.Add(key)) continue;
            resultIndices.Add(a); resultIndices.Add(b); resultIndices.Add(c);
        }
        return new TriangleMesh(resultVertices, resultIndices);
    }

    private static void AddEdge(Dictionary<(int, int), (int Start, int End)> edges, int a, int b)
    {
        var key = (Math.Min(a, b), Math.Max(a, b));
        if (!edges.Remove(key)) edges[key] = (a, b);
    }

    private static bool MakeCCW(IReadOnlyList<P2> points, int a, int b, int c, out Tri tri)
    {
        var pa = points[a];
        var pb = points[b];
        var pc = points[c];
        double cross = (pb.X - pa.X) * (pc.Y - pa.Y) - (pb.Y - pa.Y) * (pc.X - pa.X);
        if (Math.Abs(cross) < 1e-12) { tri = default; return false; }
        if (cross < 0) { (b, c) = (c, b); }
        tri = new Tri(a, b, c);
        return true;
    }

    private static bool InCircle(P2 a, P2 b, P2 c, P2 p)
    {
        double ax = a.X - p.X, ay = a.Y - p.Y;
        double bx = b.X - p.X, by = b.Y - p.Y;
        double cx = c.X - p.X, cy = c.Y - p.Y;
        double det = (ax * ax + ay * ay) * (bx * cy - by * cx)
                   - (bx * bx + by * by) * (ax * cy - ay * cx)
                   + (cx * cx + cy * cy) * (ax * by - ay * bx);
        return det > -1e-9;
    }
}
