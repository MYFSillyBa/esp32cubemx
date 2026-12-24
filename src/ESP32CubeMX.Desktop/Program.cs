using Avalonia;

namespace ESP32CubeMX.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            if (args.Length > 0 && args[0] == "--maintain-shortcuts")
                return args.Length == 4 ? WindowsShellBrand.Maintain(args[1], args[2], args[3]) : 2;
            WindowsShellBrand.Initialize();
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .LogToTrace();
}
