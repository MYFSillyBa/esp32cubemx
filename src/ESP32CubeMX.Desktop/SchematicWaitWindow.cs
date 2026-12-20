using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>Shown only after the user asks to import/update. The loopback endpoint lives while this dialog is open.</summary>
internal sealed class SchematicWaitWindow : Window
{
    public SchematicWaitWindow(int port)
    {
        Title = "等待嘉立创EDA连接";
        Icon = Ui.AppIcon;
        Width = 580;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        ShowInTaskbar = false;
        Background = Ui.Panel;
        Foreground = Ui.Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

        var stack = new StackPanel { Margin = new Thickness(24), Spacing = 13 };
        stack.Children.Add(new TextBlock { Text = "等待嘉立创EDA插件接入…", FontSize = 22, FontWeight = FontWeight.SemiBold, Foreground = Ui.Ink });
        stack.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 2, 0, 4) });
        stack.Children.Add(Body("1. 确认嘉立创EDA专业版已安装并启用扩展 ESP32CubeMX Connector。"));
        stack.Children.Add(Body("2. 在扩展管理器的“配置”中勾选“允许外部交互”。"));
        stack.Children.Add(Body("3. 在嘉立创EDA中打开要同步的原理图工程。"));
        stack.Children.Add(Body("4. 点顶部菜单 ESP32CubeMX Connector → “开始连接 ESP32CubeMX”。"));
        stack.Children.Add(new Border
        {
            Background = Ui.Subtle, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
            Padding = new Thickness(11, 9), Child = Body("连接成功后会自动读取当前原理图并打开预览，无需手动保存或导出。也可以先点插件菜单再点软件里的“从嘉立创更新配置”。")
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"仅本机回环地址 127.0.0.1:{port} · 只在本次点击后的等待期间开放 · 取消或软件关闭后立即停止监听",
            Foreground = Ui.Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button
        {
            Content = "取消等待", Padding = new Thickness(18, 8), CornerRadius = new CornerRadius(8)
        };
        cancel.Click += (_, _) => Close(false);
        actions.Children.Add(cancel);
        stack.Children.Add(actions);
        Content = stack;
    }

    private static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Ink, FontSize = 13 };
}
