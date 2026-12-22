using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VirtualPathVision.Vision3D;

namespace VirtualPathVision.Views.Controls;

public enum PointColorMode
{
    Height,
    CloudColors,
    Single
}

/// <summary>
/// Software-rendered interactive 3D point cloud viewer.
/// Left drag rotates, right drag pans, wheel zooms, double click resets.
/// </summary>
public sealed class PointCloudView : FrameworkElement
{
    private const int BackgroundColor = unchecked((int)0xFF12151A);
    private PointCloud3D? _cloud;
    private PointCloud3D? _overlay;
    private TriangleMesh? _mesh;
    private PointColorMode _colorMode = PointColorMode.Height;
    private bool _showMesh;
    private string _hintText = "Left drag: rotate   Wheel: zoom   Right drag: pan   Double click: reset";

    private WriteableBitmap? _bitmap;
    private int[]? _pixels;
    private int _bitmapWidth;
    private int _bitmapHeight;
    private bool _viewValid;

    private float _yaw = 0.65f;
    private float _pitch = 0.45f;
    private float _zoom = 1f;
    private float _panX;
    private float _panY;
    private float _centerX;
    private float _centerY;
    private float _centerZ;
    private float _radius = 1f;
    private float _minZ;
    private float _maxZ = 1f;

    private Point _lastMouse;
    private Point _pressPoint;
    private bool _rotating;
    private bool _panning;
    private bool _moved;
    private Vector3 _pickedPoint;
    private bool _hasPicked;

    public event Action<Vector3>? PointPicked;

    private readonly struct RenderPoint
    {
        public RenderPoint(int x, int y, int color, float depth)
        {
            X = x; Y = y; Color = color; Depth = depth;
        }
        public int X { get; }
        public int Y { get; }
        public int Color { get; }
        public float Depth { get; }
    }

    public PointCloud3D? Cloud
    {
        get => _cloud;
        set
        {
            _cloud = value;
            _overlay = null;
            _mesh = null;
            _viewValid = false;
            InvalidateVisual();
        }
    }

    public PointCloud3D? Overlay
    {
        get => _overlay;
        set { _overlay = value; InvalidateVisual(); }
    }

    public TriangleMesh? Mesh
    {
        get => _mesh;
        set { _mesh = value; InvalidateVisual(); }
    }

    public PointColorMode ColorMode
    {
        get => _colorMode;
        set { _colorMode = value; InvalidateVisual(); }
    }

    public bool ShowMesh
    {
        get => _showMesh;
        set { _showMesh = value; InvalidateVisual(); }
    }

    public string HintText
    {
        get => _hintText;
        set { _hintText = value ?? string.Empty; InvalidateVisual(); }
    }

    public bool HasContent => (_cloud != null && _cloud.Count > 0) || (_overlay != null && _overlay.Count > 0);

