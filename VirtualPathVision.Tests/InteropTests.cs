using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using OpenCvSharp;
using VirtualPathVision.AI;
using VirtualPathVision.Components;
using VirtualPathVision.Industrial;
using VirtualPathVision.Vision3D;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Tests for standards/interop additions: stream URL + replay, recording
    /// formats, Modbus 32-bit layouts, OPC UA security config, AI manifests,
    /// 3D import/export and camera calibration YAML.
    /// </summary>
    internal static class InteropTests
    {
        private static int _passed;
        private static int _failed;

        private static void Check(string name, bool condition, string detail = "")
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine($"  PASS  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
            else
            {
                _failed++;
                Console.WriteLine($"  FAIL  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
        }

        public static int Run()
        {
            Console.WriteLine("=== standards & interop tests ===");
            _passed = 0;
            _failed = 0;

            VideoStreamUrl_SupportsFullUrlsAndSchemes();
            ImageSequence_EnumeratesSupportedFormatsSorted();
            RecordingFormat_SelectsCodecsByExtension();
            Modbus32_AllRegisterOrdersRoundTrip();
            OpcUaSecurity_ConfigAndValidation();
            ModelManifest_LoadsLabelsAndValidates();
            Ply_RoundTripAndBinary();
            Pcd_RoundTripAndBinary();
            Mesh_ObjAndStlRoundTrip();
            CameraCalibration_WritesOpenCvAndRosYaml();

            Console.WriteLine($"=== interop tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        private static void VideoStreamUrl_SupportsFullUrlsAndSchemes()
        {
            Check("stream: full rtsp URL detected",
                VideoStreamUrl.TryGetFullUrl(
                    "rtsp://admin:p%40ss@192.168.1.64:554/Streaming/Channels/101", out string full) &&
                full.StartsWith("rtsp://", StringComparison.Ordinal));
            Check("stream: rejects non-stream schemes",
                !VideoStreamUrl.TryGetFullUrl("file:///c:/video.mp4", out _) &&
                !VideoStreamUrl.TryGetFullUrl("ftp://host/x", out _) &&
                !VideoStreamUrl.TryGetFullUrl("not a url", out _));
            Check("stream: builds rtsp scheme with host/port/path",
                VideoStreamUrl.Build("rtsp", "192.168.1.10", "554", "/cam1") ==
                "rtsp://192.168.1.10:554/cam1");
            Check("stream: adds leading slash to path",
                VideoStreamUrl.Build("http", "127.0.0.1", "8080", "cam1") ==
                "http://127.0.0.1:8080/cam1");
            Check("stream: host field may be a full URL",
                VideoStreamUrl.Build("http", "rtsp://10.0.0.5/live", "554", "/cam1") ==
                "rtsp://10.0.0.5/live");
            Check("stream: path field may be a full URL",
                VideoStreamUrl.Build("http", "127.0.0.1", "8080", "rtsp://10.0.0.6/stream") ==
                "rtsp://10.0.0.6/stream");
            Check("stream: explicit host:port is not doubled",
                VideoStreamUrl.Build("http", "192.168.1.20:8081", "8080", "cam") ==
                "http://192.168.1.20:8081/cam");
            Check("stream: empty host returns empty",
                VideoStreamUrl.Build("http", "", "8080", "/cam1") == "");
        }

        private static void ImageSequence_EnumeratesSupportedFormatsSorted()
        {
            string dir = Path.Combine(Path.GetTempPath(), "vpv-tests", $"seq-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                foreach (string name in new[] { "b.png", "a.JPG", "c.txt", "d.webp", "e.tif" })
                    File.WriteAllBytes(Path.Combine(dir, name), new byte[] { 1 });
                var files = ImageSequenceReplay.Enumerate(dir).Select(Path.GetFileName).ToArray();
                Check("replay: enumerates supported images sorted by name",
                    files.SequenceEqual(new[] { "a.JPG", "b.png", "d.webp", "e.tif" }),
                    string.Join(",", files));
                Check("replay: extension checks are case-insensitive",
                    ImageSequenceReplay.IsSupportedImage("X.PNG") &&
                    ImageSequenceReplay.IsSupportedImage("x.jpeg") &&
                    !ImageSequenceReplay.IsSupportedImage("x.gif") &&
                    !ImageSequenceReplay.IsSupportedImage("x.txt"));
                Check("replay: missing directory returns empty",
                    ImageSequenceReplay.Enumerate(Path.Combine(dir, "missing")).Count == 0);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void RecordingFormat_SelectsCodecsByExtension()
        {
            var mp4 = RecordingFormat.CodecCandidates("recording.mp4");
            Check("record: mp4 prefers H.264 then mp4v then MJPG",
                mp4.SequenceEqual(new[] { "avc1", "mp4v", "MJPG" }), string.Join(",", mp4));
            var avi = RecordingFormat.CodecCandidates("recording.AVI");
            Check("record: avi uses MJPG then XVID", avi.SequenceEqual(new[] { "MJPG", "XVID" }),
                string.Join(",", avi));
            Check("record: unknown extension falls back to MJPG",
                RecordingFormat.CodecCandidates("x.bin").SequenceEqual(new[] { "MJPG" }));
            Check("record: mp4 falls back to avi path",
                RecordingFormat.FallbackAviPath("C:/v/rec.mp4") == "C:\\v\\rec.avi" ||
                RecordingFormat.FallbackAviPath("C:/v/rec.mp4") == "C:/v/rec.avi",
                RecordingFormat.FallbackAviPath("C:/v/rec.mp4") ?? "<null>");
            Check("record: avi needs no fallback", RecordingFormat.FallbackAviPath("rec.avi") == null);
        }

        private static void Modbus32_AllRegisterOrdersRoundTrip()
        {
            const uint value = 0x12345678;
            Check("modbus32: ABCD split",
                ModbusRegisterCodec.Split(value, ModbusRegisterOrder.BigEndian)
                    .SequenceEqual(new ushort[] { 0x1234, 0x5678 }));
            Check("modbus32: BADC split",
                ModbusRegisterCodec.Split(value, ModbusRegisterOrder.BigEndianByteSwap)
                    .SequenceEqual(new ushort[] { 0x3412, 0x7856 }));
            Check("modbus32: CDAB split",
                ModbusRegisterCodec.Split(value, ModbusRegisterOrder.LittleEndianByteSwap)
                    .SequenceEqual(new ushort[] { 0x5678, 0x1234 }));
            Check("modbus32: DCBA split",
                ModbusRegisterCodec.Split(value, ModbusRegisterOrder.LittleEndian)
                    .SequenceEqual(new ushort[] { 0x7856, 0x3412 }));

            bool roundTrips = true;
            foreach (ModbusRegisterOrder order in Enum.GetValues(typeof(ModbusRegisterOrder)))
            {
                ushort[] w = ModbusRegisterCodec.Split(value, order);
                roundTrips &= ModbusRegisterCodec.Combine(w[0], w[1], order) == value;
                ushort[] neg = ModbusRegisterCodec.SplitInt32(-123456, order);
                roundTrips &= ModbusRegisterCodec.CombineInt32(neg[0], neg[1], order) == -123456;
                ushort[] flt = ModbusRegisterCodec.SplitFloat32(12.5f, order);
                roundTrips &= Math.Abs(ModbusRegisterCodec.CombineFloat32(flt[0], flt[1], order) - 12.5f) < 1e-6f;
            }
            Check("modbus32: uint/int32/float round-trip in all orders", roundTrips);
            Check("modbus32: order parser accepts codes and names",
                ModbusRegisterCodec.ParseOrder("cdab") == ModbusRegisterOrder.LittleEndianByteSwap &&
                ModbusRegisterCodec.ParseOrder("DCBA") == ModbusRegisterOrder.LittleEndian &&
                ModbusRegisterCodec.ParseOrder("byteswap") == ModbusRegisterOrder.BigEndianByteSwap &&
                ModbusRegisterCodec.ParseOrder("") == ModbusRegisterOrder.BigEndian);
        }

        private static void OpcUaSecurity_ConfigAndValidation()
        {
            using var driver = new OpcUaDriver("opc.tcp://127.0.0.1:4840");
            Check("opcua: defaults to no auth and None security",
                !driver.HasCredentials && driver.SecurityPolicy == "None" && driver.SecurityMode == "None");
            driver.ConfigureSecurity("operator", "secret", "basic256sha256", "signandencrypt");
            Check("opcua: configures username/password and security",
                driver.HasCredentials && driver.SecurityPolicy == "Basic256Sha256" &&
                driver.SecurityMode == "SignAndEncrypt",
                $"{driver.SecurityPolicy}/{driver.SecurityMode}");

            bool userOnly = false;
            try { driver.ConfigureSecurity("operator", ""); } catch (ArgumentException) { userOnly = true; }
            Check("opcua: username without password rejected", userOnly);

            bool badPolicy = false;
            try { driver.ConfigureSecurity(null, null, "NoSuchPolicy", "None"); }
            catch (ArgumentException) { badPolicy = true; }
            Check("opcua: unknown security policy rejected", badPolicy);

            bool badMode = false;
            try { driver.ConfigureSecurity(null, null, "None", "InvalidMode"); }
            catch (ArgumentException) { badMode = true; }
            Check("opcua: unknown security mode rejected", badMode);
            Check("opcua: password is not exposed as a public property",
                typeof(OpcUaDriver).GetProperties().All(p => !p.Name.Contains("Password", StringComparison.Ordinal)));
        }

        private static void ModelManifest_LoadsLabelsAndValidates()
        {
            string dir = Path.Combine(Path.GetTempPath(), "vpv-tests", $"model-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string model = Path.Combine(dir, "defect.onnx");
                File.WriteAllBytes(model, new byte[] { 0 });
                string sidecar = Path.Combine(dir, "defect.onnx.json");
                File.WriteAllText(sidecar, JsonSerializer.Serialize(new
                {
                    classNames = new[] { "scratch", "dent" },
                    inputSize = 960,
                    confidenceThreshold = 0.35,
                    nmsThreshold = 0.55
                }));
                var manifest = YoloModelManifest.TryLoad(model, out string? error);
                Check("manifest: sidecar found next to model", manifest != null && error == null, error ?? "");
                Check("manifest: labels, input size and thresholds parsed",
                    manifest != null && manifest.ResolveClassNames()!.SequenceEqual(new[] { "scratch", "dent" }) &&
                    manifest.ResolveInputSize() == new OpenCvSharp.Size(960, 960) &&
                    Math.Abs((manifest.ConfidenceThreshold ?? 0) - 0.35f) < 1e-6 &&
                    Math.Abs((manifest.NmsThreshold ?? 0) - 0.55f) < 1e-6);

                File.Delete(sidecar);
                string alt = Path.Combine(dir, "defect.manifest.json");
                File.WriteAllText(alt, "{\"names\":{\"1\":\"crack\",\"0\":\"stain\"},\"inputWidth\":640,\"inputHeight\":480}");
                var altManifest = YoloModelManifest.TryLoad(model, out error);
                Check("manifest: names map resolved to ordered labels",
                    altManifest != null && altManifest.ResolveClassNames()!.SequenceEqual(new[] { "stain", "crack" }),
                    string.Join(",", altManifest?.ResolveClassNames() ?? Array.Empty<string>()));
                Check("manifest: rectangular input size supported",
                    altManifest?.ResolveInputSize() == new OpenCvSharp.Size(640, 480));

                File.WriteAllText(alt, "{ broken json");
                var bad = YoloModelManifest.TryLoad(model, out error);
                Check("manifest: invalid JSON returns null with error",
                    bad == null && !string.IsNullOrEmpty(error), error ?? "<null>");

                File.Delete(alt);
                var missing = YoloModelManifest.TryLoad(model, out error);
                Check("manifest: missing sidecar is not an error", missing == null && error == null);

                Check("manifest: backend/target string mapping",
                    YoloDetectionComponent.ParseBackend("CUDA").ToString() == "CUDA" &&
                    YoloDetectionComponent.ParseBackend("openvino").ToString() == "INFERENCE_ENGINE" &&
                    YoloDetectionComponent.ParseBackend(null).ToString() == "OPENCV" &&
                    YoloDetectionComponent.ParseTarget("CUDA_FP16").ToString() == "CUDA_FP16" &&
                    YoloDetectionComponent.ParseTarget("nope").ToString() == "CPU");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void Ply_RoundTripAndBinary()
        {
            string dir = Path.Combine(Path.GetTempPath(), "vpv-tests", $"ply-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                var cloud = new PointCloud3D(
                    new List<Vector3> { new(1.5f, -2.25f, 3f), new(4f, 5f, -6f) },
                    new List<Vector3> { new(1f, 0f, 0f), new(0.25f, 0.5f, 0.75f) });
                string path = Path.Combine(dir, "cloud.ply");
                PointCloudIo.SavePly(cloud, path);
                var loaded = PointCloudIo.LoadPly(path);
                Check("ply: ASCII round-trip points and colors",
                    loaded.Count == 2 &&
                    Vector3.Distance(loaded.Points[0], cloud.Points[0]) < 1e-4f &&
                    Vector3.Distance(loaded.Points[1], cloud.Points[1]) < 1e-4f &&
                    loaded.Colors != null &&
                    Math.Abs(loaded.Colors[0].X - 1f) < 0.01f &&
                    Math.Abs(loaded.Colors[1].Y - 0.5f) < 0.01f,
                    $"count={loaded.Count}");

                // Hand-written binary little-endian PLY: 2 vertices x,y,z,red,green,blue.
                string header =
                    "ply\nformat binary_little_endian 1.0\n" +
                    "element vertex 2\n" +
                    "property float x\nproperty float y\nproperty float z\n" +
                    "property uchar red\nproperty uchar green\nproperty uchar blue\n" +
                    "end_header\n";
                using var ms = new MemoryStream();
                byte[] h = Encoding.ASCII.GetBytes(header);
                ms.Write(h, 0, h.Length);
                using (var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
                {
                    bw.Write(1f); bw.Write(2f); bw.Write(3f); bw.Write((byte)255); bw.Write((byte)128); bw.Write((byte)0);
                    bw.Write(-4f); bw.Write(-5f); bw.Write(-6f); bw.Write((byte)0); bw.Write((byte)64); bw.Write((byte)255);
                }
                string binaryPath = Path.Combine(dir, "binary.ply");
                File.WriteAllBytes(binaryPath, ms.ToArray());
                var binary = PointCloudIo.LoadPly(binaryPath);
                Check("ply: binary little-endian parsed with colors",
                    binary.Count == 2 &&
                    binary.Points[0] == new Vector3(1f, 2f, 3f) &&
                    binary.Points[1] == new Vector3(-4f, -5f, -6f) &&
                    binary.Colors != null &&
                    Math.Abs(binary.Colors[0].Y - 128f / 255f) < 0.01f &&
                    Math.Abs(binary.Colors[1].Z - 1f) < 0.01f,
                    $"count={binary.Count}");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void Pcd_RoundTripAndBinary()
        {
            string dir = Path.Combine(Path.GetTempPath(), "vpv-tests", $"pcd-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                var cloud = new PointCloud3D(
                    new List<Vector3> { new(0.5f, 1.5f, 2.5f), new(-3f, 4f, 5f) },
                    new List<Vector3> { new(1f, 0f, 0f), new(0f, 0.5f, 1f) });
                string path = Path.Combine(dir, "cloud.pcd");
                PointCloudIo.SavePcd(cloud, path);
                string header = File.ReadAllText(path);
                Check("pcd: header uses standard fields and ascii",
                    header.Contains("FIELDS x y z rgb") && header.Contains("DATA ascii") &&
                    header.Contains("POINTS 2"));
                var loaded = PointCloudIo.LoadPcd(path);
                Check("pcd: ASCII round-trip points and packed rgb",
                    loaded.Count == 2 &&
                    Vector3.Distance(loaded.Points[0], cloud.Points[0]) < 1e-5f &&
                    Vector3.Distance(loaded.Points[1], cloud.Points[1]) < 1e-5f &&
                    loaded.Colors != null &&
                    Math.Abs(loaded.Colors[0].X - 1f) < 0.01f &&
                    Math.Abs(loaded.Colors[1].Y - 0.5f) < 0.01f,
                    $"count={loaded.Count}");

                // Binary PCD: 1 point x y z rgb (packed 0xFF8040).
                string headerText =
                    "# .PCD v0.7 - Point Cloud Data file format\n" +
                    "VERSION 0.7\nFIELDS x y z rgb\nSIZE 4 4 4 4\nTYPE F F F F\nCOUNT 1 1 1 1\n" +
                    "WIDTH 1\nHEIGHT 1\nVIEWPOINT 0 0 0 1 0 0 0\nPOINTS 1\nDATA binary\n";
                using var ms = new MemoryStream();
                byte[] h = Encoding.ASCII.GetBytes(headerText);
                ms.Write(h, 0, h.Length);
                using (var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
                {
                    bw.Write(7.25f); bw.Write(8.5f); bw.Write(9.75f);
                    int packed = (0xFF << 16) | (0x80 << 8) | 0x40;
                    bw.Write(BitConverter.Int32BitsToSingle(packed));
                }
                string binaryPath = Path.Combine(dir, "binary.pcd");
                File.WriteAllBytes(binaryPath, ms.ToArray());
                var binary = PointCloudIo.LoadPcd(binaryPath);
                Check("pcd: binary little-endian parsed with rgb",
                    binary.Count == 1 &&
                    binary.Points[0] == new Vector3(7.25f, 8.5f, 9.75f) &&
                    binary.Colors != null &&
                    Math.Abs(binary.Colors[0].X - 1f) < 0.01f &&
                    Math.Abs(binary.Colors[0].Y - 128f / 255f) < 0.01f &&
                    Math.Abs(binary.Colors[0].Z - 64f / 255f) < 0.01f,
                    $"count={binary.Count}");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void Mesh_ObjAndStlRoundTrip()
        {
            string dir = Path.Combine(Path.GetTempPath(), "vpv-tests", $"mesh-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                var mesh = new TriangleMesh(
                    new List<Vector3> { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1) },
                    new List<int> { 0, 1, 2, 0, 1, 3 });

                string objPath = Path.Combine(dir, "mesh.obj");
                MeshIo.SaveObj(mesh, objPath);
                var obj = MeshIo.LoadObj(objPath);
                Check("obj: save/load round-trip",
                    obj.Vertices.Count == 4 && obj.TriangleCount == 2, $"v={obj.Vertices.Count} t={obj.TriangleCount}");

                string quadPath = Path.Combine(dir, "quad.obj");
                File.WriteAllText(quadPath,
                    "# quad\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nf 1/1 2/1 3/1 4/1\n");
                var quad = MeshIo.LoadObj(quadPath);
                Check("obj: quad fan-triangulated and slash indices parsed",
                    quad.Vertices.Count == 4 && quad.TriangleCount == 2,
                    $"v={quad.Vertices.Count} t={quad.TriangleCount}");

                string stlPath = Path.Combine(dir, "mesh.stl");
                MeshIo.SaveStlBinary(mesh, stlPath);
                var stl = MeshIo.LoadStl(stlPath);
                Check("stl: binary save/load round-trip",
                    stl.Vertices.Count == 4 && stl.TriangleCount == 2,
                    $"v={stl.Vertices.Count} t={stl.TriangleCount}");

                string asciiStl = Path.Combine(dir, "ascii.stl");
                File.WriteAllText(asciiStl,
                    "solid test\nfacet normal 0 0 1\n outer loop\n" +
                    "  vertex 0 0 0\n  vertex 1 0 0\n  vertex 0 1 0\n" +
                    " endloop\nendfacet\nendsolid test\n");
                var ascii = MeshIo.LoadStl(asciiStl);
                Check("stl: ASCII parsed into triangle",
                    ascii.Vertices.Count == 3 && ascii.TriangleCount == 1,
                    $"v={ascii.Vertices.Count} t={ascii.TriangleCount}");

                var cloud = MeshIo.ToPointCloud(mesh);
                Check("mesh: converts to point cloud vertices", cloud.Count == 4);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void CameraCalibration_WritesOpenCvAndRosYaml()
        {
            var camera = new CameraIntrinsics(512.5f, 510.25f, 640f, 360f, -0.1f, 0.02f, 0.001f, -0.002f);
            string cv = CameraCalibrationIo.ToOpenCvYaml(camera, 1280, 720);
            Check("calib: OpenCV YAML header and matrix values",
                cv.StartsWith("%YAML:1.0", StringComparison.Ordinal) &&
                cv.Contains("image_width: 1280") &&
                cv.Contains("camera_matrix: !!opencv-matrix") &&
                cv.Contains("512.5") && cv.Contains("510.25") && cv.Contains("-0.1"));
            string ros = CameraCalibrationIo.ToRosCameraInfoYaml(camera, 1280, 720, "line1_cam");
            Check("calib: ROS camera_info fields",
                ros.Contains("camera_name: line1_cam") &&
                ros.Contains("distortion_model: plumb_bob") &&
                ros.Contains("projection_matrix:") &&
                ros.Contains("image_height: 720"));

            string dir = Path.Combine(Path.GetTempPath(), "vpv-tests", $"calib-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string cvPath = Path.Combine(dir, "intrinsics.yml");
                string rosPath = Path.Combine(dir, "camera_info.yaml");
                CameraCalibrationIo.SaveOpenCvYaml(cvPath, camera, 1280, 720);
                CameraCalibrationIo.SaveRosCameraInfoYaml(rosPath, camera, 1280, 720);
                Check("calib: files saved", File.Exists(cvPath) && File.Exists(rosPath));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
