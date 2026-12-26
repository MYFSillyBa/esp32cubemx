using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Updater;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed record SettingsInstallRequest(ReleaseUpdate Release,string InstallerPath);

internal sealed class SettingsDialog : Window
{
    private static readonly IBrush Ink = Ui.Ink, Muted = Ui.Muted, Accent = Ui.Accent, Panel = Ui.Panel, Edge = Ui.Edge, Subtle = Ui.Subtle;
    private readonly UpdateManager updater;
    private readonly MainWindow mainWindow;
    private readonly Version version;
    private readonly Func<IProgress<UpdateCheckProgress>,CancellationToken,Task<ReleaseUpdate?>> checkUpdate;
    private readonly CancellationTokenSource dialogLifetime;
    private readonly Button checkButton=PrimaryButton("检查更新"),viewUpdateButton=SecondaryButton("查看更新");
    private readonly ProgressBar checkProgress=new(){Minimum=0,Maximum=2,Height=8,MinHeight=8,Foreground=Accent,Background=Brush.Parse("#DFEAF0")};
    private readonly TextBlock checkTitle=new(){FontWeight=FontWeight.SemiBold,FontSize=12,Foreground=Ink},checkMessage=new(){FontSize=12,Foreground=Muted,TextWrapping=TextWrapping.Wrap},checkCount=new(){FontSize=11.5,Foreground=Muted,HorizontalAlignment=HorizontalAlignment.Right};
    private readonly StackPanel checkFeedback=new(){Spacing=8,IsVisible=false};
    private ReleaseUpdate? availableRelease;
    private bool checking,closed;

