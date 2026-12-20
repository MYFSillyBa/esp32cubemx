using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed class WelcomePage : UserControl
{
    public event Action? NewRequested;
    public event Action? OpenRequested;
    public event Action? ImportRequested;
    public event Action? ImportFileRequested;

    public WelcomePage()
    {
        var card = new Border
        {
            MaxWidth = 900,
            Margin = new Thickness(32),
            Padding = new Thickness(48, 42, 48, 38),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Ui.Panel,
            BorderBrush = Ui.Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18)
        };
        var stack = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new Border
        {
            Width = 76, Height = 76, CornerRadius = new CornerRadius(18), Background = Ui.BrandYellow,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Image { Source=Ui.AppBitmap,Stretch=Stretch.Uniform },ClipToBounds=true
        });
        stack.Children.Add(new TextBlock
        {
            Text = "欢迎使用 ESP32CubeMX", FontSize = 30, FontWeight = FontWeight.SemiBold, Foreground = Ui.Ink,
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(new TextBlock
        {
            Text = "选择芯片与封装，配置引脚、外设和时钟，生成 ESP-IDF 或 PlatformIO 工程。",
            FontSize = 13.5, Foreground = Ui.Muted, MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
        });
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var create = new Button
        {
            Content = "新建工程", Background = Ui.Accent, Foreground = Brushes.White, BorderThickness = new Thickness(0),
            Padding = new Thickness(24, 10), CornerRadius = new CornerRadius(9), FontSize = 14, FontWeight = FontWeight.SemiBold
        };
        create.Click += (_, _) => NewRequested?.Invoke();
        actions.Children.Add(create);
        var open = new Button
        {
            Content = "打开工程", Background = Ui.Panel, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1),
            Foreground = Ui.Ink, Padding = new Thickness(24, 10), CornerRadius = new CornerRadius(9), FontSize = 14
        };
        open.Click += (_, _) => OpenRequested?.Invoke();
        actions.Children.Add(open);
        var import = new Button
        {
            Content = "从嘉立创EDA导入", Background = Brush.Parse("#EAF6FA"), BorderBrush = Ui.Accent, BorderThickness = new Thickness(1),
            Foreground = Ui.Accent, Padding = new Thickness(20, 10), CornerRadius = new CornerRadius(9), FontSize = 14, FontWeight = FontWeight.SemiBold
        };
        import.Click += (_, _) => ImportRequested?.Invoke();
        actions.Children.Add(import);
        stack.Children.Add(actions);
        stack.Children.Add(new TextBlock
        {
            Text = "从嘉立创EDA导入需要专业版中已安装并启用 ESP32CubeMX Connector 扩展；也可以直接打开已保存的 .espmx 工程文件", Foreground = Ui.Muted, FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center
        });
        var importFile = new Button
        {
            Content = "导入原理图快照 JSON…", Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Ui.Accent, FontSize = 11.5, Padding = new Thickness(6, 0), HorizontalAlignment = HorizontalAlignment.Center
        };
        importFile.Click += (_, _) => ImportFileRequested?.Invoke();
        stack.Children.Add(importFile);
        var features = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        foreach (string text in new[]
        {
            $"{ChipCatalog.All.Count} 个 ESP32 目标",
            $"{PackageCatalog.All.Count(package => !package.IsModule)} 种芯片封装",
            $"{PackageCatalog.All.Count(package => package.IsModule)} 种 WROOM 模组",
            "ESP-IDF / PlatformIO"
        })
        {
            features.Children.Add(new Border
            {
                Background = Ui.Subtle, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(11, 6), Margin = new Thickness(4),
                Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = Ui.Muted }
            });
        }
        stack.Children.Add(features);
        card.Child = stack;
        Content = new Grid { Children = { card } };
    }
}