    public void ResetView()
    {
        _yaw = 0.65f;
        _pitch = 0.45f;
        _zoom = 1f;
        _panX = 0f;
        _panY = 0f;
        _viewValid = false;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2)
        {
            ResetView();
            e.Handled = true;
            return;
        }
        _rotating = true;
        _lastMouse = e.GetPosition(this);
        _pressPoint = _lastMouse;
        _moved = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        _panning = true;
        _lastMouse = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _rotating = false;
        if (!_moved) PickAt(e.GetPosition(this));
        if (!_panning) ReleaseMouseCapture();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        _panning = false;
        if (!_rotating) ReleaseMouseCapture();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_rotating && !_panning) return;
        var pos = e.GetPosition(this);
        float dx = (float)(pos.X - _lastMouse.X);
        float dy = (float)(pos.Y - _lastMouse.Y);
        _lastMouse = pos;
        if (_rotating)
        {
            if (Math.Abs(pos.X - _pressPoint.X) > 3 || Math.Abs(pos.Y - _pressPoint.Y) > 3) _moved = true;
            _yaw += dx * 0.009f;
            _pitch = Math.Clamp(_pitch + dy * 0.009f, -1.55f, 1.55f);
        }
        if (_panning)
        {
            _panX += dx;
            _panY += dy;
        }
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.1f : 0.9f), 0.15f, 12f);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        int w = (int)Math.Round(ActualWidth);
        int h = (int)Math.Round(ActualHeight);
        if (w <= 0 || h <= 0) return;
        EnsureTarget(w, h);
        if (_pixels == null || _bitmap == null) return;

        Array.Fill(_pixels, BackgroundColor);
        if (!_viewValid) RecomputeView();
        float scale = Math.Min(w, h) * 0.42f * _zoom / Math.Max(_radius, 1e-4f);

        if (_showMesh && _mesh != null && _mesh.TriangleCount > 0)
            DrawMesh(_mesh, w, h, scale);

        if (_cloud != null && _cloud.Count > 0)
        {
            int baseColor = _colorMode == PointColorMode.Single ? unchecked((int)0xFFDDE5F2) : 0;
            DrawPointCloud(_cloud, w, h, scale, baseColor, _colorMode != PointColorMode.Height);
        }
        if (_overlay != null && _overlay.Count > 0)
            DrawPointCloud(_overlay, w, h, scale, unchecked((int)0xFF39E07A), false, true);

        _bitmap.WritePixels(new Int32Rect(0, 0, w, h), _pixels, w * 4, 0);
        dc.DrawImage(_bitmap, new Rect(0, 0, ActualWidth, ActualHeight));
        DrawHud(dc, w, h);
    }

    private void PickAt(Point screen)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        int w = (int)Math.Round(ActualWidth), h = (int)Math.Round(ActualHeight);
        if (!_viewValid) RecomputeView();
        float scale = Math.Min(w, h) * 0.42f * _zoom / Math.Max(_radius, 1e-4f);
        double bestDistSq = 10.0 * 10.0;
        float bestDepth = float.PositiveInfinity;
        bool found = false;
        Vector3 bestPoint = default;
        void Check(PointCloud3D? cloud)
        {
            if (cloud == null) return;
            for (int i = 0; i < cloud.Count; i++)
            {
                Project(cloud.Points[i], w, h, scale, out int sx, out int sy, out float depth);
                double dx = sx - screen.X, dy = sy - screen.Y;
                double d2 = dx * dx + dy * dy;
                if (d2 > bestDistSq) continue;
                // 同一屏幕像素上多个点重叠时，优先拾取离相机更近的点
                if (d2 < bestDistSq - 0.01 || depth < bestDepth)
                {
                    bestDistSq = d2;
                    bestDepth = depth;
                    bestPoint = cloud.Points[i];
                    found = true;
                }
            }
        }
        Check(_cloud);
        Check(_overlay);
        if (!found) return;
        _pickedPoint = bestPoint;
        _hasPicked = true;
        PointPicked?.Invoke(bestPoint);
        InvalidateVisual();
    }

    private void EnsureTarget(int w, int h)
    {
        if (_bitmap != null && _bitmapWidth == w && _bitmapHeight == h) return;
        _bitmapWidth = w;
        _bitmapHeight = h;
        _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        _pixels = new int[w * h];
    }

    private void RecomputeView()
    {
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        bool any = false;
        void Include(PointCloud3D? cloud)
        {
            if (cloud == null) return;
            foreach (var p in cloud.Points)
            {
                any = true;
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                if (p.Z > maxZ) maxZ = p.Z;
            }
        }
        Include(_cloud);
        Include(_overlay);
        if (!any)
        {
            _centerX = _centerY = _centerZ = 0f;
            _radius = 1f;
            _minZ = 0f;
            _maxZ = 1f;
            _viewValid = true;
            return;
        }
        _centerX = (minX + maxX) * 0.5f;
        _centerY = (minY + maxY) * 0.5f;
        _centerZ = (minZ + maxZ) * 0.5f;
        float dx = maxX - minX, dy = maxY - minY, dz = maxZ - minZ;
        _radius = 0.5f * MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (_radius < 1e-4f) _radius = 1f;
        _minZ = minZ;
        _maxZ = maxZ;
        _viewValid = true;
    }

    private void RotatePoint(Vector3 p, out float x, out float y, out float depth)
    {
        float px = p.X - _centerX;
        float py = p.Y - _centerY;
        float pz = p.Z - _centerZ;
        float cy = MathF.Cos(_yaw), sy = MathF.Sin(_yaw);
        float cp = MathF.Cos(_pitch), sp = MathF.Sin(_pitch);
        float x1 = px * cy + pz * sy;
        float z1 = -px * sy + pz * cy;
        float y2 = py * cp - z1 * sp;
        float z2 = py * sp + z1 * cp;
        x = x1;
        y = y2;
        depth = z2;
    }

    private void Project(Vector3 p, int w, int h, float scale, out int sx, out int sy, out float depth)
    {
        RotatePoint(p, out float x, out float y, out depth);
        sx = (int)MathF.Round(w * 0.5f + _panX + x * scale);
        sy = (int)MathF.Round(h * 0.5f + _panY + y * scale);
    }

    private void DrawPointCloud(PointCloud3D cloud, int w, int h, float scale, int fixedColor,
        bool useCloudColors, bool overrideColor = false)
    {
        if (_pixels == null) return;
        var list = new List<RenderPoint>(cloud.Count);
        bool hasColors = useCloudColors && cloud.Colors != null && cloud.Colors.Count == cloud.Count;
        float zRange = _maxZ - _minZ;
        for (int i = 0; i < cloud.Count; i++)
        {
            Project(cloud.Points[i], w, h, scale, out int sx, out int sy, out float depth);
            if (sx < -4 || sy < -4 || sx >= w + 4 || sy >= h + 4) continue;
            int color;
            if (overrideColor)
            {
                color = fixedColor;
            }
            else if (hasColors)
            {
                var c = cloud.Colors![i];
                int r = (int)Math.Clamp(c.X * 255f, 0, 255);
                int g = (int)Math.Clamp(c.Y * 255f, 0, 255);
                int b = (int)Math.Clamp(c.Z * 255f, 0, 255);
                color = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
            }
            else if (_colorMode == PointColorMode.Height
                || (_colorMode == PointColorMode.CloudColors && !hasColors))
            {
                // 未携带颜色的点云选择"点云颜色"时回退到高度着色，避免固定颜色 0 导致整片点不可见
                float t = zRange > 1e-5f ? (cloud.Points[i].Z - _minZ) / zRange : 0.5f;
                color = HeightColor(Math.Clamp(t, 0f, 1f));
            }
            else
            {
                color = fixedColor;
            }
            list.Add(new RenderPoint(sx, sy, color, depth));
        }
        list.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        foreach (var rp in list)
        {
            PutPixel(rp.X, rp.Y, rp.Color);
            PutPixel(rp.X + 1, rp.Y, rp.Color);
            PutPixel(rp.X, rp.Y + 1, rp.Color);
            PutPixel(rp.X + 1, rp.Y + 1, rp.Color);
        }
    }

    private static int HeightColor(float t)
    {
        int r, g, b;
        if (t < 0.33f)
        {
            float k = t / 0.33f;
            r = (int)(40 + (0 - 40) * k);
            g = (int)(110 + (220 - 110) * k);
            b = (int)(220 - 35 * k);
        }
        else if (t < 0.66f)
        {
            float k = (t - 0.33f) / 0.33f;
            r = (int)(0 + 255 * k);
            g = 220;
            b = (int)(220 - 220 * k);
        }
        else
        {
            float k = (t - 0.66f) / 0.34f;
            r = 255;
            g = (int)(220 + (60 - 220) * k);
            b = (int)(0 + 40 * k);
        }
        return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
    }

    private void DrawMesh(TriangleMesh mesh, int w, int h, float scale)
    {
        if (_pixels == null) return;
        int color = unchecked((int)0xFF3C78C8);
        var indices = mesh.Indices;
        var vertices = mesh.Vertices;
        for (int i = 0; i + 2 < indices.Count; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if ((uint)a >= (uint)vertices.Count || (uint)b >= (uint)vertices.Count || (uint)c >= (uint)vertices.Count) continue;
            Project(vertices[a], w, h, scale, out int ax, out int ay, out _);
            Project(vertices[b], w, h, scale, out int bx, out int by, out _);
            Project(vertices[c], w, h, scale, out int cx, out int cy, out _);
            DrawLine(ax, ay, bx, by, color);
            DrawLine(bx, by, cx, cy, color);
            DrawLine(cx, cy, ax, ay, color);
        }
    }

    private void DrawLine(int x0, int y0, int x1, int y1, int color)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        int guard = 0;
        while (guard++ < 4096)
        {
            PutPixel(x0, y0, color);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    private void PutPixel(int x, int y, int color)
    {
        if (_pixels == null || _bitmapWidth <= 0 || _bitmapHeight <= 0) return;
        if (x < 0 || y < 0 || x >= _bitmapWidth || y >= _bitmapHeight) return;
        _pixels[y * _bitmapWidth + x] = color;
    }

    private void DrawHud(DrawingContext dc, int w, int h)
    {
        // Orientation gizmo in the bottom-right corner.
        var origin = new Point(w - 54, h - 46);
        (Vector3 Axis, Brush Brush, string Label)[] axes =
        {
            (Vector3.UnitX, new SolidColorBrush(Color.FromRgb(255, 95, 86)), "X"),
            (Vector3.UnitY, new SolidColorBrush(Color.FromRgb(90, 220, 120)), "Y"),
            (Vector3.UnitZ, new SolidColorBrush(Color.FromRgb(80, 150, 255)), "Z")
        };
        foreach (var axis in axes)
        {
            Vector3 v = axis.Axis;
            float cy = MathF.Cos(_yaw), sy = MathF.Sin(_yaw);
            float cp = MathF.Cos(_pitch), sp = MathF.Sin(_pitch);
            float x1 = v.X * cy + v.Z * sy;
            float z1 = -v.X * sy + v.Z * cy;
            float y2 = v.Y * cp - z1 * sp;
            var end = new Point(origin.X + x1 * 24f, origin.Y + y2 * 24f);
            dc.DrawLine(new Pen(axis.Brush, 2), origin, end);
            var text = new FormattedText(axis.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10, axis.Brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(end.X + 2, end.Y - 7));
        }
        if (_hasPicked)
        {
            if (w > 0 && h > 0)
            {
                float scale = Math.Min(w, h) * 0.42f * _zoom / Math.Max(_radius, 1e-4f);
                Project(_pickedPoint, w, h, scale, out int px, out int py, out _);
                var pen = new Pen(new SolidColorBrush(Color.FromRgb(255, 214, 64)), 1.5);
                dc.DrawEllipse(null, pen, new Point(px, py), 5, 5);
                dc.DrawLine(pen, new Point(px - 9, py), new Point(px + 9, py));
                dc.DrawLine(pen, new Point(px, py - 9), new Point(px, py + 9));
            }
        }
        if (!string.IsNullOrWhiteSpace(_hintText))
        {
            var text = new FormattedText(_hintText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11, new SolidColorBrush(Color.FromRgb(155, 165, 180)),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(12, h - 24));
        }
        if (_cloud == null && _overlay == null)
        {
            var text = new FormattedText("No point cloud loaded", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 14, new SolidColorBrush(Color.FromRgb(120, 130, 145)),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point((w - text.Width) * 0.5, (h - text.Height) * 0.5));
        }
    }
}
