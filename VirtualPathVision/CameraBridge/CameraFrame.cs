using System;
using VirtualPathVision.Vision3D;

namespace VirtualPathVision.CameraBridge;

/// <summary>
/// One coherent capture from the CameraBridge: RGB JPEG bytes (aligned with the depth frame),
/// a 16-bit depth frame converted to millimetres, and the intrinsics document in force.
/// </summary>
/// <param name="CameraId">Camera path segment / identifier</param>
/// <param name="Sequence">Monotonic per-client capture sequence (1-based)</param>
/// <param name="TimestampUtc">UTC capture timestamp</param>
/// <param name="RgbJpeg">JPEG bytes of the colour frame; empty when RGB was not requested</param>
/// <param name="Depth">Depth in millimetres (0 = invalid/background); null when depth was not paired</param>
/// <param name="Intrinsics">Pinhole intrinsics reported by the bridge</param>
/// <param name="Color">Decoded RGB colour frame when decoding was requested, otherwise null</param>
public sealed record CameraFrame(
    string CameraId,
    long Sequence,
    DateTimeOffset TimestampUtc,
    byte[] RgbJpeg,
    DepthFrame? Depth,
    CameraBridgeIntrinsics Intrinsics,
    ColorFrame? Color = null);
