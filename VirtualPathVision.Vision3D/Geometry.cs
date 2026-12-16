using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

/// <summary>Axis-aligned bounding box in 3D space.</summary>
public readonly record struct BoundingBox3D(Vector3 Min, Vector3 Max)
{
    public Vector3 Center => (Min + Max) * 0.5f;
    public Vector3 Size => Max - Min;
    public Vector3 Extent => Size * 0.5f;

    public bool Contains(Vector3 p)
    {
        return p.X >= Min.X && p.X <= Max.X
            && p.Y >= Min.Y && p.Y <= Max.Y
            && p.Z >= Min.Z && p.Z <= Max.Z;
    }

    public static BoundingBox3D FromPoints(IReadOnlyList<Vector3> points)
    {
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        bool any = false;
        foreach (var p in points)
        {
            any = true;
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
            if (p.Z > maxZ) maxZ = p.Z;
        }
        if (!any)
            return new BoundingBox3D(Vector3.Zero, Vector3.Zero);
        return new BoundingBox3D(new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ));
    }
}

/// <summary>
/// Helper functions for rigid 3D transforms stored as Matrix4x4.
/// System.Numerics uses row-vector convention: p' = p * M.
/// Compose(first, second) applies first and then second.
/// </summary>
public static class Rigid3D
{
    public const float DegToRad = MathF.PI / 180f;

    public static Matrix4x4 FromRotationTranslation(Quaternion rotation, Vector3 translation)
    {
        var m = Matrix4x4.CreateFromQuaternion(rotation);
        m.M41 = translation.X;
        m.M42 = translation.Y;
        m.M43 = translation.Z;
        m.M44 = 1f;
        return m;
    }

    public static Matrix4x4 FromTranslation(Vector3 translation)
        => Matrix4x4.CreateTranslation(translation);

    public static Matrix4x4 FromEulerDegrees(float rotX, float rotY, float rotZ, Vector3 translation)
    {
        var q = Quaternion.CreateFromYawPitchRoll(rotY * DegToRad, rotX * DegToRad, rotZ * DegToRad);
        return FromRotationTranslation(q, translation);
    }

    /// <summary>Build a pose whose local X/Y/Z axes and origin are given in world space.</summary>
    public static Matrix4x4 FromBasis(Vector3 xAxis, Vector3 yAxis, Vector3 zAxis, Vector3 origin)
    {
        var m = Matrix4x4.Identity;
        m.M11 = xAxis.X; m.M12 = yAxis.X; m.M13 = zAxis.X;
        m.M21 = xAxis.Y; m.M22 = yAxis.Y; m.M23 = zAxis.Y;
        m.M31 = xAxis.Z; m.M32 = yAxis.Z; m.M33 = zAxis.Z;
        m.M41 = origin.X; m.M42 = origin.Y; m.M43 = origin.Z; m.M44 = 1f;
        return m;
    }

    public static Matrix4x4 Compose(Matrix4x4 first, Matrix4x4 second)
        => Matrix4x4.Multiply(first, second);

    public static Vector3 Apply(Matrix4x4 matrix, Vector3 point)
        => Vector3.Transform(point, matrix);

    public static Vector3 ApplyNormal(Matrix4x4 matrix, Vector3 normal)
        => Vector3.TransformNormal(normal, matrix);

    public static Matrix4x4 Invert(Matrix4x4 matrix)
    {
        if (!Matrix4x4.Invert(matrix, out var inverse))
            throw new InvalidOperationException("Matrix is not invertible.");
        return inverse;
    }

    public static float RotationAngleDegrees(Matrix4x4 matrix)
    {
        float trace = matrix.M11 + matrix.M22 + matrix.M33;
        float c = Math.Clamp((trace - 1f) * 0.5f, -1f, 1f);
        return MathF.Acos(c) / DegToRad;
    }

