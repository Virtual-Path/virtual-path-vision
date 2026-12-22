using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using VirtualPathVision.Vision3D;

namespace VirtualPathVision.Tests;

internal static class Vision3DTests
{
    private static int _failures;

    public static int Run()
    {
        Console.WriteLine("=== 3D vision tests ===");
        DepthToPointCloud_UsesPinholeModel();
        DepthMedianFilter_RejectsIsolatedInvalid();
        CropAndDownsample_Work();
        OutlierFilters_RemoveNoise();
        Clustering_SeparatesObjects();
        PlaneFitting_FindsPlaneRobustly();
        RigidSolve_And_Icp_RecoverPose();
        PrincipalAxes_CoarseAlignment_Works();
        Triangulation_BuildsMeshes();
        Normals_PointAlongPlaneNormal();
        SurfaceMatching_FindsTransformedModel();
        SurfaceMatching_WithClutter();
        DemoScene_Pipeline_ProducesFourClusters();
        DistortionColorAndBilateral_Work();
        PlaneStatisticsAndPose_Work();
        PointToPlaneAndMultiView_Work();
        MeshProcessingAndIo_Work();
        SurfaceModelSaveLoadAndMultiTemplate_Work();
        ImplicitAndFeatureAlign_Work();
        Console.WriteLine(_failures == 0
            ? "=== 3D vision tests: all passed ==="
            : $"=== 3D vision tests: {_failures} failure(s) ===");
        return _failures == 0 ? 0 : 1;
    }

    private static void Check(string name, bool condition, string detail)
    {
        if (condition)
        {
            Console.WriteLine($"  PASS  {name}  ({detail})");
            return;
        }
        _failures++;
        Console.WriteLine($"  FAIL  {name}  ({detail})");
    }

    private static void DepthToPointCloud_UsesPinholeModel()
    {
        var depth = new float[4 * 4];
        depth[1 * 4 + 2] = 1000f;
        depth[2 * 4 + 3] = 2000f;
        var frame = new DepthFrame(4, 4, depth);
        var camera = new CameraIntrinsics(500f, 500f, 2f, 2f);
        var cloud = DepthProcessing.ToPointCloud(frame, camera, 1f);
        Check("depth conversion keeps only valid pixels", cloud.Count == 2, $"count={cloud.Count}");
        if (cloud.Count == 2)
        {
            var p0 = cloud.Points[0];
            var p1 = cloud.Points[1];
            Check("pixel (2,1) unprojects to (0,-2,1000)",
                MathF.Abs(p0.X) < 1e-3f && MathF.Abs(p0.Y + 2f) < 1e-3f && MathF.Abs(p0.Z - 1000f) < 1e-3f,
                $"p0={p0}");
            Check("pixel (3,2) unprojects to (4,0,2000)",
                MathF.Abs(p1.X - 4f) < 1e-3f && MathF.Abs(p1.Y) < 1e-3f && MathF.Abs(p1.Z - 2000f) < 1e-3f,
                $"p1={p1}");
        }
    }

    private static void DepthMedianFilter_RejectsIsolatedInvalid()
    {
        var frame = new DepthFrame(3, 3, new float[]
        {
            100, 100, 100,
            100, 900, 0,
            100, 100, 100
        });
        var filtered = DepthProcessing.MedianFilter(frame, 1);
        Check("median filter removes spike", MathF.Abs(filtered.GetDepth(1, 1) - 100f) < 1e-4f,
            $"center={filtered.GetDepth(1, 1)}");
        Check("median filter keeps invalid pixel invalid", filtered.GetDepth(2, 1) <= 0f,
            $"invalid={filtered.GetDepth(2, 1)}");
    }

