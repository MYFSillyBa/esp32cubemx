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
                if(desktop.Args is { Length:>0 }&&File.Exists(desktop.Args[0]))window.OpenProject(desktop.Args[0]);
                var remaining=TimeSpan.FromSeconds(1)-Stopwatch.GetElapsedTime(started);
                if(remaining>TimeSpan.Zero)await Task.Delay(remaining);
                if(!splash.IsVisible)return;
                AppIntegration.Attach(window);
                desktop.MainWindow=window;
                handoff=true;
                window.Show();
                splash.Close();
                desktop.ShutdownMode=ShutdownMode.OnMainWindowClose;
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
