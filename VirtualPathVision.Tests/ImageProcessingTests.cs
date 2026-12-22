using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCvSharp;
using VirtualPathVision.Components;
using VirtualPathVision.Inspection;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// 经典图像处理组件（形状/颜色/特征/模板/条码/人脸/边缘）的精度回归测试。
    /// 全部使用合成图或仓库内测试素材，不需要摄像头或网络。
    /// </summary>
    internal static class ImageProcessingTests
    {
        private static int _failures;

        public static int Run()
        {
            Console.WriteLine("=== image processing tests ===");

            ShapeDetection_ClassifiesBasicShapes();
            ColorDetection_CoversHueRangeAndCustomWrap();
            FeatureMatch_VerifiesHomographyInliersAndRejectsFalsePositives();
            BarcodeDetection_DecodesSmallAndRotatedCodes();
            FaceDetection_RespectsMinFaceSize();
            ImageProcessing_SobelMagnitudeIsOrientationIndependent();
            ImageProcessing_ColorAwareEdgesSeeLowContrastShapes();

            Console.WriteLine(_failures == 0
                ? "=== image processing tests: all passed ==="
                : $"=== image processing tests: {_failures} failure(s) ===");
            return _failures == 0 ? 0 : 1;
        }

        private static void ShapeDetection_ClassifiesBasicShapes()
        {
            var component = new ShapeDetectionComponent();
            string circle = Label("ShapeCircle");
            string rect = Label("ShapeRect");
            string triangle = Label("ShapeTriangle");
            string pentagon = Label("ShapePentagon");
            string polygon = Label("ShapePolygon");

            void Expect(string name, Action<Mat> draw, string expected)
            {
                using var image = new Mat(480, 640, MatType.CV_8UC1, Scalar.All(0));
                draw(image);
                using var result = component.Detect(image, out int count, out string summary);
                Check($"{name} → {expected}",
                    count == 1 && summary == $"{expected}x1",
                    $"count={count} summary={summary}");
            }

            // 旧实现以"顶点数 > 8"判圆，但 0.03 周长的多边形逼近会把圆简化成 8 个顶点，
            // 圆因此总被归到"多边形"。
            Expect("圆形 r60", g => Cv2.Circle(g, new Point(320, 240), 60, Scalar.All(255), -1), circle);
            Expect("小圆 r20", g => Cv2.Circle(g, new Point(320, 240), 20, Scalar.All(255), -1), circle);
            Expect("正方形", g => Cv2.Rectangle(g, new Rect(260, 180, 120, 120), Scalar.All(255), -1), rect);
            Expect("长方形", g => Cv2.Rectangle(g, new Rect(240, 195, 160, 90), Scalar.All(255), -1), rect);
            Expect("旋转正方形", g => Cv2.FillConvexPoly(g,
                new[] { new Point(320, 170), new Point(390, 240), new Point(320, 310), new Point(250, 240) },
                Scalar.All(255)), rect);
            Expect("圆角矩形", g =>
            {
                Cv2.Rectangle(g, new Rect(280, 180, 80, 120), Scalar.All(255), -1);
                Cv2.Rectangle(g, new Rect(260, 200, 120, 80), Scalar.All(255), -1);
                foreach (var c in new[] { new Point(280, 200), new Point(360, 200), new Point(280, 280), new Point(360, 280) })
                    Cv2.Circle(g, c, 20, Scalar.All(255), -1);
            }, rect);
            Expect("三角形", g => Cv2.FillConvexPoly(g,
                new[] { new Point(320, 160), new Point(420, 320), new Point(220, 320) }, Scalar.All(255)), triangle);
            Expect("五边形", g =>
            {
                var pts = Enumerable.Range(0, 5).Select(i => new Point(
                    (int)(320 + 80 * Math.Cos(-Math.PI / 2 + i * 2 * Math.PI / 5)),
                    (int)(240 + 80 * Math.Sin(-Math.PI / 2 + i * 2 * Math.PI / 5)))).ToArray();
                Cv2.FillConvexPoly(g, pts, Scalar.All(255));
            }, pentagon);
            Expect("六边形", g =>
            {
                var pts = Enumerable.Range(0, 6).Select(i => new Point(
                    (int)(320 + 80 * Math.Cos(i * Math.PI / 3)),
                    (int)(240 + 80 * Math.Sin(i * Math.PI / 3)))).ToArray();
                Cv2.FillConvexPoly(g, pts, Scalar.All(255));
            }, polygon);
            // 椭圆与正八边形都不能被"圆度/圆度比"误判为圆
            Expect("椭圆", g => Cv2.Ellipse(g, new Point(320, 240), new Size(80, 60), 0, 0, 360, Scalar.All(255), -1), polygon);
            Expect("正八边形", g =>
            {
                var pts = Enumerable.Range(0, 8).Select(i => new Point(
                    (int)(320 + 80 * Math.Cos(i * Math.PI / 4 + Math.PI / 8)),
                    (int)(240 + 80 * Math.Sin(i * Math.PI / 4 + Math.PI / 8)))).ToArray();
                Cv2.FillConvexPoly(g, pts, Scalar.All(255));
            }, polygon);

            // 彩色场景回归：形状带颜色、背景含装饰线与文字/二维码；颜色感知边缘 + 孔洞轮廓 + 内部密度过滤
            using var scene = Cv2.ImRead(RepoFile("TestImages", "test_scene.png"));
            if (!scene.Empty())
            {
                using var result = component.Detect(scene, out int count, out string summary);
                Check("彩色场景只识别 8 个几何目标", count == 8, $"count={count} summary={summary}");
                Check("彩色场景圆形 x2", summary.Contains($"{circle}x2"), summary);
                Check("彩色场景矩形 x2", summary.Contains($"{rect}x2"), summary);
                Check("彩色场景三角形 x1", summary.Contains($"{triangle}x1"), summary);
                Check("彩色场景多边形 x3（椭圆/六边形/星形）", summary.Contains($"{polygon}x3"), summary);
            }
        }

        private static void ColorDetection_CoversHueRangeAndCustomWrap()
        {
            var component = new ColorDetectionComponent();
            var gray = new Scalar(128, 128, 128);

            Mat ColoredDot(int hue)
            {
                var m = new Mat(480, 640, MatType.CV_8UC3, gray);
                Cv2.Circle(m, new Point(320, 240), 40, HsvToBgr(hue, 220, 220), -1);
                return m;
            }

            // 旧实现 Green 从 H=40 开始、Yellow 到 H=35 结束，H=36~39 的黄绿色落在空档里
            component.Target = ColorDetectionComponent.TargetColor.Green;
            using (var img = ColoredDot(37))
            {
                var detections = new List<ColorDetectionComponent.Detection>();
                using var result = component.Detect(img, detections, out int count);
                Check("黄绿色 H=37 归入绿色", count == 1, $"count={count}");
                Check("绿色目标定位居中",
                    detections.Count == 1
                    && Math.Abs(detections[0].CenterX - 320) <= 3
                    && Math.Abs(detections[0].CenterY - 240) <= 3,
                    detections.Count == 0 ? "no detection"
                        : $"center=({detections[0].CenterX:F1},{detections[0].CenterY:F1})");
            }

            component.Target = ColorDetectionComponent.TargetColor.Yellow;
            using (var img = ColoredDot(37))
            using (component.Detect(img, out int count))
                Check("黄绿色 H=37 不误归黄色", count == 0, $"count={count}");

            using (var img = ColoredDot(27))
            {
                component.Target = ColorDetectionComponent.TargetColor.Yellow;
                using (component.Detect(img, out int y)) Check("黄色 H=27 归入黄色", y == 1, $"count={y}");
                component.Target = ColorDetectionComponent.TargetColor.Green;
                using (component.Detect(img, out int g)) Check("黄色 H=27 不误归绿色", g == 0, $"count={g}");
            }

            // 红色跨 0/179 色环接缝，两段范围必须合并
            component.Target = ColorDetectionComponent.TargetColor.Red;
            using (var img = ColoredDot(172))
            using (component.Detect(img, out int r))
                Check("红色 H=172 归入红色", r == 1, $"count={r}");

            // 自定义取色在接缝附近同样要环绕匹配
            component.Target = ColorDetectionComponent.TargetColor.Custom;
            component.SetCustomRange(177, 200, 200);
            using (var img = ColoredDot(2))
            using (component.Detect(img, out int wrapHit))
                Check("自定义色环绕匹配 H=2（中心 H=177）", wrapHit == 1, $"count={wrapHit}");
            using (var img = ColoredDot(90))
            using (component.Detect(img, out int wrapMiss))
                Check("自定义色不匹配无关色相 H=90", wrapMiss == 0, $"count={wrapMiss}");
        }

        private static void FeatureMatch_VerifiesHomographyInliersAndRejectsFalsePositives()
        {
            string dir = Path.Combine(Path.GetTempPath(), "vpv-tests", $"imgproc-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            string templatePath = Path.Combine(dir, "template.png");

            try
            {
                using (var template = MakeTexture(new Size(220, 180), seed: 42))
                    Cv2.ImWrite(templatePath, template);

                using var matcher = new FeatureMatchComponent();
                Check("特征模板加载成功", matcher.LoadTemplate(templatePath), templatePath);

                // 正例：模板原位粘贴
                using var exact = new Mat(480, 640, MatType.CV_8UC3, Scalar.All(0));
                using (var template = MakeTexture(new Size(220, 180), seed: 42))
                using (var roi = new Mat(exact, new Rect(210, 150, 220, 180)))
                    template.CopyTo(roi);
                using (var gray = new Mat())
                {
                    Cv2.CvtColor(exact, gray, ColorConversionCodes.BGR2GRAY);
                    using var result = matcher.Match(gray, out int matches);
                    Check("原位模板匹配内点充足", matches >= 50, $"matches={matches}");
                    Check("原位模板绘制绿色定位框", CountColoredPixels(result) > 50,
                        $"colored={CountColoredPixels(result)}");
                }

                // 正例：旋转 25° + 缩放 0.8，仍应有足够 RANSAC 内点
                using var rotated = new Mat(480, 640, MatType.CV_8UC3, Scalar.All(0));
                using (var template = MakeTexture(new Size(220, 180), seed: 42))
                using (var rot = Cv2.GetRotationMatrix2D(new Point2f(110, 90), 25, 0.8))
                {
                    rot.Set(0, 2, rot.At<double>(0, 2) + 210 + 22);
                    rot.Set(1, 2, rot.At<double>(1, 2) + 150 + 18);
                    Cv2.WarpAffine(template, rotated, rot, rotated.Size(),
                        InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));
                }
                using (var gray = new Mat())
                {
                    Cv2.CvtColor(rotated, gray, ColorConversionCodes.BGR2GRAY);
                    using var result = matcher.Match(gray, out int matches);
                    Check("旋转缩放模板匹配内点充足", matches >= 20, $"matches={matches}");
                    Check("旋转缩放模板绘制定位框", CountColoredPixels(result) > 50,
                        $"colored={CountColoredPixels(result)}");
                }

                // 负例：seed=160 的无关纹理能产生 9 个比率测试匹配，但 RANSAC 只有 4 个内点；
                // 旧实现只检查比率匹配数 >= 8，会把畸形四边形画出来。
                using (var unrelated = MakeTexture(new Size(640, 480), seed: 160))
                using (var gray = new Mat())
                {
                    Cv2.CvtColor(unrelated, gray, ColorConversionCodes.BGR2GRAY);
                    using var result = matcher.Match(gray, out int matches);
                    Check("无关纹理场景内点不足不定位",
                        matches < 8 && CountColoredPixels(result) == 0,
                        $"matches={matches} colored={CountColoredPixels(result)}");
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void BarcodeDetection_DecodesSmallAndRotatedCodes()
        {
            const string expectedQr = "https://github.com/virtual-path/virtual-path-vision";
            const string expected1D = "OPENCV5";

            using var qr = Cv2.ImRead(RepoFile("TestImages", "template_qr.png"));
            Check("二维码素材可读取", !qr.Empty(), "TestImages/template_qr.png");
            if (qr.Empty()) return;

            Check("常规二维码解码", DecodeBarcode(qr) == expectedQr, "template_qr.png");

            using (var inverted = new Mat())
            {
                Cv2.BitwiseNot(qr, inverted);
                Check("反色二维码解码", DecodeBarcode(inverted) == expectedQr, "inverted QR");
            }

            // 48px 小码在 640×480 帧里直接解码会失败，需要 2× 上采样兜底
            using (var canvas = new Mat(480, 640, MatType.CV_8UC3, new Scalar(60, 60, 60)))
            using (var small = new Mat())
            {
                Cv2.Resize(qr, small, new Size(48, 48), 0, 0, InterpolationFlags.Area);
                using (var roi = new Mat(canvas, new Rect(100, 100, 48, 48)))
                    small.CopyTo(roi);
                Check("48px 小二维码解码（2× 上采样）", DecodeBarcode(canvas) == expectedQr, "small QR");
            }

            using var scene = Cv2.ImRead(RepoFile("TestImages", "test_scene.png"));
            if (scene.Empty() || scene.Width < 1260 || scene.Height < 335)
            {
                Check("条码测试场景可读取", false, scene.Empty() ? "empty" : $"{scene.Width}x{scene.Height}");
            }
            else
            {
                using var oneD = new Mat(scene, new Rect(1060, 225, 200, 110));
                Check("水平一维码解码", DecodeBarcode(oneD) == expected1D, "horizontal 1D");
                using var cw = new Mat();
                Cv2.Rotate(oneD, cw, RotateFlags.Rotate90Clockwise);
                Check("竖置一维码解码（顺时针 90°）", DecodeBarcode(cw) == expected1D, "rotated 1D cw");
                using var ccw = new Mat();
                Cv2.Rotate(oneD, ccw, RotateFlags.Rotate90Counterclockwise);
                Check("竖置一维码解码（逆时针 90°）", DecodeBarcode(ccw) == expected1D, "rotated 1D ccw");
            }

            using (var blank = new Mat(480, 640, MatType.CV_8UC3, new Scalar(80, 80, 80)))
                Check("无码画面返回空", DecodeBarcode(blank) == null, "blank frame");
        }

        private static void FaceDetection_RespectsMinFaceSize()
        {
            string model = RepoFile("VirtualPathVision", "face_detection_yunet_2023mar.onnx");
            string facePath = RepoFile("TestImages", "face_sample.png");
            using var face = Cv2.ImRead(facePath);
            Check("人脸模型与合成示例图存在", File.Exists(model) && !face.Empty(), model);
            if (!File.Exists(model) || face.Empty()) return;

            var component = new FaceDetectionComponent(model);
            Check("YuNet 模型可加载", component.IsAvailable, component.LoadError ?? "ok");
            if (!component.IsAvailable) return;

            using (var copy = face.Clone())
            {
                int count = component.DetectFaces(copy);
                Check("合成示例人像检测到人脸", count >= 1, $"count={count}");
            }

            // 最小人脸尺寸过滤后不再绘制，返回值也不能再计入被过滤的脸
            component.MinFaceSize = 500;
            using (var copy = face.Clone())
            {
                int count = component.DetectFaces(copy);
                Check("MinFaceSize 过滤后返回 0", count == 0, $"count={count}");
            }
            component.MinFaceSize = 40;

            using (var gray = new Mat())
            {
                Cv2.CvtColor(face, gray, ColorConversionCodes.BGR2GRAY);
                int count = component.DetectFaces(gray);
                Check("灰度输入人脸检测可用", count >= 1, $"count={count}");
            }
        }

        private static void ImageProcessing_SobelMagnitudeIsOrientationIndependent()
        {
            var component = new ImageProcessingComponent();
            using var vertical = CreateStepEdge(diagonal: false);
            using var diagonal = CreateStepEdge(diagonal: true);
            using var verticalEdges = component.Process(vertical, ProcessingMode.Sobel, 0, 0, out _);
            using var diagonalEdges = component.Process(diagonal, ProcessingMode.Sobel, 0, 0, out _);

            double vMax = MaxValue(verticalEdges);
            double dMax = MaxValue(diagonalEdges);

            // 旧实现把 |gx|、|gy| 分别截断到 8 位后各乘 0.5 相加：
            // 轴向边缘的最大响应约 52，对角边缘约 78，既偏暗又随方向变化。
            Check("Sobel 轴向边缘响应达到真实幅值", vMax >= 80, $"max={vMax:F0}");
            Check("Sobel 对角与轴向响应差 ≤ 25%",
                vMax > 0 && Math.Abs(vMax - dMax) <= 0.25 * vMax,
                $"vertical={vMax:F0} diagonal={dMax:F0}");
        }

        private static void ImageProcessing_ColorAwareEdgesSeeLowContrastShapes()
        {
            // 灰底 76 与纯红 (BGR 0,0,255) 的灰度值都约等于 76：灰度 Canny/Sobel 看不到红块边界，
            // 颜色感知路径必须在 R 通道 Detect 出边缘。
            using var scene = new Mat(240, 320, MatType.CV_8UC3, new Scalar(76, 76, 76));
            Cv2.Circle(scene, new Point(160, 120), 60, new Scalar(0, 0, 255), -1);
            Cv2.Rectangle(scene, new Rect(40, 50, 50, 50), new Scalar(0, 0, 255), -1);
            using var gray = new Mat();
            Cv2.CvtColor(scene, gray, ColorConversionCodes.BGR2GRAY);
            var processor = new ImageProcessingComponent();

            using var colorEdges = processor.Process(scene, ProcessingMode.Canny, 100, 200, out _);
            using var grayEdges = processor.Process(gray, ProcessingMode.Canny, 100, 200, out _);
            int colorCount = Cv2.CountNonZero(colorEdges);
            int grayCount = Cv2.CountNonZero(grayEdges);
            Check("彩色感知 Canny 检出等亮度红色目标边缘",
                colorCount > 200 && colorCount > grayCount * 4,
                $"color={colorCount} gray={grayCount}");

            using var colorSobel = processor.Process(scene, ProcessingMode.Sobel, 0, 0, out _);
            using var graySobel = processor.Process(gray, ProcessingMode.Sobel, 0, 0, out _);
            double colorMean = Cv2.Mean(colorSobel).Val0;
            double grayMean = Cv2.Mean(graySobel).Val0;
            Check("彩色感知 Sobel 保留等亮度红色目标边界",
                colorMean > 0.5 && colorMean > grayMean * 4 + 0.5,
                $"color={colorMean:F2} gray={grayMean:F2}");
        }

        // ── 测试辅助 ─────────────────────────────────────────────────────

        private static string Label(string key) => TranslationService.GetStringStatic(key);

        private static Scalar HsvToBgr(int h, int s, int v)
        {
            using var hsv = new Mat(1, 1, MatType.CV_8UC3, new Scalar(h, s, v));
            using var bgr = new Mat();
            Cv2.CvtColor(hsv, bgr, ColorConversionCodes.HSV2BGR);
            var p = bgr.At<Vec3b>(0, 0);
            return new Scalar(p.Item0, p.Item1, p.Item2);
        }

        /// <summary>与特征匹配实验一致的确定性纹理生成器（C# Random 固定种子）。</summary>
        private static Mat MakeTexture(Size size, int seed)
        {
            var rng = new Random(seed);
            var m = new Mat(size, MatType.CV_8UC3, Scalar.All(40));
            for (int i = 0; i < 70; i++)
            {
                var c = new Scalar(rng.Next(0, 256), rng.Next(0, 256), rng.Next(0, 256));
                switch (rng.Next(0, 4))
                {
                    case 0:
                        Cv2.Circle(m, new Point(rng.Next(size.Width), rng.Next(size.Height)), rng.Next(5, 25), c, -1);
                        break;
                    case 1:
                        Cv2.Rectangle(m, new Rect(rng.Next(Math.Max(1, size.Width - 30)), rng.Next(Math.Max(1, size.Height - 30)), rng.Next(8, 35), rng.Next(8, 35)), c, -1);
                        break;
                    case 2:
                        Cv2.Line(m, new Point(rng.Next(size.Width), rng.Next(size.Height)), new Point(rng.Next(size.Width), rng.Next(size.Height)), c, rng.Next(1, 4));
                        break;
                    default:
                        Cv2.PutText(m, ((char)('A' + rng.Next(26))).ToString(),
                            new Point(rng.Next(size.Width - 20), rng.Next(20, size.Height)),
                            HersheyFonts.HersheySimplex, rng.NextDouble() * 1.5 + 0.5, c, 2);
                        break;
                }
            }
            return m;
        }

        /// <summary>匹配结果原图为灰度转 BGR（三通道相等）；出现定位框/标签时才有彩色像素。</summary>
        private static int CountColoredPixels(Mat bgr)
        {
            int count = 0;
            for (int y = 0; y < bgr.Height; y++)
            {
                for (int x = 0; x < bgr.Width; x++)
                {
                    var p = bgr.At<Vec3b>(y, x);
                    if (p.Item0 != p.Item1 || p.Item1 != p.Item2) count++;
                }
            }
            return count;
        }

        private static string? DecodeBarcode(Mat frame)
        {
            var component = new BarcodeDetectionComponent();
            for (int i = 0; i < 8; i++)
            {
                using var display = frame.Clone();
                string? text = component.Detect(frame, display);
                if (!string.IsNullOrEmpty(text)) return text;
            }
            return null;
        }

        private static Mat CreateStepEdge(bool diagonal)
        {
            var m = new Mat(256, 256, MatType.CV_8UC1, Scalar.All(100));
            for (int y = 0; y < m.Height; y++)
                for (int x = 0; x < m.Width; x++)
                    if (diagonal ? x + y >= 256 : x >= 128)
                        m.Set(y, x, (byte)150);
            return m;
        }

        private static double MaxValue(Mat m)
        {
            Cv2.MinMaxLoc(m, out _, out double max);
            return max;
        }

        private static string RepoFile(params string[] parts)
        {
            foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                string? dir = start;
                while (!string.IsNullOrEmpty(dir))
                {
                    if (File.Exists(Path.Combine(dir, "VirtualPathVision.sln")))
                    {
                        string path = dir;
                        foreach (string part in parts) path = Path.Combine(path, part);
                        return path;
                    }
                    dir = Path.GetDirectoryName(dir);
                }
            }
            string fallback = string.Empty;
            foreach (string part in parts) fallback = Path.Combine(fallback, part);
            return fallback;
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
    }
}