    private static void CropAndDownsample_Work()
    {
        var cloud = GridCloud(10, 10, 0, 0, 1f);
        var box = PointCloudSegmentation.CropBox(cloud, new Vector3(2, 3, -1), new Vector3(4, 5, 1));
        Check("crop box selects 3x3 points", box.Count == 9, $"count={box.Count}");
        var sphere = PointCloudSegmentation.CropSphere(cloud, new Vector3(0, 0, 0), 1.5f);
        Check("crop sphere keeps 4 points", sphere.Count == 4, $"count={sphere.Count}");
        var pose = Rigid3D.FromTranslation(new Vector3(10, 0, 0));
        var local = PointCloudSegmentation.CropBoxByPose(cloud, pose, new Vector3(-1, -1, -1), new Vector3(1, 1, 1));
        Check("crop by local pose uses transformed box", local.Count == 2, $"count={local.Count}");

        var grid = GridCloud(5, 5, 0, 0, 1f);
        var down = Downsampling.VoxelGrid(grid, 2f);
        Check("voxel grid merges cells", down.Count == 9, $"count={down.Count}");
    }

    private static PointCloud3D GridCloud(int nx, int ny, float ox, float oy, float spacing, bool color = false)
    {
        var pts = new List<Vector3>();
        for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++)
                pts.Add(new Vector3(ox + x * spacing, oy + y * spacing, 0));
        var cloud = new PointCloud3D(pts);
        if (color)
        {
            cloud.Colors = new List<Vector3>();
            foreach (var _ in pts) cloud.Colors.Add(new Vector3(1f, 0.5f, 0.25f));
        }
        return cloud;
    }

    private static void OutlierFilters_RemoveNoise()
    {
        var plane = GridCloud(10, 10, 0, 0, 1f);
        plane.Points.Add(new Vector3(50, 50, 50));
        var statistical = OutlierRemoval.Statistical(plane, 8, 1.0f);
        bool hasFarPoint = false;
        foreach (var p in statistical.Points) if (p.Length() > 30) hasFarPoint = true;
        Check("statistical filter removes far outlier", !hasFarPoint && statistical.Count == 100,
            $"count={statistical.Count}");

        var grid = GridCloud(15, 15, 0, 0, 2f);
        grid.Points.Add(new Vector3(100, 100, 0));
        grid.Colors = new List<Vector3>();
        for (int i = 0; i < grid.Count; i++) grid.Colors.Add(new Vector3(1f, 0.5f, 0.25f));
        var radius = OutlierRemoval.Radius(grid, 4f, 3);
        Check("radius filter removes isolated point", radius.Count == 225, $"count={radius.Count}");
        Check("filtering preserves colors", radius.Colors != null && radius.Colors.Count == radius.Count,
            $"colors={radius.Colors?.Count}");
    }

    private static void Clustering_SeparatesObjects()
    {
        var cloud = new PointCloud3D(GridCloud(5, 5, 0, 0, 1f).Points);
        cloud.Points.AddRange(GridCloud(5, 5, 20, 0, 1f).Points);
        cloud.Points.Add(new Vector3(-20, 0, 0));
        var clusters = Clustering.Euclidean(cloud, 2f, 3);
        Check("euclidean clustering finds two main components", clusters.Count == 2,
            $"count={clusters.Count}");
        if (clusters.Count >= 2)
            Check("clusters have expected sizes", clusters[0].Count == 25 && clusters[1].Count == 25,
                $"sizes={clusters[0].Count},{clusters[1].Count}");
    }

    private static void PlaneFitting_FindsPlaneRobustly()
    {
        var pts = new List<Vector3>();
        for (int y = 0; y < 20; y++)
            for (int x = 0; x < 20; x++)
            {
                float noise = ((x * 31 + y * 17) % 11 - 5) * 0.03f;
                pts.Add(new Vector3(x, y, 25f + noise));
            }
        for (int i = 0; i < 10; i++) pts.Add(new Vector3(i, i, 60f));
        var cloud = new PointCloud3D(pts);
        var fit = PlaneFitting.FitRansac(cloud, 0.5f, 500, 50);
        Check("RANSAC finds dominant plane", fit.InlierCount >= 390, $"inliers={fit.InlierCount}");
        Check("RANSAC plane normal points up", MathF.Abs(fit.Plane.Normal.Z) > 0.995f, $"n={fit.Plane.Normal}");
        Check("RANSAC plane offset is near -25", MathF.Abs(fit.Plane.D + 25f) < 0.5f, $"d={fit.Plane.D}");

        var clean = new List<Vector3>();
        for (int i = 0; i < 100; i++) clean.Add(pts[i]);
        var ls = PlaneFitting.FitLeastSquares(clean);
        Check("least squares plane is accurate", Vector3.Dot(ls.Normal, Vector3.UnitZ) > 0.999f
            && MathF.Abs(ls.D + 25f) < 0.2f, $"n={ls.Normal} d={ls.D}");
    }

    private static void RigidSolve_And_Icp_RecoverPose()
    {
        var model = DemoData.CreateSteppedModel();
        var truePose = Rigid3D.FromEulerDegrees(15f, 30f, -10f, new Vector3(20f, -10f, 25f));
        var source = new List<Vector3> { new(1, 2, 3), new(-5, 1, 4), new(3, -7, 2), new(8, 6, -1), new(-2, -4, 9) };
        var target = new List<Vector3>();
        foreach (var p in source) target.Add(Vector3.Transform(p, truePose));
        bool solved = PointCloudRegistration.SolveRigid(source, target, out var solvedTransform);
        float maxErr = 0f;
        if (solved)
        {
            for (int i = 0; i < source.Count; i++)
            {
                var mapped = Vector3.Transform(source[i], solvedTransform);
                maxErr = MathF.Max(maxErr, Vector3.Distance(mapped, target[i]));
            }
        }
        Check("closed-form rigid solver recovers pose", solved && maxErr < 0.05f, $"err={maxErr}");

        var scene = model.Transform(truePose);
        var initial = Rigid3D.FromEulerDegrees(18f, 31f, -9f, new Vector3(19f, -9f, 24f));
        var icp = PointCloudRegistration.Icp(model, scene, new IcpOptions
        {
            MaxIterations = 80,
            MaxCorrespondenceDistance = 12f,
            ConvergenceDelta = 1e-4f
        }, initial);
        Check("ICP improves alignment to full fitness", icp.Fitness > 0.95f, $"fitness={icp.Fitness:F3} rmse={icp.Rmse:F3}");
        var mappedCentroid = Vector3.Transform(model.GetCentroid(), icp.Transform);
        var expectedCentroid = scene.GetCentroid();
        float centroidErr = Vector3.Distance(mappedCentroid, expectedCentroid);
        Check("ICP pose places centroid accurately", centroidErr < 0.5f, $"err={centroidErr:F3}");
    }

    private static void PrincipalAxes_CoarseAlignment_Works()
    {
        var model = DemoData.CreateSteppedModel();
        model = Downsampling.VoxelGrid(model, 4f);
        var truePose = Rigid3D.FromEulerDegrees(10f, 60f, 15f, new Vector3(-15f, 20f, 10f));
        var scene = model.Transform(truePose);
        var coarse = PointCloudRegistration.AlignByPrincipalAxes(model, scene, 8f);
        var icp = PointCloudRegistration.Icp(model, scene, new IcpOptions
        {
            MaxIterations = 80,
            MaxCorrespondenceDistance = 12f
        }, coarse);
        Check("principal axes + ICP recovers large rotation", icp.Fitness > 0.9f,
            $"fitness={icp.Fitness:F3} rmse={icp.Rmse:F3}");
    }

    private static void Triangulation_BuildsMeshes()
    {
        var depth = new float[9];
        for (int i = 0; i < 9; i++) depth[i] = 1000f;
        var frame = new DepthFrame(3, 3, depth);
        var camera = new CameraIntrinsics(500f, 500f, 1f, 1f);
        var mesh = Triangulation.FromDepthFrame(frame, camera, 1f, 1);
        Check("organized depth triangulation creates 8 triangles", mesh.TriangleCount == 8,
            $"triangles={mesh.TriangleCount}");
        Check("organized mesh area is 16", Math.Abs(mesh.SurfaceArea() - 16.0) < 0.1,
            $"area={mesh.SurfaceArea():F3}");

        var pts = new List<Vector3>();
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
                pts.Add(new Vector3(x * 5f, y * 5f, 20f));
        var mesh2 = Triangulation.TriangulateDelaunay(new PointCloud3D(pts));
        Check("Delaunay triangulates 4x4 grid", mesh2.TriangleCount == 18, $"triangles={mesh2.TriangleCount}");
        Check("Delaunay mesh area is 225", Math.Abs(mesh2.SurfaceArea() - 225.0) < 1.0,
            $"area={mesh2.SurfaceArea():F3}");
    }

    private static void Normals_PointAlongPlaneNormal()
    {
        var plane = GridCloud(10, 10, 0, 0, 1f);
        var withNormals = PointCloudNormals.AttachNormals(plane, 8);
        int aligned = 0;
        foreach (var n in withNormals.Normals!)
            if (MathF.Abs(Vector3.Dot(n, Vector3.UnitZ)) > 0.99f) aligned++;
        Check("normals on a plane are parallel to Z", aligned == plane.Count, $"aligned={aligned}/{plane.Count}");
    }

    private static void SurfaceMatching_FindsTransformedModel()
    {
        var modelCloud = DemoData.CreateSteppedModel();
        var truePose = Rigid3D.FromEulerDegrees(15f, 30f, -10f, new Vector3(20f, -10f, 25f));
        var sceneCloud = modelCloud.Transform(truePose);
        var rng = new Random(7);
        for (int i = 0; i < sceneCloud.Count; i++)
        {
            var p = sceneCloud.Points[i];
            p += new Vector3((float)(rng.NextDouble() - 0.5), (float)(rng.NextDouble() - 0.5),
                (float)(rng.NextDouble() - 0.5)) * 0.6f;
            sceneCloud.Points[i] = p;
        }
        var options = new SurfaceModelOptions();
        var model = SurfaceModel.Create(modelCloud, options);
        var matches = SurfaceMatching.FindMatches(model, sceneCloud);
        Check("surface matching returns at least one pose", matches.Count >= 1, $"matches={matches.Count}");
        if (matches.Count > 0)
        {
            var best = matches[0];
            Check("surface match score is high", best.Score > 0.6f, $"score={best.Score:F3} inliers={best.Inliers}/{best.ModelPoints}");
            var mappedCentroid = Vector3.Transform(modelCloud.GetCentroid(), best.Pose);
            var expectedCentroid = Vector3.Transform(modelCloud.GetCentroid(), truePose);
            float centroidErr = Vector3.Distance(mappedCentroid, expectedCentroid);
            float angleErr = Rigid3D.RotationAngleDegrees(Matrix4x4.Multiply(best.Pose, Rigid3D.Invert(truePose)));
            Check("surface match pose is accurate", centroidErr < 2f && angleErr < 8f,
                $"centroidErr={centroidErr:F2} angleErr={angleErr:F1}");
        }
    }

    private static void SurfaceMatching_WithClutter()
    {
        var modelCloud = DemoData.CreateSteppedModel();
        var truePose = Rigid3D.FromEulerDegrees(15f, 30f, -10f, new Vector3(20f, -10f, 25f));
        var scene = modelCloud.Transform(truePose);
        for (int y = -50; y <= 50; y += 10)
            for (int x = -80; x <= 80; x += 10)
                scene.Points.Add(new Vector3(x, y, 5f));
        var model = SurfaceModel.Create(modelCloud, new SurfaceModelOptions());
        var matches = SurfaceMatching.FindMatches(model, scene);
        Check("surface matching with clutter finds object", matches.Count >= 1 && matches[0].Score > 0.5f,
            $"matches={matches.Count} score={(matches.Count > 0 ? matches[0].Score : 0f):F3}");
        if (matches.Count > 0)
        {
            var expected = Vector3.Transform(modelCloud.GetCentroid(), truePose);
            var found = Vector3.Transform(modelCloud.GetCentroid(), matches[0].Pose);
            Check("clutter match pose is accurate", Vector3.Distance(expected, found) < 2f,
                $"err={Vector3.Distance(expected, found):F2}");
        }
    }

    private static void DistortionColorAndBilateral_Work()
    {
        var camera = new CameraIntrinsics(300f, 300f, 2f, 2f, 0.2f, 0.05f, 0.001f, -0.001f);
        var p = new Vector3(12f, -7f, 300f);
        var (u, v) = camera.Project(p);
        var back = camera.Unproject(u, v, p.Z);
        Check("distorted projection round-trips", Vector3.Distance(back, p) < 0.2f, $"err={Vector3.Distance(back, p):F3}");

        var depth = new DepthFrame(2, 2, new float[] { 100, 100, 100, 100 });
        var rgb = new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255 };
        var colors = new ColorFrame(2, 2, rgb);
        var cloud = DepthProcessing.ToPointCloud(depth, camera, 1f, colors);
        Check("colour attachment keeps matching colour list", cloud.Colors != null && cloud.Colors.Count == 4
            && cloud.Colors[0].X > 0.99f, $"colors={cloud.Colors?.Count}");

        var d2 = new DepthFrame(3, 3, new float[]
        {
            0, 100, 100,
            100, 100, 150,
            100, 100, 100
        });
        var filtered = DepthProcessing.BilateralFilter(d2, 1, 2f, 30f);
        Check("bilateral filter preserves invalid pixel", filtered.GetDepth(0, 0) <= 0f, $"d={filtered.GetDepth(0, 0)}");
        Check("bilateral filter stays near centre", MathF.Abs(filtered.GetDepth(1, 1) - 100f) < 10f, $"d={filtered.GetDepth(1, 1)}");
    }

    private static void PlaneStatisticsAndPose_Work()
    {
        var cloud = GridCloud(10, 10, 0, 0, 1f);
        for (int i = 0; i < cloud.Count; i++)
        {
            var p = cloud.Points[i];
            p.Z = 25f + ((i % 3) - 1) * 0.2f;
            cloud.Points[i] = p;
        }
        var plane = PlaneFitting.FitLeastSquares(cloud.Points);
        var stats = PlaneFitting.DistanceStatistics(cloud, plane);
        Check("plane distance statistics are small", stats.MaxAbs < 0.5f, $"maxAbs={stats.MaxAbs:F3}");
        var pose = PlaneFitting.CreatePlanePose(plane, new Vector3(5, 5, 25), out var origin);
        var zAxis = Vector3.TransformNormal(Vector3.UnitZ, pose);
        Check("plane pose Z axis is plane normal", MathF.Abs(Vector3.Dot(zAxis, plane.Normal)) > 0.999f, $"dot={Vector3.Dot(zAxis, plane.Normal):F3}");
        Check("plane pose origin lies on plane", plane.Distance(origin) < 1e-3f, $"dist={plane.Distance(origin):F4}");
    }

    private static void PointToPlaneAndMultiView_Work()
    {
        var model = Downsampling.VoxelGrid(DemoData.CreateSteppedModel(), 4f);
        var truePose = Rigid3D.FromEulerDegrees(12f, 25f, -8f, new Vector3(15f, -5f, 20f));
        var scene = model.Transform(truePose);
        var initial = Rigid3D.FromEulerDegrees(14f, 24f, -7f, new Vector3(14f, -4f, 22f));
        var icp = PointCloudRegistration.Icp(model, scene, new IcpOptions
        {
            MaxIterations = 60,
            MaxCorrespondenceDistance = 12f,
            UsePointToPlane = true
        }, initial);
        Check("point-to-plane ICP converges", icp.Fitness > 0.95f, $"fitness={icp.Fitness:F3} rmse={icp.Rmse:F3}");

        var poseBDemo = Rigid3D.FromEulerDegrees(5f, 35f, -5f, new Vector3(-12f, 8f, 6f));
        var poseCDemo = Rigid3D.FromEulerDegrees(-8f, -30f, 12f, new Vector3(10f, -14f, -8f));
        var cloudB = model.Transform(poseBDemo);
        var cloudC = model.Transform(poseCDemo);
        var multi = PointCloudRegistration.RegisterMultiView(new[] { model, cloudB, cloudC }, new IcpOptions
        {
            MaxIterations = 60,
            MaxCorrespondenceDistance = 12f
        });
        Check("multi-view registration returns poses and fused cloud", multi.Poses.Count == 3
            && multi.FusedCloud.Count == model.Count * 3, $"poses={multi.Poses.Count} fused={multi.FusedCloud.Count}");
        Check("multi-view pairs align well", multi.PairResults.Count == 2
            && multi.PairResults[0].Fitness > 0.9f && multi.PairResults[1].Fitness > 0.9f,
            $"fit={(multi.PairResults.Count > 1 ? multi.PairResults[0].Fitness : 0f):F3},{(multi.PairResults.Count > 1 ? multi.PairResults[1].Fitness : 0f):F3}");
        var demoCentroid = model.GetCentroid();
        float errB = Vector3.Distance(
            Vector3.Transform(Vector3.Transform(demoCentroid, poseBDemo), multi.Poses[1]),
            Vector3.Transform(demoCentroid, multi.Poses[0]));
        float errC = Vector3.Distance(
            Vector3.Transform(Vector3.Transform(demoCentroid, poseCDemo), multi.Poses[2]),
            Vector3.Transform(demoCentroid, multi.Poses[0]));
        Check("multi-view poses map each view into the reference frame",
            errB < 1f && errC < 1f, $"errB={errB:F2} errC={errC:F2}");
    }

    private static void MeshProcessingAndIo_Work()
    {
        var single = new TriangleMesh(new List<Vector3> { new(0, 0, 0), new(10, 0, 0), new(0, 10, 0) },
            new List<int> { 0, 1, 2 });
        var filled = MeshProcessing.FillBoundaryHoles(single);
        Check("hole filling closes a boundary loop", filled.TriangleCount == 4 && filled.Vertices.Count == 4,
            $"tris={filled.TriangleCount} verts={filled.Vertices.Count}");
        var smoothed = MeshProcessing.LaplacianSmooth(filled, 2, 0.5f);
        Check("mesh smoothing keeps topology", smoothed.TriangleCount == 4 && smoothed.Vertices.Count == 4,
            $"tris={smoothed.TriangleCount}");
        Check("vertex normals are finite", MeshProcessing.ComputeVertexNormals(filled).Length == 4, "ok");

        string dir = Path.Combine(Path.GetTempPath(), "vpv3d-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var cloud = new PointCloud3D(new List<Vector3> { new(1, 2, 3), new(4, 5, 6) });
            cloud.Colors = new List<Vector3> { new(1, 0, 0), new(0, 1, 0) };
            string ply = Path.Combine(dir, "cloud.ply");
            PointCloudIo.SavePly(cloud, ply);
            Check("PLY export writes header and vertices", File.ReadAllText(ply).Contains("element vertex 2"), "ok");
            string obj = Path.Combine(dir, "mesh.obj");
            MeshIo.SaveObj(filled, obj);
            Check("OBJ export writes faces", File.ReadAllText(obj).Contains("f 1 2 3"), "ok");
            string stl = Path.Combine(dir, "mesh.stl");
            MeshIo.SaveStlBinary(filled, stl);
            Check("binary STL export has expected size", new FileInfo(stl).Length == 84 + 50L * filled.TriangleCount,
                $"size={new FileInfo(stl).Length}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void SurfaceModelSaveLoadAndMultiTemplate_Work()
    {
        var modelCloud = DemoData.CreateSteppedModel();
        var truePose = Rigid3D.FromEulerDegrees(10f, 35f, -8f, new Vector3(15f, -8f, 22f));
        var scene = modelCloud.Transform(truePose);
        var modelA = SurfaceModel.Create(modelCloud, new SurfaceModelOptions());
        string path = Path.Combine(Path.GetTempPath(), "vpv3d-model-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            modelA.SaveToFile(path);
            var loaded = SurfaceModel.LoadFromFile(path);
            Check("surface model save/load preserves sizes",
                loaded.SampledPointCount == modelA.SampledPointCount && loaded.KeyPointCount == modelA.KeyPointCount,
                $"sampled={loaded.SampledPointCount} keys={loaded.KeyPointCount}");
            var matches = SurfaceMatching.FindMatches(loaded, scene);
            Check("loaded surface model still matches", matches.Count > 0 && matches[0].Score > 0.6f,
                $"matches={matches.Count} score={(matches.Count > 0 ? matches[0].Score : 0f):F3}");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }

        var reduced = new List<Vector3>();
        foreach (var p in modelCloud.Points) if (p.X < 10f) reduced.Add(p);
        var modelB = SurfaceModel.Create(new PointCloud3D(reduced), new SurfaceModelOptions());
        var results = SurfaceMatching.FindMatches(new[] { modelB, modelA }, scene);
        Check("multi-template matching picks the right model", results.Count > 0 && results[0].ModelIndex == 1,
            $"count={results.Count} best={((results.Count > 0) ? results[0].ModelIndex : -1)} score={(results.Count > 0 ? results[0].Match.Score : 0f):F3}");
    }

    private static void ImplicitAndFeatureAlign_Work()
    {
        var points = new List<Vector3>();
        int rings = 14, segments = 24;
        float radius = 20f;
        for (int r = 1; r < rings; r++)
        {
            float phi = MathF.PI * r / rings;
            for (int s = 0; s < segments; s++)
            {
                float theta = 2f * MathF.PI * s / segments;
                points.Add(new Vector3(radius * MathF.Sin(phi) * MathF.Cos(theta), radius * MathF.Cos(phi),
                    radius * MathF.Sin(phi) * MathF.Sin(theta)));
            }
        }
        var sphere = new PointCloud3D(points);
        var mesh = ImplicitReconstruction.TriangulateImplicit(sphere, 28, 10);
        double area = mesh.SurfaceArea();
        double expected = 4.0 * Math.PI * radius * radius;
        Check("implicit surface reconstruction creates mesh", mesh.TriangleCount > 100 && mesh.Vertices.Count > 40,
            $"tris={mesh.TriangleCount} verts={mesh.Vertices.Count}");
        Check("implicit sphere area is plausible", area > expected * 0.65 && area < expected * 1.6,
            $"area={area:F0} expected={expected:F0}");
        var implicitBounds = BoundingBox3D.FromPoints(mesh.Vertices);
        Check("implicit sphere bounds match radius", mesh.Vertices.Count > 0 &&
            implicitBounds.Size.X > 34f && implicitBounds.Size.X < 52f, $"size={implicitBounds.Size}");

        var model = Downsampling.VoxelGrid(DemoData.CreateSteppedModel(), 4f);
        var truePose = Rigid3D.FromEulerDegrees(8f, 40f, -5f, new Vector3(12f, -6f, 18f));
        var scene = model.Transform(truePose);
        bool ok = PointCloudRegistration.AlignByFeatures(model, scene, new SurfaceModelOptions(), out var pose);
        var expectedCentroid = Vector3.Transform(model.GetCentroid(), truePose);
        var found = Vector3.Transform(model.GetCentroid(), pose);
        Check("feature-based coarse registration finds pose", ok && Vector3.Distance(expectedCentroid, found) < 2f,
            $"ok={ok} err={Vector3.Distance(expectedCentroid, found):F2}");
    }

    private static void DemoScene_Pipeline_ProducesFourClusters()
    {
        var (depth, camera) = DemoData.CreateDemoScene();
        var cloud = DepthProcessing.ToPointCloud(depth, camera);
        Check("demo scene converts to cloud", cloud.Count == depth.Width * depth.Height, $"points={cloud.Count}");
        var clusters = Clustering.Euclidean(cloud, 5f, 20);
        Check("demo scene splits into floor plus three objects", clusters.Count == 4, $"clusters={clusters.Count}");
    }
}
