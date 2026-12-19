using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace ESP32CubeMX.Desktop;

internal static class Ui
{
    public static readonly IBrush Ink = Brush.Parse("#263747");
    public static readonly IBrush Muted = Brush.Parse("#607484");
    public static readonly IBrush Accent = Brush.Parse("#22758D");
    public static readonly IBrush Panel = Brushes.White;
    public static readonly IBrush Edge = Brush.Parse("#D5DDE3");
    public static readonly IBrush Page = Brush.Parse("#E8EEF1");
    public static readonly IBrush Subtle = Brush.Parse("#F0F5F7");
    public static readonly IBrush BrandYellow = Brush.Parse("#F5C542");
    public static readonly IBrush BrandYellowSoft = Brush.Parse("#FFF6DD");
    public static readonly IBrush BrandYellowInk = Brush.Parse("#8A6416");
    private static WindowIcon? appIcon;

    public static WindowIcon AppIcon => appIcon ??= new WindowIcon(
        AssetLoader.Open(new Uri("avares://ESP32CubeMX/Assets/app.png")));

    public static void OpenUrl(string url) => System.Diagnostics.Process.Start(
        new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
}