    public static float TranslationDistance(Matrix4x4 a, Matrix4x4 b)
        => (new Vector3(a.M41, a.M42, a.M43) - new Vector3(b.M41, b.M42, b.M43)).Length();
}

/// <summary>Point cloud with optional per-point colours (RGB 0..1) and normals.</summary>
public sealed class PointCloud3D
{
    public List<Vector3> Points { get; }
    public List<Vector3>? Colors { get; set; }
    public List<Vector3>? Normals { get; set; }

    public int Count => Points.Count;

    public PointCloud3D()
    {
        Points = new List<Vector3>();
    }

    public PointCloud3D(IEnumerable<Vector3> points)
    {
        Points = points as List<Vector3> ?? new List<Vector3>(points);
    }

    public PointCloud3D(List<Vector3> points, List<Vector3>? colors = null, List<Vector3>? normals = null)
    {
        Points = points ?? throw new ArgumentNullException(nameof(points));
        Colors = colors;
        Normals = normals;
    }

    public void Add(Vector3 point) => Points.Add(point);

    public PointCloud3D Clone()
    {
        var clone = new PointCloud3D(new List<Vector3>(Points));
        if (Colors != null) clone.Colors = new List<Vector3>(Colors);
        if (Normals != null) clone.Normals = new List<Vector3>(Normals);
        return clone;
    }

    public PointCloud3D Transform(Matrix4x4 matrix)
    {
        var result = new PointCloud3D(new List<Vector3>(Points.Count));
        foreach (var p in Points)
            result.Points.Add(Vector3.Transform(p, matrix));
        if (Colors != null) result.Colors = new List<Vector3>(Colors);
        if (Normals != null)
        {
            var normals = new List<Vector3>(Normals.Count);
            foreach (var n in Normals)
                normals.Add(Vector3.Normalize(Vector3.TransformNormal(n, matrix)));
            result.Normals = normals;
        }
        return result;
    }

    public PointCloud3D Subset(IReadOnlyList<int> indices)
    {
        var result = new PointCloud3D(new List<Vector3>(indices.Count));
        bool hasColors = Colors != null && Colors.Count == Points.Count;
        bool hasNormals = Normals != null && Normals.Count == Points.Count;
        if (hasColors) result.Colors = new List<Vector3>(indices.Count);
        if (hasNormals) result.Normals = new List<Vector3>(indices.Count);
        foreach (int i in indices)
        {
            if (i < 0 || i >= Points.Count) continue;
            result.Points.Add(Points[i]);
            if (hasColors) result.Colors!.Add(Colors![i]);
            if (hasNormals) result.Normals!.Add(Normals![i]);
        }
        return result;
    }

    public BoundingBox3D GetBounds() => BoundingBox3D.FromPoints(Points);

    public Vector3 GetCentroid()
    {
        if (Points.Count == 0) return Vector3.Zero;
        double x = 0, y = 0, z = 0;
        foreach (var p in Points) { x += p.X; y += p.Y; z += p.Z; }
        return new Vector3((float)(x / Points.Count), (float)(y / Points.Count), (float)(z / Points.Count));
    }

    public static PointCloud3D Merge(IReadOnlyList<PointCloud3D> clouds)
    {
        var merged = new PointCloud3D();
        bool hasColors = clouds.Count > 0;
        bool hasNormals = clouds.Count > 0;
        foreach (var c in clouds)
        {
            if (c.Colors == null || c.Colors.Count != c.Count) hasColors = false;
            if (c.Normals == null || c.Normals.Count != c.Count) hasNormals = false;
        }
        if (hasColors) merged.Colors = new List<Vector3>();
        if (hasNormals) merged.Normals = new List<Vector3>();
        foreach (var c in clouds)
        {
            merged.Points.AddRange(c.Points);
            if (hasColors) merged.Colors!.AddRange(c.Colors!);
            if (hasNormals) merged.Normals!.AddRange(c.Normals!);
        }
        return merged;
    }
}
