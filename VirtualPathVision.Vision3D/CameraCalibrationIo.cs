using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace VirtualPathVision.Vision3D;

/// <summary>
/// Camera calibration export in common robotics/vision formats:
/// OpenCV 4.x FileStorage YAML and ROS <c>sensor_msgs/CameraInfo</c> YAML.
/// </summary>
public static class CameraCalibrationIo
{
    public static string ToOpenCvYaml(CameraIntrinsics camera, int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Image size must be positive");
        var inv = CultureInfo.InvariantCulture;
        string F(float v) => v.ToString("R", inv);
        var sb = new StringBuilder();
        sb.AppendLine("%YAML:1.0");
        sb.AppendLine("---");
        sb.AppendLine($"image_width: {width}");
        sb.AppendLine($"image_height: {height}");
        sb.AppendLine("camera_matrix: !!opencv-matrix");
        sb.AppendLine("   rows: 3");
        sb.AppendLine("   cols: 3");
        sb.AppendLine("   dt: d");
        sb.AppendLine($"   data: [ {F(camera.Fx)}, 0., {F(camera.Cx)}, 0., {F(camera.Fy)}, {F(camera.Cy)}, 0., 0., 1. ]");
        sb.AppendLine("distortion_coefficients: !!opencv-matrix");
        sb.AppendLine("   rows: 1");
        sb.AppendLine("   cols: 5");
        sb.AppendLine("   dt: d");
        sb.AppendLine($"   data: [ {F(camera.K1)}, {F(camera.K2)}, {F(camera.P1)}, {F(camera.P2)}, 0. ]");
        return sb.ToString();
    }

    public static string ToRosCameraInfoYaml(CameraIntrinsics camera, int width, int height,
        string cameraName = "virtual_path_vision")
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Image size must be positive");
        var inv = CultureInfo.InvariantCulture;
        string F(float v) => v.ToString("R", inv);
        string name = string.IsNullOrWhiteSpace(cameraName) ? "virtual_path_vision" : cameraName.Trim();
        var sb = new StringBuilder();
        sb.AppendLine($"image_width: {width}");
        sb.AppendLine($"image_height: {height}");
        sb.AppendLine($"camera_name: {name}");
        sb.AppendLine("camera_matrix:");
        sb.AppendLine("  rows: 3");
        sb.AppendLine("  cols: 3");
        sb.AppendLine($"  data: [{F(camera.Fx)}, 0, {F(camera.Cx)}, 0, {F(camera.Fy)}, {F(camera.Cy)}, 0, 0, 1]");
        sb.AppendLine("distortion_model: plumb_bob");
        sb.AppendLine("distortion_coefficients:");
        sb.AppendLine("  rows: 1");
        sb.AppendLine("  cols: 5");
        sb.AppendLine($"  data: [{F(camera.K1)}, {F(camera.K2)}, {F(camera.P1)}, {F(camera.P2)}, 0]");
        sb.AppendLine("rectification_matrix:");
        sb.AppendLine("  rows: 3");
        sb.AppendLine("  cols: 3");
        sb.AppendLine("  data: [1, 0, 0, 0, 1, 0, 0, 0, 1]");
        sb.AppendLine("projection_matrix:");
        sb.AppendLine("  rows: 3");
        sb.AppendLine("  cols: 4");
        sb.AppendLine($"  data: [{F(camera.Fx)}, 0, {F(camera.Cx)}, 0, 0, {F(camera.Fy)}, {F(camera.Cy)}, 0, 0, 0, 1, 0]");
        return sb.ToString();
    }

    public static void SaveOpenCvYaml(string path, CameraIntrinsics camera, int width, int height)
        => File.WriteAllText(path, ToOpenCvYaml(camera, width, height), new UTF8Encoding(false));

    public static void SaveRosCameraInfoYaml(string path, CameraIntrinsics camera, int width, int height,
        string cameraName = "virtual_path_vision")
        => File.WriteAllText(path, ToRosCameraInfoYaml(camera, width, height, cameraName), new UTF8Encoding(false));
}
