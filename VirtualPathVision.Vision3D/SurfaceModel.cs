using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace VirtualPathVision.Vision3D;

public sealed class SurfaceModelOptions
{
    public float SamplingDistance { get; set; } = 4f;
    public float FeatureRadius { get; set; } = 18f;
    public int MaxNeighbors { get; set; } = 30;
    public int NormalNeighbors { get; set; } = 10;
    public float MaxDescriptorDistance { get; set; } = 0.35f;
    public float SecondBestRatio { get; set; } = 0.85f;
    public int RansacIterations { get; set; } = 3000;
    public float InlierDistance { get; set; } = 3f;
    public float MinScore { get; set; } = 0.25f;
    public int MaxMatches { get; set; } = 3;
    public int MaxKeyPoints { get; set; } = 1500;
    public bool RefineWithIcp { get; set; } = true;
    public int Seed { get; set; } = 12345;
}

public sealed class SurfaceMatchResult
{
    public Matrix4x4 Pose { get; init; } = Matrix4x4.Identity;
    public float Score { get; init; }
    public float Rmse { get; init; }
    public int Inliers { get; init; }
    public int ModelPoints { get; init; }
}

internal static class FeatureDescriptor
{
    public const int Length = 22;

    public static float[] Compute(Vector3[] points, Vector3[] normals, KdTree3D tree,
        float radius, int maxNeighbors, out bool[] valid)
    {
        int n = points.Length;
        var descriptors = new float[n * Length];
        valid = new bool[n];
        double radiusSq = (double)radius * radius;
        if (radius <= 0f || n == 0) return descriptors;

        for (int i = 0; i < n; i++)
        {
            var nearest = tree.KNearest(points[i], maxNeighbors, i);
            int offset = i * Length;
            int used = 0;
            var np = normals[i];
            foreach (var entry in nearest)
            {
                if (entry.DistanceSquared > radiusSq) break;
                if (entry.DistanceSquared < 1e-10) continue;
                int j = entry.Index;
                if (j == i) continue;
                float dist = MathF.Sqrt(entry.DistanceSquared);
                var d = points[j] - points[i];
                var u = d / dist;
                var nq = normals[j];
                double f1 = Math.Abs(Vector3.Dot(np, u));
                double f2 = Math.Abs(Vector3.Dot(nq, u));
                double f3 = Math.Abs(Vector3.Dot(np, nq));
                double fr = Math.Min(1.0, dist / radius);
                int b1 = Math.Min(5, (int)(f1 * 6.0));
                int b2 = Math.Min(5, (int)(f2 * 6.0));
                int b3 = Math.Min(5, (int)(f3 * 6.0));
                int b4 = Math.Min(3, (int)(fr * 4.0));
                descriptors[offset + b1] += 1f;
                descriptors[offset + 6 + b2] += 1f;
                descriptors[offset + 12 + b3] += 1f;
                descriptors[offset + 18 + b4] += 1f;
                used++;
            }
            if (used < 2) continue;
            double sumSq = 0.0;
            for (int k = 0; k < Length; k++)
            {
                double v = descriptors[offset + k];
                sumSq += v * v;
            }
            if (sumSq < 1e-12) continue;
            float inv = (float)(1.0 / Math.Sqrt(sumSq));
            for (int k = 0; k < Length; k++) descriptors[offset + k] *= inv;
            valid[i] = true;
        }
        return descriptors;
    }
}

public sealed class SurfaceModel
{
    public SurfaceModelOptions Options { get; }
    public Vector3[] SampledPoints { get; }
    internal Vector3[] SampledNormals { get; }
    internal float[] KeyDescriptors { get; }
    internal int[] KeyPointIndices { get; }
    internal float[] PointDescriptors { get; }
    internal bool[] ValidPoints { get; }

    public int SampledPointCount => SampledPoints.Length;
    public int KeyPointCount => KeyPointIndices.Length;

    private SurfaceModel(SurfaceModelOptions options, Vector3[] sampledPoints, Vector3[] normals,
        float[] pointDescriptors, bool[] valid, int[] keyIndices)
    {
        Options = options;
        SampledPoints = sampledPoints;
        SampledNormals = normals;
        PointDescriptors = pointDescriptors;
        ValidPoints = valid;
        KeyPointIndices = keyIndices;
        var kd = new float[keyIndices.Length * FeatureDescriptor.Length];
        for (int k = 0; k < keyIndices.Length; k++)
        {
            int src = keyIndices[k] * FeatureDescriptor.Length;
            Array.Copy(pointDescriptors, src, kd, k * FeatureDescriptor.Length, FeatureDescriptor.Length);
        }
        KeyDescriptors = kd;
    }

