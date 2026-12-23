using Avalonia;
using Avalonia.Headless;
using ESP32CubeMX.Desktop;

namespace ESP32CubeMX.UiSmoke;

// The production application/theme, real Skia rendering, synthetic desktop input.
// No mouse/keyboard events are sent to Windows or to windows outside this process.
internal static class UiSmokeApp
{
    internal static void Start() => AppBuilder.Configure<App>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .SetupWithoutStarting();
}
