using System;
using System.Runtime.InteropServices;
using OpenCvSharp;
using ZXing;
using ZXing.Common;

namespace VirtualPathVision.Components
{
    /// <summary>
    /// 二维码/条形码识别组件，基于 ZXing.Net 实现。
    /// 支持 QR Code、DataMatrix、EAN/UPC、Code128、Code39、ITF 等常见码制。
    /// 采用帧节流策略：每隔若干帧识别一次，结果缓存并叠加绘制到画面上，
    /// 识别丢失超过 1.5 秒后自动清除旧结果，避免闪烁。
    /// </summary>
    public class BarcodeDetectionComponent
    {
        private static readonly BarcodeFormat[] AllFormats =
        {
            BarcodeFormat.QR_CODE,
            BarcodeFormat.DATA_MATRIX,
            BarcodeFormat.CODE_128,
            BarcodeFormat.CODE_39,
            BarcodeFormat.EAN_13,
            BarcodeFormat.EAN_8,
            BarcodeFormat.UPC_A,
            BarcodeFormat.UPC_E,
            BarcodeFormat.ITF
        };

        private static readonly BarcodeFormat[] TwoDimFormats =
        {
            BarcodeFormat.QR_CODE,
            BarcodeFormat.DATA_MATRIX
        };

        private static readonly BarcodeFormat[] OneDimFormats =
        {
            BarcodeFormat.CODE_128,
            BarcodeFormat.CODE_39,
            BarcodeFormat.EAN_13,
            BarcodeFormat.EAN_8,
            BarcodeFormat.UPC_A,
            BarcodeFormat.UPC_E,
            BarcodeFormat.ITF
        };

        // 快速通路的读数器：大多数正常码在第一遍就能解出，开销只有全功能配置的 1/5 左右
        private readonly BarcodeReaderGeneric _fastReader;
        // 二维鲁棒通路：处理反色、低对比、轻微模糊的 QR/DataMatrix（这类码自带方向特征，不需要 90° 旋转）
        private readonly BarcodeReaderGeneric _robust2DReader;
        // 一维鲁棒通路：仅在快速与二维通路都失败后启用，配合显式 90° 旋转处理竖置一维码
        private readonly BarcodeReaderGeneric _robust1DReader;

        private int _frameCounter;                   // 帧计数器（用于节流）
        private const int DecodeIntervalFrames = 6;  // 每 6 帧识别一次
        private const int SmallFrameMaxDimension = 800; // 低于该尺寸的帧才做 2× 上采样补小码
        private string? _lastText;                   // 最近一次识别的文本
        private long _lastDecodeTime;                // 最近一次成功识别时间（Stopwatch 时间戳）

        public BarcodeDetectionComponent()
        {
            _fastReader = CreateReader(tryHarder: false, tryInverted: false, AllFormats);
            _robust2DReader = CreateReader(tryHarder: true, tryInverted: true, TwoDimFormats);
            _robust1DReader = CreateReader(tryHarder: true, tryInverted: true, OneDimFormats);
        }

        /// <summary>
        /// 构造读数器。关闭 ZXing 的 AutoRotate：它会把整幅图按 0/90/180/270°
        /// 分别重跑所有格式与反色尝试，噪声帧上单次可达 400ms 以上。
        /// 旋转改由 <see cref="DecodeFrame"/> 显式执行一次 90°（一维码扫描双向对称，
        /// 0/90° 已覆盖 180/270°；QR/DataMatrix 本身方向无关）。
        /// </summary>
        private static BarcodeReaderGeneric CreateReader(
            bool tryHarder, bool tryInverted, BarcodeFormat[] formats) => new()
            {
                AutoRotate = false,
                Options = new DecodingOptions
                {
                    TryHarder = tryHarder,
                    TryInverted = tryInverted,
                    PossibleFormats = formats
                }
            };

        /// <summary>
        /// 识别帧中的二维码/条码，并在显示图像上绘制结果文本。
        /// </summary>
        /// <param name="frame">原始 BGR 帧</param>
        /// <param name="display">用于绘制的显示图像</param>
        /// <returns>识别出的文本，未识别到时返回 null</returns>
        public string? Detect(Mat frame, Mat display)
        {
            _frameCounter++;
            if (_frameCounter % DecodeIntervalFrames != 0)
            {
                DrawLastResult(display);
                return _lastText;
            }

            try
            {
                if (frame != null && !frame.Empty())
                {
                    string? decoded = DecodeFrame(frame);
                    if (!string.IsNullOrWhiteSpace(decoded))
                    {
                        _lastText = decoded;
                        // 使用单调时钟而非 DateTime.Now：后者受 NTP 校时/DST 影响，
                        // 时钟回拨会让结果永不过期，时钟前跳会提前清除结果。
                        _lastDecodeTime = System.Diagnostics.Stopwatch.GetTimestamp();
                        DrawLastResult(display);
                        return _lastText;
                    }
                }
            }
            catch
            {
                // 识别异常不致命，保留上一次结果
            }

            // 超过 1.5 秒未识别到新码则清除旧结果
            if (_lastText != null && ElapsedSecondsSinceLastDecode() > 1.5)
                _lastText = null;

            DrawLastResult(display);
            return _lastText;
        }

