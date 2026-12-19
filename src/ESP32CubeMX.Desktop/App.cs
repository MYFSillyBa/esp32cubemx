using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Media;

namespace ESP32CubeMX.Desktop;

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Light;
        Resources["SystemAccentColor"] = Color.Parse("#28778C");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            AppIntegration.Attach(window);
            desktop.MainWindow = window;
            if (desktop.Args is { Length: > 0 } && File.Exists(desktop.Args[0]))
                window.OpenProject(desktop.Args[0]);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
