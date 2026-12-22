using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace VirtualPathVision.Components
{
    /// <summary>
    /// 形状识别组件。
    /// 基于颜色感知 Canny 边缘 + 闭合轮廓内部区域 + 凸包多边形逼近 + 圆形度/圆度分析，
    /// 将目标分类为圆形、矩形、三角形、五边形、多边形，
    /// 在结果图上绘制彩色轮廓、质心和类型标签，并输出分类统计。
    /// </summary>
    public class ShapeDetectionComponent
    {
        private const double MinArea = 400;             // 绝对最小面积（小图兜底），过滤噪点
        private const double MinAreaRatio = 0.0015;     // 画面占比下限：1280×720 约 1382 px²，过滤文字/二维码小碎块
        private const double MaxHullAspect = 8.0;       // 细长装饰线/条码竖线不当作几何形状
        private const double MaxInteriorEdgeDensity = 0.06; // 内部边缘占比过高 → 二维码/条码/文字，非实心几何形状
        private const double MinSolidity = 0.90;        // 凹形（星形等）不按凸包顶点数硬判为五边形
        private const double EllipseCircularityCeiling = 0.93; // 五边形圆形度约 0.86，椭圆平滑接近 0.96
        private const double PolyEpsilon = 0.03;        // 多边形逼近精度（周长的比例）
        private const double CircleProbeEpsilon = 0.01; // 圆形细探测精度（周长的比例）
        private const double CircleMinCircularity = 0.96;
        private const double CircleMinRoundness = 0.93;
        private const int MinCircleProbeVertices = 8;

        // Canny 阈值：此前硬编码 80/180，导致形状识别模式下主界面的阈值滑块完全无效
        private int _cannyLow = 80;
        private int _cannyHigh = 180;

        /// <summary>Canny 低阈值（形状识别模式使用）</summary>
        public int CannyLow
        {
            get => _cannyLow;
            set => _cannyLow = Math.Clamp(value, 0, 255);
        }

        /// <summary>Canny 高阈值（形状识别模式使用）</summary>
        public int CannyHigh
        {
            get => _cannyHigh;
            set => _cannyHigh = Math.Clamp(value, 0, 255);
        }

        private sealed record Candidate(
            Point[] Contour, Rect Bounds, Point2f Center, double Area, string Label, Scalar Color);

        /// <summary>
        /// 检测灰度或 BGR 彩色画面中的几何形状并分类。
        /// 彩色画面逐通道提取 Canny 边缘后合并，避免红/蓝等低灰度对比颜色丢失轮廓；
        /// 使用边缘闭合环内部的孔洞轮廓做几何分类，可避免与背景装饰线相连时外轮廓被拉歪；
        /// 同时过滤文字、二维码/条码等内部纹理密集的非几何区域。
        /// </summary>
        /// <param name="grayFrame">输入灰度或 BGR 图像</param>
        /// <param name="shapeCount">输出：识别到的形状总数</param>
        /// <param name="summary">输出：分类统计文本（如 "圆形x2 矩形x3"）</param>
        /// <returns>结果图像（边缘底图 + 彩色轮廓与标签）</returns>
        public Mat Detect(Mat grayFrame, out int shapeCount, out string summary)
        {
            shapeCount = 0;
            summary = "";
            if (grayFrame == null || grayFrame.Empty())
                return new Mat();

            // 一次性解析当前语言的分类标签。
            // GetStringStatic 依赖线程的 CurrentUICulture，而在采集线程上取标签
            // 会因为线程的区域设置与 UI 线程不一致而拿到旧语言，
            // 因此这里显式读取并复用到整帧。
            var labelCircle = TranslationService.GetStringStatic("ShapeCircle");
            var labelTriangle = TranslationService.GetStringStatic("ShapeTriangle");
            var labelRect = TranslationService.GetStringStatic("ShapeRect");
            var labelPentagon = TranslationService.GetStringStatic("ShapePentagon");
            var labelPolygon = TranslationService.GetStringStatic("ShapePolygon");

            using Mat blurred = new Mat();
            Cv2.GaussianBlur(grayFrame, blurred, new Size(5, 5), 1.5);

            using Mat thinEdges = EdgeUtility.Canny(blurred, _cannyLow, _cannyHigh);

            using Mat edges = thinEdges.Clone();
            using Mat kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
            Cv2.Dilate(edges, edges, kernel);

            Cv2.FindContours(edges, out OpenCvSharp.Point[][] contours, out HierarchyIndex[] hierarchy,
                RetrievalModes.Tree, ContourApproximationModes.ApproxSimple);

            double minArea = Math.Max(MinArea, grayFrame.Width * (double)grayFrame.Height * MinAreaRatio);
            using Mat interiorErodeKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(7, 7));

            Mat result = new Mat();
            bool resultOwned = true;
            try
            {
                Cv2.CvtColor(edges, result, ColorConversionCodes.GRAY2BGR);

                var candidates = new List<Candidate>();

                for (int i = 0; i < contours.Length; i++)
                {
                    // 只取奇数层轮廓：偶数是边缘带的外边界（与装饰线相连时会被拉成畸形），
                    // 奇数是闭合边缘环内部的孔洞轮廓，对应实心/环形目标的干净形状区域。
                    if (DepthOf(hierarchy, i) % 2 == 0) continue;

                    var contour = contours[i];
                    double area = Cv2.ContourArea(contour);
                    if (area < minArea) continue;

                    // 用凸包做几何分类：边缘带轮廓的锯齿不应改变顶点数，
                    // 且 Canny 边缘轮廓会把细长/圆形目标的周长略微放大。
                    var hull = Cv2.ConvexHull(contour);
                    double hullArea = Cv2.ContourArea(hull);
                    double hullPerimeter = Cv2.ArcLength(hull, true);
                    if (hullArea <= 0 || hullPerimeter <= 0) continue;

                    // 细长装饰线 / 条码竖线不是形状目标
                    var hullRect = Cv2.MinAreaRect(hull);
                    double longSide = Math.Max(hullRect.Size.Width, hullRect.Size.Height);
                    double shortSide = Math.Max(1.0, Math.Min(hullRect.Size.Width, hullRect.Size.Height));
                    if (longSide / shortSide > MaxHullAspect) continue;

                    // 内部边缘密度：二维码/条码区域外轮廓内充满黑白模块边缘；
                    // 实心圆/矩形/三角形内部几乎没有边缘，白环内部只有一条内圈（约 3%）。
                    using Mat filledMask = new Mat(grayFrame.Size(), MatType.CV_8UC1, Scalar.All(0));
                    Cv2.DrawContours(filledMask, new[] { contour }, -1, Scalar.All(255), -1);
                    using Mat interior = new Mat();
                    Cv2.Erode(filledMask, interior, interiorErodeKernel);
                    int interiorPixels = Cv2.CountNonZero(interior);
                    if (interiorPixels > 0)
                    {
                        using Mat interiorEdges = new Mat();
                        Cv2.BitwiseAnd(thinEdges, interior, interiorEdges);
                        double edgeDensity = Cv2.CountNonZero(interiorEdges) / (double)interiorPixels;
                        if (edgeDensity > MaxInteriorEdgeDensity) continue;
                    }

                    double circularity = 4 * Math.PI * hullArea / (hullPerimeter * hullPerimeter);

                    // 面积 / 最小外接圆面积：圆接近 1，椭圆约 0.76，正八边形约 0.91。
                    Cv2.MinEnclosingCircle(hull, out _, out float enclosingRadius);
                    double roundness = enclosingRadius > 0
                        ? hullArea / (Math.PI * enclosingRadius * enclosingRadius)
                        : 0;

                    var approx = Cv2.ApproxPolyDP(hull, PolyEpsilon * hullPerimeter, true);
                    // 用更细的 0.01 容差探测圆弧顶点数，再叠加圆度与面积/外接圆比，
                    // 避免八边形（≈0.91）和椭圆（≈0.76）被误判成圆。
                    var fineProbe = Cv2.ApproxPolyDP(hull, CircleProbeEpsilon * hullPerimeter, true);
                    bool isCircle = circularity >= CircleMinCircularity
                        && roundness >= CircleMinRoundness
                        && fineProbe.Length >= MinCircleProbeVertices;

                    double solidity = hullArea > 0 ? area / hullArea : 0;
                    string label;
                    Scalar color;
                    if (isCircle)
                    {
                        label = labelCircle;
                        color = new Scalar(0, 0, 255);       // 红
                    }
                    else if (solidity < MinSolidity)
                    {
                        // 星形等凹多边形：凸包会被误判成五边形，按多边形输出
                        label = labelPolygon;
                        color = new Scalar(255, 200, 0);     // 青黄
                    }
                    else if (approx.Length == 3)
                    {
                        label = labelTriangle;
                        color = new Scalar(0, 255, 0);       // 绿
                    }
                    else if (approx.Length == 4)
                    {
                        label = labelRect;
                        color = new Scalar(0, 180, 255);     // 橙
                    }
                    else if (approx.Length == 5 && circularity < EllipseCircularityCeiling)
                    {
                        label = labelPentagon;
                        color = new Scalar(255, 0, 180);     // 紫
                    }
                    else
                    {
                        label = labelPolygon;
                        color = new Scalar(255, 200, 0);     // 青黄
                    }

                    var bounds = Cv2.BoundingRect(contour);
                    var moments = Cv2.Moments(contour);
                    Point2f center = moments.M00 > 0
                        ? new Point2f((float)(moments.M10 / moments.M00), (float)(moments.M01 / moments.M00))
                        : new Point2f(bounds.X + bounds.Width / 2f, bounds.Y + bounds.Height / 2f);
                    candidates.Add(new Candidate(contour, bounds, center, area, label, color));
                }

                // 同心/嵌套轮廓（例如白环的内外边界）按面积大的优先去重
                candidates.Sort((a, b) => b.Area.CompareTo(a.Area));
                var accepted = new List<Candidate>();
                foreach (var c in candidates)
                {
                    bool duplicate = false;
                    foreach (var a in accepted)
                    {
                        if (IsDuplicate(a, c))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (duplicate) continue;
                    accepted.Add(c);
                }

                var counts = new Dictionary<string, int>();
                foreach (var c in accepted)
                {
                    // 绘制轮廓 + 质心 + 类型标签
                    Cv2.DrawContours(result, new[] { c.Contour }, -1, c.Color, 2);
                    int labelWidth = c.Label.Length * 12;
                    int textX = Math.Clamp((int)c.Center.X - labelWidth / 2, 0,
                        Math.Max(0, result.Width - labelWidth));
                    int textY = Math.Clamp((int)c.Center.Y - 10, 12, Math.Max(12, result.Height - 2));

                    int cx = (int)c.Center.X, cy = (int)c.Center.Y;
                    Cv2.Circle(result, new OpenCvSharp.Point(cx, cy), 3, c.Color, -1);
                    Cv2.PutText(result, c.Label, new OpenCvSharp.Point(textX, textY),
                        HersheyFonts.HersheySimplex, 0.6, c.Color, 2, LineTypes.AntiAlias);

                    counts.TryGetValue(c.Label, out int count);
                    counts[c.Label] = count + 1;
                    shapeCount++;
                }

                var parts = new List<string>();
                foreach (var kv in counts)
                    parts.Add($"{kv.Key}x{kv.Value}");
                summary = string.Join(" ", parts);

                resultOwned = false; // 所有权移交给调用方
                return result;
            }
            finally
            {
                // 绘制过程中抛异常时不泄漏 result
                if (resultOwned)
                    result.Dispose();
            }
        }

        private static int DepthOf(HierarchyIndex[] hierarchy, int index)
        {
            int depth = 0;
            int parent = hierarchy[index].Parent;
            while (parent >= 0 && depth < 64)
            {
                depth++;
                parent = hierarchy[parent].Parent;
            }
            return depth;
        }

        private static bool IsDuplicate(Candidate a, Candidate b)
        {
            double dx = a.Center.X - b.Center.X;
            double dy = a.Center.Y - b.Center.Y;
            double centerDistance = Math.Sqrt(dx * dx + dy * dy);
            double minDim = Math.Min(Math.Min(a.Bounds.Width, a.Bounds.Height),
                Math.Min(b.Bounds.Width, b.Bounds.Height));
            if (centerDistance < Math.Max(10.0, minDim * 0.25))
                return true;
            return IoU(a.Bounds, b.Bounds) > 0.5;
        }

        private static double IoU(Rect a, Rect b)
        {
            int x1 = Math.Max(a.Left, b.Left);
            int y1 = Math.Max(a.Top, b.Top);
            int x2 = Math.Min(a.Right, b.Right);
            int y2 = Math.Min(a.Bottom, b.Bottom);
            double inter = Math.Max(0, x2 - x1) * (double)Math.Max(0, y2 - y1);
            double union = (double)a.Width * a.Height + (double)b.Width * b.Height - inter;
            return union <= 0 ? 0 : inter / union;
        }
    }
}
