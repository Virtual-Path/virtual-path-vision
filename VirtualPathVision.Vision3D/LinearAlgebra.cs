using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

internal static class LinearAlgebra
{
    public static void JacobiEigen(double[,] input, out double[] values, out double[,] vectors)
    {
        int n = input.GetLength(0);
        double[,] a = (double[,])input.Clone();
        vectors = new double[n, n];
        for (int i = 0; i < n; i++) vectors[i, i] = 1.0;

        for (int sweep = 0; sweep < 100; sweep++)
        {
            double off = 0.0;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                    off += a[i, j] * a[i, j];
            if (off < 1e-22) break;

            for (int p = 0; p < n - 1; p++)
            {
                for (int q = p + 1; q < n; q++)
                {
                    double apq = a[p, q];
                    if (Math.Abs(apq) < 1e-18) continue;

                    double theta = (a[q, q] - a[p, p]) / (2.0 * apq);
                    double t = theta >= 0
                        ? 1.0 / (theta + Math.Sqrt(theta * theta + 1.0))
                        : -1.0 / (-theta + Math.Sqrt(theta * theta + 1.0));
                    double c = 1.0 / Math.Sqrt(t * t + 1.0);
                    double s = t * c;
                    double app = a[p, p];
                    double aqq = a[q, q];

                    a[p, p] = c * c * app - 2.0 * s * c * apq + s * s * aqq;
                    a[q, q] = s * s * app + 2.0 * s * c * apq + c * c * aqq;
                    a[p, q] = 0.0;
                    a[q, p] = 0.0;

                    for (int k = 0; k < n; k++)
                    {
                        if (k == p || k == q) continue;
                        double akp = a[k, p];
                        double akq = a[k, q];
                        a[k, p] = c * akp - s * akq;
                        a[p, k] = a[k, p];
                        a[k, q] = s * akp + c * akq;
                        a[q, k] = a[k, q];
                    }

                    for (int k = 0; k < n; k++)
                    {
                        double vkp = vectors[k, p];
                        double vkq = vectors[k, q];
                        vectors[k, p] = c * vkp - s * vkq;
                        vectors[k, q] = s * vkp + c * vkq;
                    }
                }
            }
        }

        values = new double[n];
        for (int i = 0; i < n; i++) values[i] = a[i, i];
    }

    public static int[] ArgsortAscending(double[] values)
    {
        int[] idx = new int[values.Length];
        for (int i = 0; i < idx.Length; i++) idx[i] = i;
        Array.Sort(idx, (a, b) => values[a].CompareTo(values[b]));
        return idx;
    }

    public static double[,] Covariance(IReadOnlyList<Vector3> points, Vector3 centroid)
    {
        var cov = new double[3, 3];
        foreach (var p in points)
        {
            double dx = p.X - centroid.X;
            double dy = p.Y - centroid.Y;
            double dz = p.Z - centroid.Z;
            cov[0, 0] += dx * dx;
            cov[1, 1] += dy * dy;
            cov[2, 2] += dz * dz;
            cov[0, 1] += dx * dy;
            cov[1, 0] += dx * dy;
            cov[0, 2] += dx * dz;
            cov[2, 0] += dx * dz;
            cov[1, 2] += dy * dz;
            cov[2, 1] += dy * dz;
        }
        int n = Math.Max(1, points.Count);
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                cov[i, j] /= n;
        return cov;
    }

    public static Vector3 NormalizeOrZero(Vector3 v)
    {
        float len = v.Length();
        return len > 1e-8f ? v / len : Vector3.Zero;
    }
}
