using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class MeshProcessing
{
    public static TriangleMesh LaplacianSmooth(TriangleMesh mesh, int iterations = 2, float factor = 0.5f)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        if (iterations < 1) iterations = 1;
        factor = Math.Clamp(factor, 0f, 1f);
        var vertices = new List<Vector3>(mesh.Vertices);
        var neighbours = new HashSet<int>[vertices.Count];
        for (int i = 0; i < vertices.Count; i++) neighbours[i] = new HashSet<int>();
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            if ((uint)a >= (uint)vertices.Count || (uint)b >= (uint)vertices.Count || (uint)c >= (uint)vertices.Count) continue;
            neighbours[a].Add(b); neighbours[a].Add(c);
            neighbours[b].Add(a); neighbours[b].Add(c);
            neighbours[c].Add(a); neighbours[c].Add(b);
        }
        for (int it = 0; it < iterations; it++)
        {
            var next = new List<Vector3>(vertices.Count);
            for (int i = 0; i < vertices.Count; i++)
            {
                var set = neighbours[i];
                if (set.Count == 0) { next.Add(vertices[i]); continue; }
                Vector3 sum = Vector3.Zero;
                foreach (int j in set) sum += vertices[j];
                var avg = sum / set.Count;
                next.Add(vertices[i] + (avg - vertices[i]) * factor);
            }
            vertices = next;
        }
        return new TriangleMesh(vertices, new List<int>(mesh.Indices));
    }

    public static TriangleMesh FillBoundaryHoles(TriangleMesh mesh)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        var vertices = new List<Vector3>(mesh.Vertices);
        var indices = new List<int>(mesh.Indices);
        var directed = new HashSet<(int, int)>();
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            directed.Add((a, b)); directed.Add((b, c)); directed.Add((c, a));
        }
        var nextMap = new Dictionary<int, List<int>>();
        var boundaryEdges = new List<(int A, int B)>();
        foreach (var (a, b) in directed)
        {
            if (directed.Contains((b, a))) continue;
            boundaryEdges.Add((a, b));
            if (!nextMap.TryGetValue(a, out var list)) { list = new List<int>(); nextMap[a] = list; }
            list.Add(b);
        }
        var usedEdges = new HashSet<(int, int)>();
        foreach (var startEdge in boundaryEdges)
        {
            if (usedEdges.Contains(startEdge)) continue;
            var loop = new List<int>();
            int start = startEdge.A;
            int current = startEdge.A;
            int next = startEdge.B;
            int guard = 0;
            while (guard++ < directed.Count + 4)
            {
                loop.Add(current);
                usedEdges.Add((current, next));
                current = next;
                if (current == start) break;
                if (!nextMap.TryGetValue(current, out var choices)) break;
                int chosen = int.MinValue;
                foreach (int candidate in choices)
                {
                    if (!usedEdges.Contains((current, candidate))) { chosen = candidate; break; }
                }
                if (chosen == int.MinValue) break;
                next = chosen;
            }
            if (loop.Count < 3) continue;
            Vector3 centre = Vector3.Zero;
            foreach (int v in loop) centre += vertices[v];
            centre /= loop.Count;
            int centreIndex = vertices.Count;
            vertices.Add(centre);
            for (int i = 0; i < loop.Count; i++)
            {
                int a = loop[i];
                int b = loop[(i + 1) % loop.Count];
                indices.Add(b); indices.Add(a); indices.Add(centreIndex);
            }
        }
        return new TriangleMesh(vertices, indices);
    }

    public static Vector3[] ComputeVertexNormals(TriangleMesh mesh)
    {
        var normals = new Vector3[mesh.Vertices.Count];
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            if ((uint)a >= (uint)normals.Length || (uint)b >= (uint)normals.Length || (uint)c >= (uint)normals.Length) continue;
            var n = Vector3.Cross(mesh.Vertices[b] - mesh.Vertices[a], mesh.Vertices[c] - mesh.Vertices[a]);
            normals[a] += n; normals[b] += n; normals[c] += n;
        }
        for (int i = 0; i < normals.Length; i++)
            normals[i] = normals[i].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[i]) : Vector3.UnitZ;
        return normals;
    }
}
