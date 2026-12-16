using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public sealed class IcpOptions
{
    public int MaxIterations { get; set; } = 50;
    public float MaxCorrespondenceDistance { get; set; } = 10f;
    public float ConvergenceDelta { get; set; } = 1e-4f;
}

public sealed class IcpResult
{
    public Matrix4x4 Transform { get; init; } = Matrix4x4.Identity;
    public float Rmse { get; init; }
    public int Iterations { get; init; }
    public int Inliers { get; init; }
    public float Fitness { get; init; }
}

public static class PointCloudRegistration
{
    internal static Matrix4x4 FromColumnRotation(double[,] r)
    {
        var m = Matrix4x4.Identity;
        m.M11 = (float)r[0, 0]; m.M12 = (float)r[1, 0]; m.M13 = (float)r[2, 0];
        m.M21 = (float)r[0, 1]; m.M22 = (float)r[1, 1]; m.M23 = (float)r[2, 1];
        m.M31 = (float)r[0, 2]; m.M32 = (float)r[1, 2]; m.M33 = (float)r[2, 2];
        return m;
    }

    /// <summary>Closed-form rigid transform (rotation + translation) mapping source points to target points.</summary>
    public static bool SolveRigid(IReadOnlyList<Vector3> source, IReadOnlyList<Vector3> target, out Matrix4x4 transform)
    {
        transform = Matrix4x4.Identity;
        if (source == null || target == null || source.Count != target.Count || source.Count < 3)
            return false;
        int n = source.Count;
        double psx = 0, psy = 0, psz = 0, qtx = 0, qty = 0, qtz = 0;
        for (int i = 0; i < n; i++)
        {
            psx += source[i].X; psy += source[i].Y; psz += source[i].Z;
            qtx += target[i].X; qty += target[i].Y; qtz += target[i].Z;
        }
        psx /= n; psy /= n; psz /= n; qtx /= n; qty /= n; qtz /= n;

        double m00 = 0, m01 = 0, m02 = 0, m10 = 0, m11 = 0, m12 = 0, m20 = 0, m21 = 0, m22 = 0;
        for (int i = 0; i < n; i++)
        {
            double px = source[i].X - psx, py = source[i].Y - psy, pz = source[i].Z - psz;
            double qx = target[i].X - qtx, qy = target[i].Y - qty, qz = target[i].Z - qtz;
            m00 += px * qx; m01 += px * qy; m02 += px * qz;
            m10 += py * qx; m11 += py * qy; m12 += py * qz;
            m20 += pz * qx; m21 += pz * qy; m22 += pz * qz;
        }

        var nm = new double[4, 4];
        nm[0, 0] = m00 + m11 + m22;
        nm[0, 1] = m12 - m21; nm[0, 2] = m20 - m02; nm[0, 3] = m01 - m10;
        nm[1, 0] = nm[0, 1]; nm[1, 1] = m00 - m11 - m22; nm[1, 2] = m01 + m10; nm[1, 3] = m20 + m02;
        nm[2, 0] = nm[0, 2]; nm[2, 1] = nm[1, 2]; nm[2, 2] = -m00 + m11 - m22; nm[2, 3] = m12 + m21;
        nm[3, 0] = nm[0, 3]; nm[3, 1] = nm[1, 3]; nm[3, 2] = nm[2, 3]; nm[3, 3] = -m00 - m11 + m22;

        LinearAlgebra.JacobiEigen(nm, out var values, out var vectors);
        int best = 0;
        for (int i = 1; i < 4; i++) if (values[i] > values[best]) best = i;
        var q = new Quaternion((float)vectors[1, best], (float)vectors[2, best],
                               (float)vectors[3, best], (float)vectors[0, best]);
        if (q.LengthSquared() < 1e-12f) return false;
        q = Quaternion.Normalize(q);
        var rotation = Matrix4x4.CreateFromQuaternion(q);
        var sc = new Vector3((float)psx, (float)psy, (float)psz);
        var tc = new Vector3((float)qtx, (float)qty, (float)qtz);
        var rotated = Vector3.Transform(sc, rotation);
        var t = tc - rotated;
        rotation.M41 = t.X; rotation.M42 = t.Y; rotation.M43 = t.Z; rotation.M44 = 1f;
        transform = rotation;
        return true;
    }

