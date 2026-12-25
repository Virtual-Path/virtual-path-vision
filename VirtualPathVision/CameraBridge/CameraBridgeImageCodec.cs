using System;
using System.IO;
using OpenCvSharp;
using VirtualPathVision.Vision3D;

namespace VirtualPathVision.CameraBridge;

/// <summary>
/// Decoding helpers for CameraBridge payloads: 16-bit greyscale PNG depth maps in millimetres
/// and JPEG/PNG colour frames. Uses OpenCvSharp (already referenced by the app and tests).
/// </summary>
public static class CameraBridgeImageCodec
{
    /// <summary>
    /// Decodes a 16-bit greyscale PNG (as served by <c>/cam1/depth</c>) into raw millimetre values,
    /// row-major, top-down. Value <c>0</c> means invalid/background.
    /// </summary>
    /// <exception cref="InvalidDataException">Payload is empty, not an image, or not 16-bit greyscale.</exception>
    public static ushort[] DecodeDepthPng16(byte[] pngBytes, out int width, out int height)
    {
        if (pngBytes == null) throw new ArgumentNullException(nameof(pngBytes));
        if (pngBytes.Length == 0) throw new InvalidDataException("Depth PNG payload is empty.");

        using Mat decoded = Cv2.ImDecode(pngBytes, ImreadModes.Unchanged);
        if (decoded.Empty() || decoded.Width <= 0 || decoded.Height <= 0)
            throw new InvalidDataException("Depth payload is not a readable PNG image.");
        if (decoded.Type() != MatType.CV_16UC1)
            throw new InvalidDataException($"Depth PNG must be 16-bit greyscale (CV_16UC1), got {decoded.Type()}.");

        width = decoded.Width;
        height = decoded.Height;

        using Mat continuous = decoded.Clone();
        if (!continuous.GetArray(out ushort[] data) || data.Length != width * height)
            throw new InvalidDataException("Depth PNG pixel buffer could not be read.");

        return data;
    }

    /// <summary>Decodes a 16-bit depth PNG into a <see cref="DepthFrame"/> in millimetres.</summary>
    public static DepthFrame DecodeDepthPng(byte[] pngBytes)
    {
        ushort[] mm = DecodeDepthPng16(pngBytes, out int width, out int height);
        var depth = new float[mm.Length];
        for (int i = 0; i < mm.Length; i++)
            depth[i] = mm[i];
        return new DepthFrame(width, height, depth);
    }

    /// <summary>Decodes a JPEG/PNG colour image into tightly packed RGB bytes.</summary>
    public static ColorFrame DecodeColor(byte[] imageBytes)
    {
        if (imageBytes == null) throw new ArgumentNullException(nameof(imageBytes));
        if (imageBytes.Length == 0) throw new InvalidDataException("Image payload is empty.");

        using Mat source = Cv2.ImDecode(imageBytes, ImreadModes.Color);
        if (source.Empty() || source.Width <= 0 || source.Height <= 0)
            throw new InvalidDataException("Payload is not a readable JPEG/PNG image.");

        using var rgb = new Mat();
        switch (source.Channels())
        {
            case 3:
                Cv2.CvtColor(source, rgb, ColorConversionCodes.BGR2RGB);
                break;
            case 4:
                Cv2.CvtColor(source, rgb, ColorConversionCodes.BGRA2RGB);
                break;
            case 1:
                Cv2.CvtColor(source, rgb, ColorConversionCodes.GRAY2RGB);
                break;
            default:
                throw new InvalidDataException($"Unsupported colour image channel count {source.Channels()}.");
        }

        using Mat contiguous = rgb.Clone();
        if (!contiguous.GetArray(out Vec3b[] pixels) || pixels.Length != source.Width * source.Height)
            throw new InvalidDataException("Colour image pixel buffer could not be read.");

        var data = new byte[source.Width * source.Height * 3];
        for (int i = 0; i < pixels.Length; i++)
        {
            data[i * 3] = pixels[i].Item0;
            data[i * 3 + 1] = pixels[i].Item1;
            data[i * 3 + 2] = pixels[i].Item2;
        }

        return new ColorFrame(source.Width, source.Height, data);
    }

    /// <summary>
    /// Decodes a JPEG/PNG image to a single-channel 8-bit grey <see cref="Mat"/>.
    /// The caller owns and must dispose the returned matrix.
    /// </summary>
    public static Mat DecodeGray(byte[] imageBytes)
    {
        if (imageBytes == null) throw new ArgumentNullException(nameof(imageBytes));
        if (imageBytes.Length == 0) throw new InvalidDataException("Image payload is empty.");

        Mat gray = Cv2.ImDecode(imageBytes, ImreadModes.Grayscale);
        if (gray.Empty() || gray.Width <= 0 || gray.Height <= 0)
        {
            gray.Dispose();
            throw new InvalidDataException("Payload is not a readable JPEG/PNG image.");
        }
        return gray;
    }
}
