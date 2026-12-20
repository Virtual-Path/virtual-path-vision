using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace VirtualPathVision.Components
{
    /// <summary>
    /// 特征点匹配组件，基于 ORB + BFMatcher 实现。
    /// 相比模板匹配，对旋转、缩放、光照变化更鲁棒，
    /// 适合作为"图片识别"：加载模板后定位画面中的同类目标。
    /// 当优秀匹配点足够多时，用 RANSAC 单应矩阵绘制定位框。
    /// </summary>
    public class FeatureMatchComponent : IDisposable
    {
        private readonly ORB _orb = ORB.Create(1500);   // ORB 特征检测器
        private readonly BFMatcher _matcher = new(NormTypes.Hamming, false); // 暴力匹配器（复用）
        private Mat? _template;                          // 模板原图
        private Mat? _templateDescriptors;               // 模板描述子
        private KeyPoint[] _templateKeypoints = Array.Empty<KeyPoint>();

        // 模板在 UI 线程加载/清除，Match 在采集线程执行 → 用同一把锁保护原生 Mat 生命周期
        private readonly object _templateLock = new();
        private bool _disposed;

        /// <summary>RANSAC 求单应矩阵所需的最小内点数</summary>
        private const int MinGoodMatches = 8;

        /// <summary>比率测试阈值：最近邻距离需小于次近邻的该比例</summary>
        private const double LoweRatio = 0.75;

        /// <summary>RANSAC 单应矩阵重投影误差阈值（像素）</summary>
        private const double RansacReprojectionThreshold = 3.0;

        /// <summary>是否已加载模板</summary>
        public bool HasTemplate
        {
            get { lock (_templateLock) return _template != null; }
        }

        /// <summary>模板宽度</summary>
        public int TemplateWidth { get { lock (_templateLock) return _template?.Width ?? 0; } }

        /// <summary>模板高度</summary>
        public int TemplateHeight { get { lock (_templateLock) return _template?.Height ?? 0; } }

        /// <summary>
        /// 从文件加载模板并提取 ORB 特征。
        /// 特征点不足时返回 false，且保持原有模板不变。
        /// </summary>
        public bool LoadTemplate(string path)
        {
            Mat template = Cv2.ImRead(path);
            if (template.Empty())
            {
                template.Dispose();
                return false;
            }

            Mat? descriptors = null;
            try
            {
                using Mat gray = new Mat();
                Cv2.CvtColor(template, gray, ColorConversionCodes.BGR2GRAY);

                descriptors = new Mat();
                _orb.DetectAndCompute(gray, default, out var keypoints, descriptors);
                if (keypoints.Length < 4 || descriptors.Empty())
                {
                    // 特征点太少，无法可靠匹配；保持原有模板不变
                    descriptors.Dispose();
                    template.Dispose();
                    return false;
                }

                lock (_templateLock)
                {
                    _template?.Dispose();
                    _templateDescriptors?.Dispose();
                    _template = template;
                    _templateDescriptors = descriptors;
                    _templateKeypoints = keypoints;
                }
                // 所有权已转交
                descriptors = null;
                return true;
            }
            catch
            {
                descriptors?.Dispose();
                template.Dispose();
                return false;
            }
            finally
            {
                if (descriptors != null) descriptors.Dispose();
            }
        }

        /// <summary>清除模板</summary>
        public void Clear()
        {
            lock (_templateLock)
            {
                _template?.Dispose();
                _template = null;
                _templateDescriptors?.Dispose();
                _templateDescriptors = null;
                _templateKeypoints = Array.Empty<KeyPoint>();
            }
        }

        /// <summary>
        /// 在灰度帧中匹配模板特征点。
        /// </summary>
        /// <param name="grayFrame">输入灰度帧</param>
        /// <param name="matchCount">输出：优秀匹配点数量</param>
        /// <returns>结果图像（匹配成功时含绿色定位框）</returns>
        public Mat Match(Mat grayFrame, out int matchCount)
        {
            Mat result = new Mat();
            matchCount = 0;

            if (grayFrame == null || grayFrame.Empty())
                return result;

            Cv2.CvtColor(grayFrame, result, ColorConversionCodes.GRAY2BGR);

            // 持锁执行整个匹配过程：防止 Clear/LoadTemplate 在中途释放原生模板 Mat
            lock (_templateLock)
            {
                if (_templateDescriptors == null || _templateDescriptors.Empty())
                    return result;

                using var frameDescriptors = new Mat();
                _orb.DetectAndCompute(grayFrame, default, out var frameKeypoints, frameDescriptors);

                // 低纹理/过曝画面下 ORB 可能一个关键点都找不到，此时描述子是 0x0，
                // 直接送入 KnnMatch 会触发 OpenCV 的 CV_Assert 抛 cv::Exception。
                // 必须提前短路，否则每帧都会抛异常并弹错误横幅。
                if (frameDescriptors.Empty() || frameKeypoints.Length == 0)
                    return result;

                // 暴力匹配 + 最近邻/次近邻比率测试
                DMatch[][] knnMatches = _matcher.KnnMatch(_templateDescriptors, frameDescriptors, 2, null, false);

                var srcPoints = new List<Point2f>();
                var dstPoints = new List<Point2f>();
                foreach (var pair in knnMatches)
                {
                    if (pair.Length < 2) continue;
                    int query = pair[0].QueryIdx;
                    int train = pair[0].TrainIdx;
                    if (query < 0 || query >= _templateKeypoints.Length) continue;
                    if (train < 0 || train >= frameKeypoints.Length) continue;
                    if (pair[0].Distance < LoweRatio * pair[1].Distance)
                    {
                        srcPoints.Add(_templateKeypoints[query].Pt);
                        dstPoints.Add(frameKeypoints[train].Pt);
                    }
                }

                matchCount = srcPoints.Count;
                if (matchCount < MinGoodMatches)
                    return result; // 匹配点不足，不绘制定位框

                int tw = _template?.Width ?? 0;
                int th = _template?.Height ?? 0;

                // 仅靠比率测试仍可能在无关纹理上凑够 8 个偶然匹配。
                // 必须让 RANSAC 求出单应矩阵并检查内点数，否则会把 4 个内点
                // 拟合出的畸形四边形当成定位结果画到画面上。
                using Mat inlierMask = new();
                using Mat? homography = Cv2.FindHomography(
                    InputArray.Create(srcPoints), InputArray.Create(dstPoints),
                    HomographyMethods.Ransac, RansacReprojectionThreshold,
                    OutputArray.Create(inlierMask));
                if (homography == null || homography.Empty() || inlierMask.Empty())
                {
                    matchCount = 0;
                    return result;
                }

                matchCount = Cv2.CountNonZero(inlierMask);
                if (matchCount < MinGoodMatches)
                    return result; // 几何一致的内点不足，不绘制定位框

                // 将模板四角映射到帧坐标；畸形/镜像/完全出界的单应矩阵直接丢弃
                var corners = new Point2f[]
                {
                    new(0, 0),
                    new(tw, 0),
                    new(tw, th),
                    new(0, th)
                };
                var transformed = Cv2.PerspectiveTransform(corners, homography);
                if (!TryBuildPlausibleQuad(transformed, grayFrame.Size(), out var box))
                    return result;

                Cv2.Polylines(result, new[] { box }, true, new Scalar(0, 255, 0), 3);
                int labelX = Math.Clamp(box[0].X, 0, Math.Max(0, grayFrame.Width - 120));
                int labelY = Math.Clamp(box[0].Y - 10, 20, Math.Max(20, grayFrame.Height - 1));
                Cv2.PutText(result, $"Match {matchCount}",
                    new OpenCvSharp.Point(labelX, labelY),
                    HersheyFonts.HersheySimplex, 0.8, new Scalar(0, 255, 0), 2, LineTypes.AntiAlias);
            }
            return result;
        }

        /// <summary>
        /// 校验单应矩阵映射后的四边形：有限坐标、正向凸四边形、面积合理且与画面相交。
        /// 负面积表示单应矩阵翻转了方向（镜像），通常是错误匹配。
        /// </summary>
        private static bool TryBuildPlausibleQuad(Point2f[] pts, Size frameSize, out OpenCvSharp.Point[] box)
        {
            box = Array.Empty<OpenCvSharp.Point>();
            if (pts == null || pts.Length != 4)
                return false;

            foreach (var p in pts)
            {
                if (float.IsNaN(p.X) || float.IsNaN(p.Y) || float.IsInfinity(p.X) || float.IsInfinity(p.Y))
                    return false;
                if (Math.Abs(p.X) > 1e5 || Math.Abs(p.Y) > 1e5)
                    return false;
            }

            double signedArea2 = 0;
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                signedArea2 += (double)pts[i].X * pts[j].Y - (double)pts[j].X * pts[i].Y;
            }
            double area = signedArea2 / 2.0;
            if (area <= 1.0)
                return false;

            double frameArea = frameSize.Width * (double)frameSize.Height;
            if (area > frameArea * 8.0)
                return false;

            // 屏幕坐标系下顺时针凸四边形：相邻边叉积同为正
            for (int i = 0; i < 4; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % 4];
                var c = pts[(i + 2) % 4];
                double cross = ((double)b.X - a.X) * ((double)c.Y - b.Y)
                             - ((double)b.Y - a.Y) * ((double)c.X - b.X);
                if (cross <= 1e-3)
                    return false;
            }

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (var p in pts)
            {
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
            }
            if (maxX <= 0 || maxY <= 0 || minX >= frameSize.Width || minY >= frameSize.Height)
                return false;

            box = new OpenCvSharp.Point[4];
            for (int i = 0; i < 4; i++)
                box[i] = new OpenCvSharp.Point((int)Math.Round(pts[i].X), (int)Math.Round(pts[i].Y));
            return true;
        }

        /// <summary>释放 ORB / BFMatcher 等原生句柄与模板</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
            _orb.Dispose();
            _matcher.Dispose();
        }
    }
}
