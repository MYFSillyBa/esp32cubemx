using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Updater;

namespace ESP32CubeMX.Desktop;

internal enum SettingsResult
{
    Close,
    CheckUpdate
}

internal sealed class SettingsDialog : Window
{
    private static readonly IBrush Ink = Ui.Ink, Muted = Ui.Muted, Accent = Ui.Accent, Panel = Ui.Panel, Edge = Ui.Edge, Subtle = Ui.Subtle;
    private readonly UpdateManager updater;
    private readonly MainWindow mainWindow;

    public SettingsDialog(UpdateManager updater, Version version, MainWindow mainWindow)
    {
        this.updater = updater;
        this.mainWindow = mainWindow;
        Title = "设置";
        Icon = Ui.AppIcon;
        Width = 620;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        ShowInTaskbar = false;
        Background = Panel;
        Foreground = Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        Content = BuildContent(version);
    }

    public Task<SettingsResult> ShowForResultAsync(Window owner) => ShowDialog<SettingsResult>(owner);

    private Control BuildContent(Version version)
    {
        var root = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 14 };
        root.Children.Add(new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = "设置", FontSize = 22, FontWeight = FontWeight.SemiBold, Foreground = Ink },
                new TextBlock { Text = "软件更新、芯片资料与项目链接", FontSize = 12, Foreground = Muted }
            }
        });

        var update = new StackPanel { Spacing = 10 };
        update.Children.Add(SectionTitle("软件更新"));
        var versionRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        versionRow.Children.Add(new TextBlock { Text = $"当前版本 {version.ToString(3)}", FontSize = 13, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center });
        var check = PrimaryButton("检查更新");
        check.Click += (_, _) => Close(SettingsResult.CheckUpdate);
        Grid.SetColumn(check, 1);
        versionRow.Children.Add(check);
        update.Children.Add(versionRow);
        var auto = new CheckBox { Content = "每 1 分钟自动检测更新", IsChecked = updater.StartupCheckEnabled, FontSize = 12.5, Foreground = Ink };
        auto.IsCheckedChanged += (_, _) => updater.StartupCheckEnabled = auto.IsChecked == true;
        update.Children.Add(auto);
        if (updater.Scheduled is { } queued)
        {
            var scheduled = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
            var note = new TextBlock { Text = $"已安排 v{queued.Version.ToString(3)} 在下次启动时安装。", FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var cancelScheduled = SecondaryButton("取消安排");
            cancelScheduled.Click += (_, _) => { updater.ClearScheduled(); note.Text = "已取消下次启动安装。"; cancelScheduled.IsEnabled = false; };
            scheduled.Children.Add(note);
            Grid.SetColumn(cancelScheduled, 1);
            scheduled.Children.Add(cancelScheduled);
            update.Children.Add(scheduled);
        }
        root.Children.Add(Card(update));

        if (mainWindow.HasProject)
        {
            var chip = new StackPanel { Spacing = 10 };
            chip.Children.Add(SectionTitle("当前芯片"));
            var chipRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
            chipRow.Children.Add(new StackPanel
            {
                Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = mainWindow.CurrentChipName, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Ink },
                    new TextBlock { Text = "查看当前目标的官方芯片资料", FontSize = 12, Foreground = Muted }
                }
            });
            var docs = SecondaryButton("打开芯片资料 ↗");
            docs.Click += (_, _) => mainWindow.OpenCurrentChipDocumentation();
            Grid.SetColumn(docs, 1);
            chipRow.Children.Add(docs);
            chip.Children.Add(chipRow);
            root.Children.Add(Card(chip));
        }

        var developer = new StackPanel { Spacing = 12 };
        developer.Children.Add(SectionTitle("开发者与项目"));
        developer.Children.Add(LinkRow("GitHub", "MYFSillyBa", UpdateManager.GitHub, "https://github.com/MYFSillyBa"));
        developer.Children.Add(new Border { Height = 1, Background = Edge });
        developer.Children.Add(LinkRow("Gitee", "myfsillyb", UpdateManager.Gitee, "https://gitee.com/myfsillyb"));
        root.Children.Add(Card(developer));

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var close = SecondaryButton("关闭");
        close.IsCancel = true;
        close.Click += (_, _) => Close(SettingsResult.Close);
        footer.Children.Add(close);
        root.Children.Add(footer);
        return root;
    }

    private static Control LinkRow(string service, string account, string repositoryUrl, string profileUrl)
    {
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        row.Children.Add(new StackPanel
        {
            Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = service, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Ink },
                new TextBlock { Text = account, FontSize = 12, Foreground = Muted }
            }
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var repository = CompactButton("项目仓库 ↗");
        repository.Click += (_, _) => Ui.OpenUrl(repositoryUrl);
        ToolTip.SetTip(repository, repositoryUrl);
        var profile = CompactButton("个人主页 ↗");
        profile.Click += (_, _) => Ui.OpenUrl(profileUrl);
        ToolTip.SetTip(profile, profileUrl);
        buttons.Children.Add(repository);
        buttons.Children.Add(profile);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        return row;
    }

    private static TextBlock SectionTitle(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ink };
    private static Border Card(Control child) => new() { Background = Subtle, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 14), Child = child };

    private static Button SecondaryButton(string label) => new()
    {
        Content = label, Background = Panel, BorderBrush = Edge, BorderThickness = new Thickness(1),
        Foreground = Ink, Padding = new Thickness(14, 7), CornerRadius = new CornerRadius(8), FontSize = 12.5
    };

    private static Button CompactButton(string label) => new()
    {
        Content = label, Background = Panel, BorderBrush = Edge, BorderThickness = new Thickness(1),
        Foreground = Ink, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(8), FontSize = 12
    };

    private static Button PrimaryButton(string label) => new()
    {
        Content = label, Background = Accent, BorderThickness = new Thickness(0),
        Foreground = Brushes.White, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
        FontSize = 12.5, FontWeight = FontWeight.SemiBold
    };
}
