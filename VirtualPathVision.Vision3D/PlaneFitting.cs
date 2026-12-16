using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public readonly record struct Plane3D(Vector3 Normal, float D)
{
    public float SignedDistance(Vector3 p) => Vector3.Dot(Normal, p) + D;
    public float Distance(Vector3 p) => MathF.Abs(SignedDistance(p));
    public Vector3 Project(Vector3 p) => p - Normal * SignedDistance(p);
}

public sealed class PlaneFitResult
{
    public Plane3D Plane { get; init; }
    public int[] InlierIndices { get; init; } = Array.Empty<int>();
    public float InlierRatio { get; init; }
    public float Rmse { get; init; }
    public int InlierCount => InlierIndices.Length;
}

public readonly record struct PlaneDistanceStats(float Min, float Max, float MeanAbs, float Rms, float MaxAbs);

public static class PlaneFitting
{
    public static Plane3D FitLeastSquares(IReadOnlyList<Vector3> points)
    {
        if (points == null) throw new ArgumentNullException(nameof(points));
        if (points.Count < 3) throw new ArgumentException("At least 3 points are required.");
        double cx = 0, cy = 0, cz = 0;
        foreach (var p in points) { cx += p.X; cy += p.Y; cz += p.Z; }
        cx /= points.Count; cy /= points.Count; cz /= points.Count;
        var centroid = new Vector3((float)cx, (float)cy, (float)cz);
        var cov = LinearAlgebra.Covariance(points, centroid);
        LinearAlgebra.JacobiEigen(cov, out var values, out var vectors);
        int best = 0;
        for (int i = 1; i < 3; i++) if (values[i] < values[best]) best = i;
        var normal = new Vector3((float)vectors[0, best], (float)vectors[1, best], (float)vectors[2, best]);
        if (normal.LengthSquared() < 1e-12f) normal = Vector3.UnitZ;
        normal = Vector3.Normalize(normal);
        if (normal.Z < 0f || (normal.Z == 0f && normal.Y < 0f)) normal = -normal;
        float d = -Vector3.Dot(normal, centroid);
        return new Plane3D(normal, d);
    }

    public static PlaneFitResult FitRansac(PointCloud3D cloud, float distanceThreshold = 2f,
        int maxIterations = 1000, int minInliers = 3, int seed = 42)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (distanceThreshold <= 0f) throw new ArgumentOutOfRangeException(nameof(distanceThreshold));
        int n = cloud.Count;
        if (n < 3) return new PlaneFitResult { Plane = new Plane3D(Vector3.UnitZ, 0f) };

        var rng = new Random(seed);
        int bestCount = -1;
        Plane3D bestPlane = default;
        var pts = cloud.Points;
        for (int iter = 0; iter < maxIterations; iter++)
        {
            int i0 = rng.Next(n), i1 = rng.Next(n), i2 = rng.Next(n);
            if (i0 == i1 || i0 == i2 || i1 == i2) continue;
            var p0 = pts[i0]; var p1 = pts[i1]; var p2 = pts[i2];
            var nrm = Vector3.Cross(p1 - p0, p2 - p0);
            float len = nrm.Length();
            if (len < 1e-6f) continue;
            nrm /= len;
            if (nrm.Z < 0f || (nrm.Z == 0f && nrm.Y < 0f)) nrm = -nrm;
            float d = -Vector3.Dot(nrm, p0);
            int count = 0;
            for (int k = 0; k < n; k++)
                if (MathF.Abs(Vector3.Dot(nrm, pts[k]) + d) <= distanceThreshold) count++;
            if (count > bestCount)
            {
                bestCount = count;
                bestPlane = new Plane3D(nrm, d);
            }
        }

        var inliers = new List<int>();
        if (bestCount > 0)
        {
            for (int k = 0; k < n; k++)
                if (MathF.Abs(bestPlane.SignedDistance(pts[k])) <= distanceThreshold) inliers.Add(k);
        }
        if (inliers.Count < 3 || inliers.Count < minInliers)
            return new PlaneFitResult { Plane = bestPlane, InlierRatio = n > 0 ? inliers.Count / (float)n : 0f };

