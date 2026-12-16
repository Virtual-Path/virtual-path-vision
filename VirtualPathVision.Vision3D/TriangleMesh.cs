using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public sealed class TriangleMesh
{
    public List<Vector3> Vertices { get; }
    public List<int> Indices { get; }

    public int TriangleCount => Indices.Count / 3;

    public TriangleMesh()
    {
        Vertices = new List<Vector3>();
        Indices = new List<int>();
    }

    public TriangleMesh(List<Vector3> vertices, List<int> indices)
    {
        Vertices = vertices ?? throw new ArgumentNullException(nameof(vertices));
        Indices = indices ?? throw new ArgumentNullException(nameof(indices));
    }

    public double SurfaceArea()
    {
        double area = 0.0;
        for (int i = 0; i + 2 < Indices.Count; i += 3)
        {
            var a = Vertices[Indices[i]];
            var b = Vertices[Indices[i + 1]];
            var c = Vertices[Indices[i + 2]];
            area += 0.5 * Vector3.Cross(b - a, c - a).Length();
        }
        return area;
    }

    public TriangleMesh Transform(Matrix4x4 matrix)
    {
        var vertices = new List<Vector3>(Vertices.Count);
        foreach (var v in Vertices) vertices.Add(Vector3.Transform(v, matrix));
        return new TriangleMesh(vertices, new List<int>(Indices));
    }
}