    public static IcpResult Icp(PointCloud3D source, PointCloud3D target,
        IcpOptions? options = null, Matrix4x4? initialTransform = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (target == null) throw new ArgumentNullException(nameof(target));
        options ??= new IcpOptions();
        if (source.Count == 0 || target.Count == 0)
            return new IcpResult { Transform = initialTransform ?? Matrix4x4.Identity };

        var tree = new KdTree3D(target.Points);
        float maxDistSq = options.MaxCorrespondenceDistance * options.MaxCorrespondenceDistance;
        var accumulated = initialTransform ?? Matrix4x4.Identity;
        var srcPairs = new List<Vector3>(source.Count);
        var dstPairs = new List<Vector3>(source.Count);
        float lastRmse = float.PositiveInfinity;
        int iterations = 0;
        int inliers = 0;

        for (int iter = 0; iter < options.MaxIterations; iter++)
        {
            srcPairs.Clear();
            dstPairs.Clear();
            foreach (var p in source.Points)
            {
                var current = Vector3.Transform(p, accumulated);
                int j = tree.Nearest(current, out _, maxDistSq);
                if (j < 0) continue;
                srcPairs.Add(current);
                dstPairs.Add(target.Points[j]);
            }
            if (srcPairs.Count < 3) break;
            if (!SolveRigid(srcPairs, dstPairs, out var delta)) break;

            double sumSq = 0.0;
            for (int i = 0; i < srcPairs.Count; i++)
                sumSq += Vector3.DistanceSquared(srcPairs[i], dstPairs[i]);
            float rmse = (float)Math.Sqrt(sumSq / srcPairs.Count);
            var next = Matrix4x4.Multiply(accumulated, delta);

            iterations = iter + 1;
            inliers = srcPairs.Count;
            bool converged = Rigid3D.TranslationDistance(next, accumulated) < options.ConvergenceDelta
                          && Rigid3D.RotationAngleDegrees(delta) < 0.02f;
            float previousRmse = lastRmse;
            accumulated = next;
            lastRmse = rmse;
            if (converged || (iter > 0 && MathF.Abs(previousRmse - rmse) < 1e-6f)) break;
        }

        int matched = 0;
        double finalSq = 0.0;
        foreach (var p in source.Points)
        {
            var current = Vector3.Transform(p, accumulated);
            int j = tree.Nearest(current, out float distSq, maxDistSq);
            if (j >= 0) { matched++; finalSq += distSq; }
        }
        float finalFitness = source.Count > 0 ? matched / (float)source.Count : 0f;
        float finalRmse = matched > 0 ? (float)Math.Sqrt(finalSq / matched) : lastRmse;
        return new IcpResult
        {
            Transform = accumulated,
            Rmse = float.IsFinite(finalRmse) ? finalRmse : 0f,
            Iterations = iterations,
            Inliers = matched,
            Fitness = finalFitness
        };
    }

    /// <summary>Coarse alignment using principal axes; tries the four right-handed sign combinations.</summary>
    public static Matrix4x4 AlignByPrincipalAxes(PointCloud3D source, PointCloud3D target, float inlierDistance = 5f)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (target == null) throw new ArgumentNullException(nameof(target));
        if (source.Count < 3 || target.Count < 3) return Matrix4x4.Identity;

        var sAxes = PrincipalAxes(source, out var sCentroid);
        var tAxes = PrincipalAxes(target, out var tCentroid);
        var tree = new KdTree3D(target.Points);
        float maxSq = inlierDistance * inlierDistance;
        Matrix4x4 best = Matrix4x4.Identity;
        int bestScore = -1;
        double bestSum = double.PositiveInfinity;

        int[,] signs = { { 1, 1, 1 }, { 1, -1, -1 }, { -1, 1, -1 }, { -1, -1, 1 } };
        for (int c = 0; c < 4; c++)
        {
            var rot = new double[3, 3];
            for (int r = 0; r < 3; r++)
            {
                for (int col = 0; col < 3; col++)
                {
                    double sum = 0.0;
                    for (int k = 0; k < 3; k++)
                    {
                        double d = signs[c, k] * tAxes[k, r] * sAxes[k, col];
                        sum += d;
                    }
                    rot[r, col] = sum;
                }
            }
            var matrix = FromColumnRotation(rot);
            var rotatedCentroid = Vector3.Transform(sCentroid, matrix);
            var translation = tCentroid - rotatedCentroid;
            matrix.M41 = translation.X; matrix.M42 = translation.Y; matrix.M43 = translation.Z; matrix.M44 = 1f;

            int score = 0;
            double sumDist = 0;
            foreach (var p in source.Points)
            {
                if (tree.Nearest(Vector3.Transform(p, matrix), out float dSq, maxSq) >= 0)
                {
                    score++;
                    sumDist += dSq;
                }
            }
            if (score > bestScore || (score == bestScore && sumDist < bestSum))
            {
                bestScore = score;
                bestSum = sumDist;
                best = matrix;
            }
        }
        return best;
    }

    private static double[,] PrincipalAxes(PointCloud3D cloud, out Vector3 centroid)
    {
        centroid = cloud.GetCentroid();
        var cov = LinearAlgebra.Covariance(cloud.Points, centroid);
        LinearAlgebra.JacobiEigen(cov, out var values, out var vectors);
        var order = LinearAlgebra.ArgsortAscending(values);
        var axes = new double[3, 3];
        for (int k = 0; k < 3; k++)
        {
            int col = order[2 - k];
            axes[k, 0] = vectors[0, col];
            axes[k, 1] = vectors[1, col];
            axes[k, 2] = vectors[2, col];
        }
        double det = axes[0, 0] * (axes[1, 1] * axes[2, 2] - axes[1, 2] * axes[2, 1])
                   - axes[0, 1] * (axes[1, 0] * axes[2, 2] - axes[1, 2] * axes[2, 0])
                   + axes[0, 2] * (axes[1, 0] * axes[2, 1] - axes[1, 1] * axes[2, 0]);
        if (det < 0)
        {
            axes[2, 0] = -axes[2, 0];
            axes[2, 1] = -axes[2, 1];
            axes[2, 2] = -axes[2, 2];
        }
        return axes;
    }
}