        var inlierPoints = new List<Vector3>(inliers.Count);
        foreach (int i in inliers) inlierPoints.Add(pts[i]);
        var refined = FitLeastSquares(inlierPoints);
        double sq = 0.0;
        foreach (int i in inliers)
        {
            double dist = refined.SignedDistance(pts[i]);
            sq += dist * dist;
        }
        float rmse = (float)Math.Sqrt(sq / inliers.Count);
        return new PlaneFitResult
        {
            Plane = refined,
            InlierIndices = inliers.ToArray(),
            InlierRatio = inliers.Count / (float)n,
            Rmse = rmse
        };
    }

    public static List<PlaneFitResult> SegmentPlanes(PointCloud3D cloud, float distanceThreshold = 2f,
        int maxPlanes = 3, int minInliers = 20, int maxIterations = 1000, int seed = 42)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        var results = new List<PlaneFitResult>();
        var remaining = new List<int>();
        for (int i = 0; i < cloud.Count; i++) remaining.Add(i);
        for (int p = 0; p < maxPlanes && remaining.Count >= Math.Max(3, minInliers); p++)
        {
            var subset = cloud.Subset(remaining);
            var fit = FitRansac(subset, distanceThreshold, maxIterations, minInliers, seed + p);
            if (fit.InlierCount < minInliers) break;

            var used = new HashSet<int>();
            foreach (int local in fit.InlierIndices) used.Add(local);
            var globalIndices = new int[fit.InlierCount];
            for (int i = 0; i < globalIndices.Length; i++) globalIndices[i] = remaining[fit.InlierIndices[i]];
            results.Add(new PlaneFitResult
            {
                Plane = fit.Plane,
                InlierIndices = globalIndices,
                InlierRatio = globalIndices.Length / (float)cloud.Count,
                Rmse = fit.Rmse
            });

            var next = new List<int>();
            for (int i = 0; i < remaining.Count; i++)
                if (!used.Contains(i)) next.Add(remaining[i]);
            remaining = next;
        }
        return results;
    }

    public static (PointCloud3D Inliers, PointCloud3D Outliers) Split(PointCloud3D cloud, Plane3D plane, float threshold)
    {
        var inlierIdx = new List<int>();
        var outlierIdx = new List<int>();
        for (int i = 0; i < cloud.Count; i++)
            if (plane.Distance(cloud.Points[i]) <= threshold) inlierIdx.Add(i);
            else outlierIdx.Add(i);
        return (cloud.Subset(inlierIdx), cloud.Subset(outlierIdx));
    }

    public static PlaneDistanceStats DistanceStatistics(PointCloud3D cloud, Plane3D plane)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (cloud.Count == 0) return new PlaneDistanceStats(0f, 0f, 0f, 0f, 0f);
        float min = float.PositiveInfinity, max = float.NegativeInfinity, maxAbs = 0f;
        double absSum = 0.0, sqSum = 0.0;
        foreach (var p in cloud.Points)
        {
            float d = plane.SignedDistance(p);
            if (d < min) min = d;
            if (d > max) max = d;
            float ad = MathF.Abs(d);
            if (ad > maxAbs) maxAbs = ad;
            absSum += ad;
            sqSum += (double)d * d;
        }
        return new PlaneDistanceStats(min, max, (float)(absSum / cloud.Count),
            (float)Math.Sqrt(sqSum / cloud.Count), maxAbs);
    }

    public static Matrix4x4 CreatePlanePose(Plane3D plane, Vector3 originOnPlane, out Vector3 projectedOrigin)
    {
        var n = Vector3.Normalize(plane.Normal);
        projectedOrigin = originOnPlane - n * plane.SignedDistance(originOnPlane);
        var reference = MathF.Abs(Vector3.Dot(n, Vector3.UnitZ)) < 0.95f ? Vector3.UnitZ : Vector3.UnitY;
        var x = Vector3.Normalize(Vector3.Cross(reference, n));
        var y = Vector3.Normalize(Vector3.Cross(n, x));
        return Rigid3D.FromBasis(x, y, n, projectedOrigin);
    }
}
