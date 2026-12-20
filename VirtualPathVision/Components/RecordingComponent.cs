using System;
using System.Collections.Generic;
using System.IO;
using OpenCvSharp;

namespace VirtualPathVision.Components
{
    /// <summary>
    /// Codec/container selection helper for <see cref="RecordingComponent"/>.
    /// Prefers standard MP4/H.264 for .mp4, falls back to mp4v and MJPG, and
    /// falls back to AVI (MJPG) when the requested container/codec is unavailable.
    /// </summary>
    public static class RecordingFormat
    {
        public static int FourCC(string code)
        {
            if (string.IsNullOrEmpty(code) || code.Length != 4)
                throw new ArgumentException("FourCC must be 4 characters", nameof(code));
            return VideoWriter.FourCC(code[0], code[1], code[2], code[3]);
        }

        /// <summary>Ordered FourCC candidates for the target file extension.</summary>
        public static IReadOnlyList<string> CodecCandidates(string filePath)
        {
            string ext = Path.GetExtension(filePath ?? "").ToLowerInvariant();
            return ext switch
            {
                ".mp4" or ".mov" or ".mkv" or ".m4v" => new[] { "avc1", "mp4v", "MJPG" },
                ".avi" => new[] { "MJPG", "XVID" },
                _ => new[] { "MJPG" }
            };
        }

        /// <summary>AVI path used only if every codec candidate fails on the requested path.</summary>
        public static string? FallbackAviPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            string ext = Path.GetExtension(filePath);
            if (string.Equals(ext, ".avi", StringComparison.OrdinalIgnoreCase)) return null;
            return Path.ChangeExtension(filePath, ".avi");
        }
    }

    /// <summary>
    /// 视频录制组件，将处理后的帧写入视频文件。
    /// .mp4 优先 H.264（avc1），其次 mp4v / MJPG；目标容器不可用时回退 AVI(MJPG)。
    /// </summary>
    public class RecordingComponent : IDisposable
    {
        private VideoWriter? _writer;
        private string? _outputPath;
        private volatile bool _isRecording;
        private readonly object _lock = new();
        private bool _disposed;

        // 写入分辨率（用于检测运行中分辨率变化导致的静默丢帧）
        private int _frameWidth;
        private int _frameHeight;

        /// <summary>录制过程中因分辨率不匹配而丢弃的帧数</summary>
        public long DroppedFrames { get; private set; }

        /// <summary>是否正在录制</summary>
        public bool IsRecording => _isRecording;

        /// <summary>当前输出文件路径</summary>
        public string? OutputPath => _outputPath;

        /// <summary>录制状态变更事件</summary>
        public event Action<bool>? OnRecordingStateChanged;

        /// <summary>
        /// 开始录制视频。
        /// </summary>
        /// <param name="filePath">输出文件路径（.avi）</param>
        /// <param name="fps">帧率</param>
        /// <param name="width">画面宽度</param>
        /// <param name="height">画面高度</param>
        /// <returns>是否成功启动</returns>
        public bool StartRecording(string filePath, double fps, int width, int height)
        {
            bool started;
            lock (_lock)
            {
                if (_disposed || _isRecording)
                    return false;

                try
                {
                    VideoWriter? writer = null;
                    string actualPath = filePath;
                    var size = new OpenCvSharp.Size(width, height);

                    foreach (string codec in RecordingFormat.CodecCandidates(filePath))
                    {
                        writer?.Dispose();
                        writer = null;
                        try
                        {
                            var candidate = new VideoWriter(
                                actualPath, RecordingFormat.FourCC(codec), fps, size);
                            if (candidate.IsOpened())
                            {
                                writer = candidate;
                                break;
                            }
                            candidate.Dispose();
                        }
                        catch
                        {
                            // 尝试下一个编码器
                        }
                    }

                    if (writer == null)
                    {
                        string? fallback = RecordingFormat.FallbackAviPath(filePath);
                        if (fallback == null) return false;
                        actualPath = fallback;
                        try
                        {
                            var candidate = new VideoWriter(
                                actualPath, RecordingFormat.FourCC("MJPG"), fps, size);
                            if (candidate.IsOpened()) writer = candidate;
                            else candidate.Dispose();
                        }
                        catch
                        {
                            writer = null;
                        }
                    }

                    if (writer == null)
                        return false;

                    _writer = writer;
                    _outputPath = actualPath;
                    _frameWidth = width;
                    _frameHeight = height;
                    DroppedFrames = 0;
                    _isRecording = true;
                    started = true;
                }
                catch
                {
                    _writer?.Dispose();
                    _writer = null;
                    _isRecording = false;
                    return false;
                }
            }

            // 在锁外触发事件，避免订阅者阻塞时卡住写帧线程
            if (started)
                OnRecordingStateChanged?.Invoke(true);
            return started;
        }

        /// <summary>写入一帧到视频文件</summary>
        public void WriteFrame(Mat frame)
        {
            if (!_isRecording || frame == null || frame.Empty())
                return;

            // 全部访问都在锁内完成：避免 StopRecording 并发把 _writer 置空
            lock (_lock)
            {
                var writer = _writer;
                if (!_isRecording || writer == null)
                    return;

                // 运行中分辨率变化会让 VideoWriter 静默丢弃每一帧，必须显式拦截并计数
                if (frame.Width != _frameWidth || frame.Height != _frameHeight)
                {
                    DroppedFrames++;
                    return;
                }

                try
                {
                    if (!writer.Write(frame))
                        DroppedFrames++;
                }
                catch
                {
                    DroppedFrames++;
                }
            }
        }

        /// <summary>停止录制并关闭文件</summary>
        public void StopRecording()
        {
            lock (_lock)
            {
                if (!_isRecording)
                    return;

                _isRecording = false;
                var writer = _writer;
                _writer = null;
                // Release 释放原生资源，Dispose 释放托管包装（两者都需要）
                try { writer?.Release(); } catch { }
                writer?.Dispose();
            }

            OnRecordingStateChanged?.Invoke(false);
        }

        /// <summary>释放资源</summary>
        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
            }
            StopRecording();
            GC.SuppressFinalize(this);
        }
    }
}