    public SettingsDialog(UpdateManager updater, Version version, MainWindow mainWindow,Func<IProgress<UpdateCheckProgress>,CancellationToken,Task<ReleaseUpdate?>> checkUpdate,CancellationToken lifetime,bool openAi=false,AiConnectionSettings? aiSettings=null)
    {
        this.updater = updater;
        this.mainWindow = mainWindow;
        this.version=version;
        this.checkUpdate=checkUpdate;
        dialogLifetime=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        Title = "设置";
        Icon = Ui.AppIcon;
        Width = 620;
        SizeToContent = SizeToContent.Height;
        MaxHeight=Math.Max(360,mainWindow.Bounds.Height-20);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        ShowInTaskbar = false;
        Background = Panel;
        Foreground = Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        var tabs=new TabControl{Margin=new Thickness(12,8,12,0)};
        tabs.Items.Add(new TabItem{Header="常规",Content=BuildContent(version)});
        tabs.Items.Add(new TabItem{Header="AI 配置",Content=new AiSettingsPage(Close,dialogLifetime.Token,aiSettings)});
        tabs.SelectedIndex=openAi?1:0;
        Content = new ScrollViewer{Content=tabs,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        Closed+=(_,_)=>{closed=true;dialogLifetime.Cancel();dialogLifetime.Dispose();};
    }

    public Task<SettingsInstallRequest?> ShowForResultAsync(Window owner) => ShowDialog<SettingsInstallRequest?>(owner);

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
        checkButton.Click += async (_, _) => await CheckUpdateAsync();
        checkButton.IsEnabled=true;
        Grid.SetColumn(checkButton, 1);
        versionRow.Children.Add(checkButton);
        update.Children.Add(versionRow);
        // UI Moments Tide Progress: show real completed service checks in a compact inline block.
        var checkLabels=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=12,Children={checkTitle,checkCount}};
        Grid.SetColumn(checkCount,1);
        checkFeedback.Children.Add(checkLabels);
        checkFeedback.Children.Add(checkProgress);
        checkFeedback.Children.Add(checkMessage);
        viewUpdateButton.HorizontalAlignment=HorizontalAlignment.Right;
        viewUpdateButton.IsVisible=false;
        viewUpdateButton.Click+=async(_,_)=>await ShowAvailableUpdateAsync();
        checkFeedback.Children.Add(viewUpdateButton);
        update.Children.Add(checkFeedback);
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
        var packRow=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=12};
        var packNote=new TextBlock{Text="查看已安装的 STM32 支持包，按需安装或更新。",Foreground=Muted,FontSize=12,TextWrapping=TextWrapping.Wrap};
        packRow.Children.Add(new StackPanel{Spacing=4,Children={SectionTitle("芯片支持包"),packNote}});
        var packages=SecondaryButton("芯片包管理");Avalonia.Automation.AutomationProperties.SetAutomationId(packages,"SupportPacksFromSettings");
        packages.Click+=async(_,_)=>{try{await new Stm32SupportPackageWindow().ShowDialog(this);}catch(Exception ex){packNote.Text="无法打开芯片包管理："+ex.Message;}};
        Grid.SetColumn(packages,1);packRow.Children.Add(packages);root.Children.Add(Card(packRow));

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
        close.Click += (_, _) => Close();
        footer.Children.Add(close);
        root.Children.Add(footer);
        return root;
    }

    private async Task CheckUpdateAsync()
    {
        if(checking||closed)return;
        checking=true;availableRelease=null;viewUpdateButton.IsVisible=false;
        checkButton.IsEnabled=false;checkButton.Content="检查中…";
        checkFeedback.IsVisible=true;checkProgress.Value=0;checkProgress.IsIndeterminate=true;checkProgress.Foreground=Accent;
        checkTitle.Text="正在检查更新";checkTitle.Foreground=Ink;checkCount.Text="0% · 0 / 2";
        checkMessage.Text="正在连接 GitHub 和 Gitee 更新服务…";
        var progress=new Progress<UpdateCheckProgress>(item=>
        {
            if(closed||!checking)return;
            checkProgress.IsIndeterminate=false;checkProgress.Value=item.Completed;
            checkCount.Text=$"{item.Completed*50}% · {item.Completed} / 2";
            checkMessage.Text=item.Completed<2?$"{item.Source} {(item.Reachable?"已响应":"暂时无法访问")}，正在等待另一平台…":"正在核对最新版本…";
        });
        try
        {
            availableRelease=await checkUpdate(progress,dialogLifetime.Token);
            if(closed)return;
            checkProgress.IsIndeterminate=false;checkProgress.Value=2;checkCount.Text="100% · 2 / 2";
            checkTitle.Foreground=Brush.Parse("#176D55");
            checkTitle.Text=availableRelease is null?"当前已是最新版本":$"发现新版本 {availableRelease.Tag}";
            checkProgress.Foreground=Brush.Parse("#218467");
            checkMessage.Text=availableRelease is null?$"SECubemx {version.ToString(3)} · 检查完成":"已获取发布信息，可以查看更新内容并下载安装包。";
            viewUpdateButton.IsVisible=availableRelease is not null;
        }
        catch(OperationCanceledException) when(closed||dialogLifetime.IsCancellationRequested){}
        catch(Exception error)
        {
            if(!closed){checkCount.Text="检查结束";ShowCheckFailure("检查更新失败",error.Message);}
        }
        finally
        {
            checking=false;
            if(!closed){checkButton.IsEnabled=true;checkButton.Content="检查更新";}
        }
    }

    private async Task ShowAvailableUpdateAsync()
    {
        var release=availableRelease;
        if(release is null||checking||closed)return;
        checkButton.IsEnabled=false;viewUpdateButton.IsEnabled=false;
        try
        {
            var dialog=new UpdateDialog(updater,release,version,dialogLifetime.Token,false);
            var result=await dialog.ShowForResultAsync(this);
            if(closed)return;
            if(result.Choice==UpdateChoice.Cancel)
            {
                if(result.Error is not null)ShowCheckFailure("下载更新失败",result.Error);
                else if(result.DownloadStarted)checkMessage.Text="已取消下载，可以重新查看更新。";
                return;
            }
            if(result.InstallerPath is null){ShowCheckFailure("更新失败","安装包未下载完成。");return;}
            if(result.Choice==UpdateChoice.InstallLater)
            {
                updater.Schedule(release);checkTitle.Text="更新已准备完成";checkTitle.Foreground=Brush.Parse("#176D55");
                checkProgress.Foreground=Brush.Parse("#218467");checkMessage.Text=$"{release.Tag} 将在下次启动时安装。";
                return;
            }
            Close(new SettingsInstallRequest(release,result.InstallerPath));
        }
        catch(Exception error){if(!closed)ShowCheckFailure("更新失败",error.Message);}
        finally{if(!closed){checkButton.IsEnabled=true;viewUpdateButton.IsEnabled=true;}}
    }

    private void ShowCheckFailure(string title,string message)
    {
        checkProgress.IsIndeterminate=false;checkProgress.Foreground=Brush.Parse("#BA3C35");
        checkTitle.Text=title;checkTitle.Foreground=Brush.Parse("#B4402F");checkMessage.Text=message;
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