        /// <summary>
        /// 分级识别：快速直读 → 二维反色/难解 → 低分辨率帧 2× 上采样 → 90° 旋转 → 一维鲁棒。
        /// 先便宜后昂贵，正常码几乎总在第一级返回；小码与竖置一维码不再漏检。
        /// </summary>
        private string? DecodeFrame(Mat frame)
        {
            byte[] rgb = ToRgbBuffer(frame, out int width, out int height);

            string? text = DecodeWith(_fastReader, rgb, width, height)
                        ?? DecodeWith(_robust2DReader, rgb, width, height);
            if (text != null) return text;

            // 低分辨率帧里的小码（如 640×480 中 50px 的 QR）像素不足；
            // 2× 双三次上采样后可稳定识别。限制帧尺寸避免大帧的无谓放大。
            if (Math.Max(width, height) <= SmallFrameMaxDimension)
            {
                using Mat upscaled = new();
                Cv2.Resize(frame, upscaled, new Size(0, 0), 2.0, 2.0, InterpolationFlags.Cubic);
                byte[] upRgb = ToRgbBuffer(upscaled, out int upWidth, out int upHeight);
                text = DecodeWith(_fastReader, upRgb, upWidth, upHeight)
                    ?? DecodeWith(_robust2DReader, upRgb, upWidth, upHeight);
                if (text != null) return text;
            }

            // 竖置一维码：旋转 90° 后按水平码扫描
            using Mat rotated = new();
            Cv2.Rotate(frame, rotated, RotateFlags.Rotate90Clockwise);
            byte[] rotRgb = ToRgbBuffer(rotated, out int rotWidth, out int rotHeight);
            text = DecodeWith(_fastReader, rotRgb, rotWidth, rotHeight);
            if (text != null) return text;

            // 难解、低对比、反色或旋转的一维码：最后启用更激进但更慢的配置
            text = DecodeWith(_robust1DReader, rgb, width, height);
            if (text != null) return text;
            return DecodeWith(_robust1DReader, rotRgb, rotWidth, rotHeight);
        }

        /// <summary>按 ZXing 需要的 RGB24 连续布局拷贝像素，兼容灰度/BGR/BGRA 输入。</summary>
        private static byte[] ToRgbBuffer(Mat frame, out int width, out int height)
        {
            width = frame.Width;
            height = frame.Height;

            using Mat rgb = new();
            switch (frame.Channels())
            {
                case 1:
                    Cv2.CvtColor(frame, rgb, ColorConversionCodes.GRAY2RGB);
                    break;
                case 4:
                    Cv2.CvtColor(frame, rgb, ColorConversionCodes.BGRA2RGB);
                    break;
                default:
                    Cv2.CvtColor(frame, rgb, ColorConversionCodes.BGR2RGB);
                    break;
            }

            byte[] buffer = new byte[width * height * 3];
            if (rgb.IsContinuous())
            {
                Marshal.Copy(rgb.Data, buffer, 0, buffer.Length);
            }
            else
            {
                int rowBytes = width * 3;
                for (int y = 0; y < height; y++)
                    Marshal.Copy(rgb.Ptr(y), buffer, y * rowBytes, rowBytes);
            }
            return buffer;
        }

        private static string? DecodeWith(BarcodeReaderGeneric reader, byte[] rgb, int width, int height)
        {
            var source = new RGBLuminanceSource(
                rgb, width, height, RGBLuminanceSource.BitmapFormat.RGB24);
            Result? result = reader.Decode(source);
            return result != null && !string.IsNullOrWhiteSpace(result.Text) ? result.Text : null;
        }

        /// <summary>距上次成功解码经过的秒数（基于单调时钟）</summary>
        private double ElapsedSecondsSinceLastDecode()
            => (System.Diagnostics.Stopwatch.GetTimestamp() - _lastDecodeTime)
               / (double)System.Diagnostics.Stopwatch.Frequency;

        /// <summary>在显示图像左上角绘制最近识别结果</summary>
        private void DrawLastResult(Mat display)
        {
            if (string.IsNullOrEmpty(_lastText) || display == null || display.Empty()) return;

            // 过长文本会溢出画面，按画面宽度截断
            string text = _lastText!;
            int maxChars = Math.Max(8, display.Width / 14);
            if (text.Length > maxChars)
                text = text[..maxChars];

            Cv2.PutText(display, text, new OpenCvSharp.Point(20, 40),
                HersheyFonts.HersheySimplex, 0.9, new Scalar(0, 200, 255), 2, LineTypes.AntiAlias);
        }
    }
}
