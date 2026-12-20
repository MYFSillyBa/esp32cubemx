using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ESP32CubeMX.Desktop;

internal static class Ui
{
    public static readonly IBrush Ink = Brush.Parse("#233442");
    public static readonly IBrush Muted = Brush.Parse("#526575");
    public static readonly IBrush Accent = Brush.Parse("#166B85");
    public static readonly IBrush Panel = Brushes.White;
    public static readonly IBrush Edge = Brush.Parse("#D5DDE3");
    public static readonly IBrush Page = Brush.Parse("#EAF0F3");
    public static readonly IBrush Subtle = Brush.Parse("#F3F6F8");
    public static readonly IBrush BrandYellow = Brush.Parse("#F5C542");
    public static readonly IBrush BrandYellowSoft = Brush.Parse("#FFF6DD");
    public static readonly IBrush BrandYellowInk = Brush.Parse("#8A6416");
    private static WindowIcon? appIcon;
    private static Bitmap? appBitmap;

    public static Bitmap AppBitmap => appBitmap ??= new Bitmap(AssetLoader.Open(new Uri("avares://ESP32CubeMX/Assets/app.png")));

    public static WindowIcon AppIcon => appIcon ??= new WindowIcon(
        AssetLoader.Open(new Uri("avares://ESP32CubeMX/Assets/app.png")));

    public static void OpenUrl(string url) => System.Diagnostics.Process.Start(
        new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
}
