using System;
using System.Windows;
using System.Windows.Media;

namespace VirtualPathVision.Helpers;

/// <summary>
/// Attached property that clips a <see cref="FrameworkElement"/> to a rounded
/// rectangle matching its current size. WPF <c>Border.CornerRadius</c> only
/// rounds the border's own background/stroke and does not round-clip children
/// (ClipToBounds is rectangular), so opaque children such as images, custom
/// canvases, list boxes or scroll viewers poke out of card corners. Apply this
/// to the inner child with radius = outer radius - border thickness.
/// </summary>
public static class RoundedClip
{
    public static readonly DependencyProperty RadiusProperty =
        DependencyProperty.RegisterAttached(
            "Radius",
            typeof(double),
            typeof(RoundedClip),
            new PropertyMetadata(0d, OnRadiusChanged));

    public static double GetRadius(DependencyObject element)
        => element == null ? 0d : (double)element.GetValue(RadiusProperty);

    public static void SetRadius(DependencyObject element, double value)
        => element?.SetValue(RadiusProperty, value);

    private static void OnRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.SizeChanged -= OnSizeChanged;
        double radius = e.NewValue is double value ? value : 0d;
        if (radius > 0 && !double.IsNaN(radius) && !double.IsInfinity(radius))
        {
            element.SizeChanged += OnSizeChanged;
            ApplyClip(element, radius);
        }
        else
        {
            element.Clip = null;
        }
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement element)
            ApplyClip(element, GetRadius(element));
    }

    private static void ApplyClip(FrameworkElement element, double radius)
    {
        double width = element.ActualWidth;
        double height = element.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            element.Clip = null;
            return;
        }
        double r = Math.Min(radius, Math.Min(width, height) / 2d);
        var geometry = new RectangleGeometry(new Rect(0, 0, width, height), r, r);
        geometry.Freeze();
        element.Clip = geometry;
    }
}
