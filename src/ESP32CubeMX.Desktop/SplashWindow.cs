using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ESP32CubeMX.Desktop;

internal sealed class SplashWindow : Window
{
    public SplashWindow(Version version)
    {
        Title="SECubemx";
        Icon=Ui.AppIcon;
        Width=640;Height=360;
        CanResize=false;ShowInTaskbar=false;
        SystemDecorations=SystemDecorations.None;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=Brush.Parse("#E7F2F7");
        FontFamily=new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

        // Keep the SE badge as the primary visual, followed by the application name and installed version.
        var brand=new StackPanel{Spacing=9,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        brand.Children.Add(new Border
        {
            Width=92,Height=92,CornerRadius=new CornerRadius(20),ClipToBounds=true,
            HorizontalAlignment=HorizontalAlignment.Center,Background=Brushes.Transparent,
            Child=new Image{Source=Ui.AppBitmap,Stretch=Stretch.Uniform}
        });
        brand.Children.Add(new TextBlock{Text="SECubemx",FontSize=38,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink,TextAlignment=TextAlignment.Center});
        brand.Children.Add(new TextBlock{Text="STM32 / ESP32 硬件配置与工程生成",FontSize=15,Foreground=Ui.Accent,TextAlignment=TextAlignment.Center});

        var layout=new Grid{RowDefinitions=new("5,*,Auto")};
        layout.Children.Add(new Border{Background=Ui.Accent});
        Grid.SetRow(brand,1);layout.Children.Add(brand);
        var footer=new TextBlock{Text=$"v{version.ToString(3)}",FontSize=12,Foreground=Ui.Accent,Margin=new Thickness(26,0,26,22),HorizontalAlignment=HorizontalAlignment.Right};
        Grid.SetRow(footer,2);layout.Children.Add(footer);
        Content=new Border{BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),Child=layout};
    }
}
