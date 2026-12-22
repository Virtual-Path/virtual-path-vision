using System;
using OpenCvSharp;

namespace VirtualPathVision.Components
{
    /// <summary>
    /// 颜色感知的边缘/梯度算子。
    /// 彩色场景里不同颜色可能亮度接近（例如红/蓝形状在灰度图上与灰背景仅差十几个灰阶），
    /// 单通道灰度 Canny/Sobel 会漏掉这些目标边界。这里对 B、G、R 三个通道分别计算后合并，
    /// 灰度输入则保持原来的单通道路径不变。
    /// </summary>
    internal static class EdgeUtility
    {
        public static Mat Canny(Mat blurred, double threshold1, double threshold2)
        {
            if (blurred.Channels() == 1)
            {
                var grayEdges = new Mat();
                Cv2.Canny(blurred, grayEdges, threshold1, threshold2);
                return grayEdges;
            }

            var edges = new Mat();
            bool first = true;
            int channels = Math.Min(3, blurred.Channels());
            for (int c = 0; c < channels; c++)
            {
                using var channel = new Mat();
                Cv2.ExtractChannel(blurred, channel, c);
                using var channelEdges = new Mat();
                Cv2.Canny(channel, channelEdges, threshold1, threshold2);
                if (first)
                {
                    channelEdges.CopyTo(edges);
                    first = false;
                }
                else
                {
                    Cv2.BitwiseOr(edges, channelEdges, edges);
                }
            }
            return edges;
        }

        public static Mat SobelMagnitude(Mat blurred)
        {
            if (blurred.Channels() == 1)
                return SobelMagnitudeSingle(blurred);

            Mat result = new Mat();
            bool first = true;
            int channels = Math.Min(3, blurred.Channels());
            for (int c = 0; c < channels; c++)
            {
                using var channel = new Mat();
                Cv2.ExtractChannel(blurred, channel, c);
                using var magnitude = SobelMagnitudeSingle(channel);
                if (first)
                {
                    magnitude.CopyTo(result);
                    first = false;
                }
                else
                {
                    Cv2.Max(result, magnitude, result);
                }
            }
            return result;
        }

        private static Mat SobelMagnitudeSingle(Mat gray)
        {
            // gradX/gradY 仅为中间量，必须释放，否则每帧泄漏两个原生 Mat。
            using var gradX = new Mat();
            using var gradY = new Mat();
            Cv2.Sobel(gray, gradX, MatType.CV_32F, 1, 0, 3);
            Cv2.Sobel(gray, gradY, MatType.CV_32F, 0, 1, 3);
            using var magnitude = new Mat();
            Cv2.Magnitude(gradX, gradY, magnitude);
            var grad = new Mat();
            Cv2.ConvertScaleAbs(magnitude, grad);
            return grad;
        }

        public static Mat LaplacianMagnitude(Mat blurred)
        {
            if (blurred.Channels() == 1)
                return LaplacianSingle(blurred);

            Mat result = new Mat();
            bool first = true;
            int channels = Math.Min(3, blurred.Channels());
            for (int c = 0; c < channels; c++)
            {
                using var channel = new Mat();
                Cv2.ExtractChannel(blurred, channel, c);
                using var magnitude = LaplacianSingle(channel);
                if (first)
                {
                    magnitude.CopyTo(result);
                    first = false;
                }
                else
                {
                    Cv2.Max(result, magnitude, result);
                }
            }
            return result;
        }

        private static Mat LaplacianSingle(Mat gray)
        {
            using var lap = new Mat();
            Cv2.Laplacian(gray, lap, MatType.CV_16S, 3);
            var result = new Mat();
            Cv2.ConvertScaleAbs(lap, result);
            return result;
        }
    }
}
