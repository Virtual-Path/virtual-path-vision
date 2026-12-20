using System.Collections.Generic;
using OpenCvSharp;

namespace VirtualPathVision.Components
{
    /// <summary>
    /// 形状识别组件。
    /// 基于 Canny 边缘 + 凸包多边形逼近 + 圆形度/圆度分析，
    /// 将目标分类为圆形、矩形、三角形、五边形、多边形，
    /// 在结果图上绘制彩色轮廓、质心和类型标签，并输出分类统计。
    /// </summary>
    public class ShapeDetectionComponent
    {
        private const double MinArea = 400;             // 最小目标面积，过滤噪点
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

        /// <summary>
        /// 检测灰度帧中的几何形状并分类。
        /// </summary>
        /// <param name="grayFrame">输入灰度帧</param>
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

            using Mat edges = new Mat();
            Cv2.Canny(blurred, edges, _cannyLow, _cannyHigh);

            using Mat kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
            Cv2.Dilate(edges, edges, kernel);

            Cv2.FindContours(edges, out OpenCvSharp.Point[][] contours, out _,
                RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            Mat result = new Mat();
            bool resultOwned = true;
            try
            {
                Cv2.CvtColor(edges, result, ColorConversionCodes.GRAY2BGR);

                var counts = new Dictionary<string, int>();

                foreach (var contour in contours)
                {
                    double area = Cv2.ContourArea(contour);
                    if (area < MinArea) continue;

                    // 用凸包做几何分类：边缘带外轮廓的锯齿不应改变顶点数，
                    // 且 Canny 边缘轮廓会把细长/圆形目标的周长略微放大。
                    var hull = Cv2.ConvexHull(contour);
                    double hullArea = Cv2.ContourArea(hull);
                    double hullPerimeter = Cv2.ArcLength(hull, true);
                    if (hullArea <= 0 || hullPerimeter <= 0) continue;

                    double circularity = 4 * Math.PI * hullArea / (hullPerimeter * hullPerimeter);

                    // 面积 / 最小外接圆面积：圆接近 1，椭圆约 0.76，正八边形约 0.91。
                    Cv2.MinEnclosingCircle(hull, out _, out float enclosingRadius);
                    double roundness = enclosingRadius > 0
                        ? hullArea / (Math.PI * enclosingRadius * enclosingRadius)
                        : 0;

                    var approx = Cv2.ApproxPolyDP(hull, PolyEpsilon * hullPerimeter, true);
                    // 旧实现用"顶点数 > 8"判圆，但 0.03 周长容差会把圆简化成 8 个顶点，
                    // 导致圆实际总落到"多边形"。改用更细的 0.01 容差探测圆弧顶点数，
                    // 再叠加圆度与面积/外接圆比，八边形（≈0.91）和椭圆（≈0.76）不会被误判成圆。
                    var fineProbe = Cv2.ApproxPolyDP(hull, CircleProbeEpsilon * hullPerimeter, true);
                    bool isCircle = circularity >= CircleMinCircularity
                        && roundness >= CircleMinRoundness
                        && fineProbe.Length >= MinCircleProbeVertices;

                    string label;
                    Scalar color;
                    if (isCircle)
                    {
                        label = labelCircle;
                        color = new Scalar(0, 0, 255);       // 红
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
                    else if (approx.Length == 5)
                    {
                        label = labelPentagon;
                        color = new Scalar(255, 0, 180);     // 紫
                    }
                    else
                    {
                        label = labelPolygon;
                        color = new Scalar(255, 200, 0);     // 青黄
                    }

                    // 绘制轮廓 + 质心 + 类型标签
                    Cv2.DrawContours(result, new[] { contour }, -1, color, 2);
                    var moments = Cv2.Moments(contour);
                    if (moments.M00 > 0)
                    {
                        int cx = (int)(moments.M10 / moments.M00);
                        int cy = (int)(moments.M01 / moments.M00);

                        // 标签过长会越出画面，这里按字号粗略估算宽度后裁剪
                        int labelWidth = label.Length * 12;
                        int textX = Math.Clamp(cx - labelWidth / 2, 0, Math.Max(0, result.Width - labelWidth));
                        int textY = Math.Clamp(cy - 10, 12, Math.Max(12, result.Height - 2));

                        Cv2.Circle(result, new OpenCvSharp.Point(cx, cy), 3, color, -1);
                        Cv2.PutText(result, label, new OpenCvSharp.Point(textX, textY),
                            HersheyFonts.HersheySimplex, 0.6, color, 2, LineTypes.AntiAlias);
                    }

                    counts.TryGetValue(label, out int c);
                    counts[label] = c + 1;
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
    }
}