    public static SurfaceModel Create(PointCloud3D model, SurfaceModelOptions? options = null)
    {
        if (model == null) throw new ArgumentNullException(nameof(model));
        if (model.Count < 3) throw new ArgumentException("At least 3 points are required.", nameof(model));
        options ??= new SurfaceModelOptions();
        float voxel = Math.Max(0.01f, options.SamplingDistance);
        var sampled = Downsampling.VoxelGrid(model, voxel);
        if (sampled.Count < 3) throw new ArgumentException("Model is too small after sampling.", nameof(model));

        var points = sampled.Points.ToArray();
        var tree = new KdTree3D(points);
        var normals = PointCloudNormals.Estimate(points, tree, options.NormalNeighbors);
        var descriptors = FeatureDescriptor.Compute(points, normals, tree, options.FeatureRadius,
            options.MaxNeighbors, out var valid);

        var validIndices = new List<int>();
        for (int i = 0; i < points.Length; i++) if (valid[i]) validIndices.Add(i);
        if (validIndices.Count > options.MaxKeyPoints && options.MaxKeyPoints > 0)
        {
            var reduced = new List<int>();
            int max = options.MaxKeyPoints;
            for (int k = 0; k < max; k++)
            {
                int idx = (int)((long)k * validIndices.Count / max);
                reduced.Add(validIndices[idx]);
            }
            validIndices = reduced;
        }
        return new SurfaceModel(options, points, normals, descriptors, valid, validIndices.ToArray());
    }

    private static readonly byte[] FileMagic = Encoding.ASCII.GetBytes("VPVSM3D1");

    public void SaveToFile(string path)
    {
        if (path == null) throw new ArgumentNullException(nameof(path));
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false);
        bw.Write(FileMagic);
        var o = Options;
        bw.Write(o.SamplingDistance);
        bw.Write(o.FeatureRadius);
        bw.Write(o.MaxNeighbors);
        bw.Write(o.NormalNeighbors);
        bw.Write(o.MaxDescriptorDistance);
        bw.Write(o.SecondBestRatio);
        bw.Write(o.RansacIterations);
        bw.Write(o.InlierDistance);
        bw.Write(o.MinScore);
        bw.Write(o.MaxMatches);
        bw.Write(o.MaxKeyPoints);
        bw.Write(o.RefineWithIcp);
        bw.Write(o.Seed);

        bw.Write(SampledPoints.Length);
        for (int i = 0; i < SampledPoints.Length; i++)
        {
            bw.Write(SampledPoints[i].X);
            bw.Write(SampledPoints[i].Y);
            bw.Write(SampledPoints[i].Z);
        }
        for (int i = 0; i < SampledNormals.Length; i++)
        {
            bw.Write(SampledNormals[i].X);
            bw.Write(SampledNormals[i].Y);
            bw.Write(SampledNormals[i].Z);
        }
        bw.Write(PointDescriptors.Length);
        for (int i = 0; i < PointDescriptors.Length; i++) bw.Write(PointDescriptors[i]);
        for (int i = 0; i < ValidPoints.Length; i++) bw.Write(ValidPoints[i]);
        bw.Write(KeyPointIndices.Length);
        for (int i = 0; i < KeyPointIndices.Length; i++) bw.Write(KeyPointIndices[i]);
    }

    public static SurfaceModel LoadFromFile(string path)
    {
        if (path == null) throw new ArgumentNullException(nameof(path));
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);
        var magic = br.ReadBytes(FileMagic.Length);
        if (magic.Length != FileMagic.Length)
            throw new InvalidDataException("Surface model file is truncated.");
        for (int i = 0; i < FileMagic.Length; i++)
            if (magic[i] != FileMagic[i]) throw new InvalidDataException("Invalid surface model file header.");

        var o = new SurfaceModelOptions
        {
            SamplingDistance = br.ReadSingle(),
            FeatureRadius = br.ReadSingle(),
            MaxNeighbors = br.ReadInt32(),
            NormalNeighbors = br.ReadInt32(),
            MaxDescriptorDistance = br.ReadSingle(),
            SecondBestRatio = br.ReadSingle(),
            RansacIterations = br.ReadInt32(),
            InlierDistance = br.ReadSingle(),
            MinScore = br.ReadSingle(),
            MaxMatches = br.ReadInt32(),
            MaxKeyPoints = br.ReadInt32(),
            RefineWithIcp = br.ReadBoolean(),
            Seed = br.ReadInt32()
        };

        int count = br.ReadInt32();
        if (count < 0 || count > 20_000_000) throw new InvalidDataException("Invalid point count.");
        var points = new Vector3[count];
        for (int i = 0; i < count; i++)
            points[i] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
        var normals = new Vector3[count];
        for (int i = 0; i < count; i++)
            normals[i] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
        int descLength = br.ReadInt32();
        if (descLength < 0 || descLength > count * FeatureDescriptor.Length)
            throw new InvalidDataException("Invalid descriptor buffer length.");
        var descriptors = new float[descLength];
        for (int i = 0; i < descLength; i++) descriptors[i] = br.ReadSingle();
        var valid = new bool[count];
        for (int i = 0; i < count; i++) valid[i] = br.ReadBoolean();
        int keyCount = br.ReadInt32();
        if (keyCount < 0 || keyCount > count) throw new InvalidDataException("Invalid key point count.");
        var keyIndices = new int[keyCount];
        for (int i = 0; i < keyCount; i++) keyIndices[i] = br.ReadInt32();
        return new SurfaceModel(o, points, normals, descriptors, valid, keyIndices);
    }
}
