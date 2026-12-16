using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class SurfaceMatching
{
    private readonly record struct Correspondence(int ModelIndex, int SceneIndex, float Distance);

    public static List<SurfaceMatchResult> FindMatches(SurfaceModel model, PointCloud3D scene)
    {
        if (model == null) throw new ArgumentNullException(nameof(model));
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        var options = model.Options;
        var results = new List<SurfaceMatchResult>();
        if (scene.Count < 4 || model.KeyPointCount < 3) return results;

        var sceneSampled = Downsampling.VoxelGrid(scene, options.SamplingDistance);
        if (sceneSampled.Count < 4) return results;
        var scenePoints = sceneSampled.Points.ToArray();
        var sceneTree = new KdTree3D(scenePoints);
        var sceneNormals = PointCloudNormals.Estimate(scenePoints, sceneTree, options.NormalNeighbors);
        var sceneDescriptors = FeatureDescriptor.Compute(scenePoints, sceneNormals, sceneTree,
            options.FeatureRadius, options.MaxNeighbors, out var sceneValid);

        var sceneKeyIndices = new List<int>();
        for (int i = 0; i < scenePoints.Length; i++) if (sceneValid[i]) sceneKeyIndices.Add(i);
        if (sceneKeyIndices.Count < 3) return results;

        int descLen = FeatureDescriptor.Length;
        float maxDescSq = options.MaxDescriptorDistance * options.MaxDescriptorDistance;
        float ratioSq = options.SecondBestRatio * options.SecondBestRatio;
        var correspondences = new List<Correspondence>();
        int keyCount = model.KeyPointIndices.Length;
        for (int k = 0; k < keyCount; k++)
        {
            int modelPointIndex = model.KeyPointIndices[k];
            int mOff = k * descLen;
            float best = float.PositiveInfinity;
            float second = float.PositiveInfinity;
            int bestScene = -1;
            foreach (int s in sceneKeyIndices)
            {
                int sOff = s * descLen;
                float d2 = 0f;
                for (int d = 0; d < descLen; d++)
                {
                    float diff = model.KeyDescriptors[mOff + d] - sceneDescriptors[sOff + d];
                    d2 += diff * diff;
                }
                if (d2 < best) { second = best; best = d2; bestScene = s; }
                else if (d2 < second) { second = d2; }
            }
            if (bestScene < 0 || best > maxDescSq) continue;
            if (second < float.PositiveInfinity && best > ratioSq * second) continue;
            correspondences.Add(new Correspondence(modelPointIndex, bestScene, MathF.Sqrt(best)));
        }
        if (correspondences.Count < 3) return results;
        correspondences.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        if (correspondences.Count > 2000) correspondences.RemoveRange(2000, correspondences.Count - 2000);

        int iterationCount = Math.Max(10, options.RansacIterations);
        var rng = new Random(options.Seed);
        var candidates = new List<(Matrix4x4 Pose, int Votes)>();
        var src3 = new Vector3[3];
        var dst3 = new Vector3[3];
        int corrCount = correspondences.Count;
        float voteTolerance = Math.Max(options.InlierDistance * 1.5f, options.SamplingDistance);
        float voteToleranceSq = voteTolerance * voteTolerance;

        for (int iter = 0; iter < iterationCount; iter++)
        {
            int ia = rng.Next(corrCount), ib = rng.Next(corrCount), ic = rng.Next(corrCount);
            if (ia == ib || ia == ic || ib == ic) continue;
            var ca = correspondences[ia];
            var cb = correspondences[ib];
            var cc = correspondences[ic];
            if (ca.ModelIndex == cb.ModelIndex || ca.ModelIndex == cc.ModelIndex || cb.ModelIndex == cc.ModelIndex) continue;
            if (ca.SceneIndex == cb.SceneIndex || ca.SceneIndex == cc.SceneIndex || cb.SceneIndex == cc.SceneIndex) continue;

            src3[0] = model.SampledPoints[ca.ModelIndex];
            src3[1] = model.SampledPoints[cb.ModelIndex];
            src3[2] = model.SampledPoints[cc.ModelIndex];
            dst3[0] = scenePoints[ca.SceneIndex];
            dst3[1] = scenePoints[cb.SceneIndex];
            dst3[2] = scenePoints[cc.SceneIndex];
            if (Vector3.Cross(src3[1] - src3[0], src3[2] - src3[0]).Length() < 1e-3f) continue;
            if (!PointCloudRegistration.SolveRigid(src3, dst3, out var pose)) continue;

            int votes = 0;
            foreach (var c in correspondences)
            {
                var transformed = Vector3.Transform(model.SampledPoints[c.ModelIndex], pose);
                if (Vector3.DistanceSquared(transformed, scenePoints[c.SceneIndex]) <= voteToleranceSq) votes++;
            }
            if (votes < 3) continue;
            candidates.Add((pose, votes));
            if (candidates.Count > 4096)
            {
                candidates.Sort((a, b) => b.Votes.CompareTo(a.Votes));
                candidates.RemoveRange(200, candidates.Count - 200);
            }
        }
        if (candidates.Count == 0) return results;
        candidates.Sort((a, b) => b.Votes.CompareTo(a.Votes));

        var modelCloud = new PointCloud3D(new List<Vector3>(model.SampledPoints));
        var evaluated = new List<(Matrix4x4 Pose, int Votes)>();
        int maxEvaluate = 16;
        foreach (var cand in candidates)
        {
            if (evaluated.Count >= maxEvaluate) break;
            bool duplicate = false;
            foreach (var prev in evaluated)
            {
                if (Rigid3D.TranslationDistance(cand.Pose, prev.Pose) < options.InlierDistance * 2f
                    && Rigid3D.RotationAngleDegrees(Matrix4x4.Multiply(cand.Pose, Rigid3D.Invert(prev.Pose))) < 10f)
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate) continue;
            evaluated.Add(cand);
        }

        var refined = new List<SurfaceMatchResult>();
        var icpOptions = new IcpOptions
        {
            MaxIterations = 35,
            MaxCorrespondenceDistance = Math.Max(options.InlierDistance * 2.5f, options.SamplingDistance * 2f),
            ConvergenceDelta = 1e-4f
        };
        int modelPointCount = model.SampledPoints.Length;
        float inlierSq = options.InlierDistance * options.InlierDistance;
        foreach (var cand in evaluated)
        {
            Matrix4x4 pose = cand.Pose;
            if (options.RefineWithIcp)
            {
                var icp = PointCloudRegistration.Icp(modelCloud, sceneSampled, icpOptions, pose);
                pose = icp.Transform;
            }
            int inliers = 0;
            double sumSq = 0.0;
            foreach (var p in model.SampledPoints)
            {
                var transformed = Vector3.Transform(p, pose);
                if (sceneTree.Nearest(transformed, out float distSq, inlierSq) >= 0)
                {
                    inliers++;
                    sumSq += distSq;
                }
            }
            float score = modelPointCount > 0 ? inliers / (float)modelPointCount : 0f;
            if (score < options.MinScore) continue;
            float rmse = inliers > 0 ? (float)Math.Sqrt(sumSq / inliers) : 0f;
            refined.Add(new SurfaceMatchResult
            {
                Pose = pose,
                Score = score,
                Inliers = inliers,
                ModelPoints = modelPointCount,
                Rmse = rmse
            });
        }

        refined.Sort((a, b) => b.Score.CompareTo(a.Score));
        var final = new List<SurfaceMatchResult>();
        foreach (var r in refined)
        {
            bool duplicate = false;
            foreach (var f in final)
            {
                if (Rigid3D.TranslationDistance(r.Pose, f.Pose) < options.InlierDistance
                    && Rigid3D.RotationAngleDegrees(Matrix4x4.Multiply(r.Pose, Rigid3D.Invert(f.Pose))) < 5f)
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate) continue;
            final.Add(r);
            if (final.Count >= options.MaxMatches) break;
        }
        return final;
    }

    /// <summary>Match every model in a small library and return all poses sorted by score.</summary>
    public static List<TemplateSurfaceMatchResult> FindMatches(IReadOnlyList<SurfaceModel> models, PointCloud3D scene)
    {
        if (models == null) throw new ArgumentNullException(nameof(models));
        var all = new List<TemplateSurfaceMatchResult>();
        for (int i = 0; i < models.Count; i++)
        {
            foreach (var match in FindMatches(models[i], scene))
                all.Add(new TemplateSurfaceMatchResult { ModelIndex = i, Match = match });
        }
        all.Sort((a, b) =>
        {
            int cmp = b.Match.Score.CompareTo(a.Match.Score);
            if (cmp != 0) return cmp;
            cmp = b.Match.Inliers.CompareTo(a.Match.Inliers);
            if (cmp != 0) return cmp;
            return b.Match.ModelPoints.CompareTo(a.Match.ModelPoints);
        });
        return all;
    }
}

public sealed class TemplateSurfaceMatchResult
{
    public int ModelIndex { get; init; }
    public SurfaceMatchResult Match { get; init; } = new();
}
