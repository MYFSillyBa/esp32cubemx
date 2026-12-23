using Avalonia;
using Avalonia.Input;

namespace ESP32CubeMX.Desktop;

/// <summary>The camera is independent of the visual tree, so pin selection/re-rendering cannot reset the user's view.</summary>
internal sealed class Stm32PackageCamera
{
    public const double MinimumZoom = 0.10, MaximumZoom = 16;
    private string? _device;
    public double Zoom { get; private set; } = 1;
    public Vector Pan { get; private set; }

    public void UseDevice(string id)
    {
        if (string.Equals(id, _device, StringComparison.Ordinal)) return;
        _device = id;
        Reset();
    }

    public void Reset() { Zoom = 1; Pan = default; }
    public void PanBy(Vector delta) => Pan += delta;

    public void ZoomAt(double requestedZoom, Point anchor, Size viewport)
    {
        if (!double.IsFinite(requestedZoom) || viewport.Width <= 0 || viewport.Height <= 0) return;
        var next = Math.Clamp(requestedZoom, MinimumZoom, MaximumZoom);
        var pivot = anchor - new Point(viewport.Width / 2, viewport.Height / 2);
        Pan = pivot + (Pan - pivot) * (next / Zoom);
        Zoom = next;
    }

    public static double WheelFactor(double deltaY) =>
        double.IsFinite(deltaY) ? Math.Pow(1.18, Math.Clamp(deltaY, -48, 48)) : 1;

    public (double Scale, Point Origin) Placement(Size viewport, Size drawing)
    {
        var fit = Math.Min(Math.Max(1, viewport.Width - 20) / Math.Max(1, drawing.Width),
                           Math.Max(1, viewport.Height - 16) / Math.Max(1, drawing.Height));
        var scale = fit * Zoom;
        return (scale, new Point((viewport.Width - drawing.Width * scale) / 2 + Pan.X,
                                 (viewport.Height - drawing.Height * scale) / 2 + Pan.Y));
    }
}

/// <summary>Decide clicks at release, never on press, so dragging a pin does not edit it.</summary>
internal sealed class PackagePointerGesture
{
    internal const double Threshold = 5; // device-independent pixels
    private Point _start, _last;
    public MouseButton Button { get; private set; } = MouseButton.None;
    public bool Dragging { get; private set; }
    public bool Begin(Point point, MouseButton button)
    {
        if (Button != MouseButton.None || button is not (MouseButton.Left or MouseButton.Right)) return false;
        _start = _last = point; Button = button; Dragging = false;
        return true;
    }
    public Vector Move(Point point)
    {
        if (Button == MouseButton.None) return default;
        double dx = point.X - _start.X, dy = point.Y - _start.Y;
        if (!Dragging && dx * dx + dy * dy < Threshold * Threshold) return default;
        Dragging = true;
        var delta = point - _last; _last = point;
        return delta;
    }
    public void Clear() { Button = MouseButton.None; Dragging = false; }
}
