using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Reflection;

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
            var version=Assembly.GetExecutingAssembly().GetName().Version??new Version(0,1,0);
            var splash=new SplashWindow(version);
            bool handoff=false;
            // Closing the temporary splash must never trigger the application's shutdown.
            desktop.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow=splash;
            splash.Closed+=(_,_)=>{if(!handoff)desktop.Shutdown();};
            splash.Opened+=async (_,_)=>
            {
                long started=Stopwatch.GetTimestamp();
                // Let the splash paint before preparing the main window.
                await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                if(!splash.IsVisible)return;
                var window=new MainWindow();
                string? startup=desktop.Args?.FirstOrDefault(File.Exists);
                bool stm32=startup is not null&&(startup.EndsWith(".stmx",StringComparison.OrdinalIgnoreCase)||startup.EndsWith(".ioc",StringComparison.OrdinalIgnoreCase)||startup.EndsWith(".stm2mx",StringComparison.OrdinalIgnoreCase));
                if(startup is not null&&!stm32)window.OpenProject(startup);
                var remaining=TimeSpan.FromSeconds(1)-Stopwatch.GetElapsedTime(started);
                if(remaining>TimeSpan.Zero)await Task.Delay(remaining);
                if(!splash.IsVisible)return;
                AppIntegration.Attach(window);
                desktop.MainWindow=window;
                handoff=true;
                window.Show();
                splash.Close();
                desktop.ShutdownMode=ShutdownMode.OnMainWindowClose;
                if(stm32) _=window.OpenStm32Async(startup);
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
