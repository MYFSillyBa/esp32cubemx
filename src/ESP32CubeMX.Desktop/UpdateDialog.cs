using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Updater;

namespace ESP32CubeMX.Desktop;

internal enum UpdateChoice
{
    Cancel,
    InstallNow,
    InstallLater
}

internal sealed record UpdateDialogResult(UpdateChoice Choice, string? InstallerPath = null, string? Error = null, bool DownloadStarted = false);

internal sealed class UpdateDialog : Window
{
    private static readonly IBrush Ink = Ui.Ink, Muted = Ui.Muted, Accent = Ui.Accent, Panel = Ui.Panel, Edge = Ui.Edge, Subtle = Ui.Subtle;
    private readonly UpdateManager updater;
    private readonly ReleaseUpdate release;
    private readonly Version current;
    private readonly CancellationToken lifetime;
    private readonly bool startAutomatically;
    private readonly TaskCompletionSource<UpdateDialogResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? downloadCts;
    private ProgressBar? progressBar;
    private TextBlock? progressDetail, progressCounter, progressHint, errorText;
    private Button? progressButton;
    private UpdateChoice choice;
    private bool downloading, downloadStarted, allowClose;
    private string? error;

    public UpdateDialog(UpdateManager updater, ReleaseUpdate release, Version current, CancellationToken lifetime, bool startAutomatically)
    {
        this.updater = updater;
        this.release = release;
        this.current = current;
        this.lifetime = lifetime;
        this.startAutomatically = startAutomatically;
        Title = release.ForceUpdate ? "发现重要更新" : "软件更新";
        Icon = Ui.AppIcon;
        Width = 600;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        ShowInTaskbar = false;
        Background = Panel;
        Foreground = Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        Content = BuildPrompt();
        Closing += (_, e) =>
        {
            if (allowClose) return;
            if (downloading)
            {
                e.Cancel = true;
                if (progressButton is not null)
                {
                    progressButton.IsEnabled = false;
                    progressButton.Content = "正在取消…";
                }
                downloadCts?.Cancel();
                return;
            }
            allowClose = true;
            completion.TrySetResult(new UpdateDialogResult(UpdateChoice.Cancel, null, error, downloadStarted));
        };
        Closed += (_, _) => downloadCts?.Dispose();
        if (startAutomatically) Opened += (_, _) => StartDownload(UpdateChoice.InstallNow);
    }

    public async Task<UpdateDialogResult> ShowForResultAsync(Window owner)
    {
        try
        {
            await ShowDialog(owner);
        }
        catch (Exception e)
        {
            if (completion.Task.IsCompletedSuccessfully) return await completion.Task;
            return new UpdateDialogResult(UpdateChoice.Cancel, null, e.Message, downloadStarted);
        }
        if (completion.Task.IsCompletedSuccessfully) return await completion.Task;
        return new UpdateDialogResult(UpdateChoice.Cancel, null, error, downloadStarted);
    }

    private Control BuildPrompt()
    {
        var panel = new StackPanel { Margin = new Thickness(26, 24, 26, 22), Spacing = 16 };
        var heading = new StackPanel { Spacing = 6 };
        heading.Children.Add(new Border
        {
            Background = Ui.BrandYellowSoft, CornerRadius = new CornerRadius(20), Padding = new Thickness(10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = release.ForceUpdate ? "重要更新" : "发现新版本", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Ui.BrandYellowInk }
        });
        heading.Children.Add(new TextBlock { Text = $"ESP32CubeMX {release.Version.ToString(3)}", FontSize = 22, FontWeight = FontWeight.SemiBold, Foreground = Ink });
        heading.Children.Add(new TextBlock { Text = $"当前版本 {current.ToString(3)}   →   最新版本 {release.Version.ToString(3)}", FontSize = 12, Foreground = Muted });
        panel.Children.Add(heading);

        var noteText = new StackPanel { Spacing = 6 };
        AddNotes(noteText, release.Notes);
        panel.Children.Add(new Border
        {
            Background = Subtle, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 14),
            Child = new ScrollViewer { MaxHeight = 230, Content = noteText }
        });

        var startup = new CheckBox { Content = "每 1 分钟自动检测更新", IsChecked = updater.StartupCheckEnabled, FontSize = 12.5, Foreground = Ink };
        startup.IsCheckedChanged += (_, _) => updater.StartupCheckEnabled = startup.IsChecked == true;
        panel.Children.Add(startup);

        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16 };
        if (!release.HasInstaller)
            footer.Children.Add(new TextBlock { Text = "该版本暂未提供可用安装包。", FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = SecondaryButton("取消");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Finish(new UpdateDialogResult(UpdateChoice.Cancel));
        var later = SecondaryButton("下次启动安装");
        later.IsEnabled = release.HasInstaller;
        later.Click += (_, _) => StartDownload(UpdateChoice.InstallLater);
        var now = PrimaryButton("立即更新");
        now.IsDefault = true;
        now.IsEnabled = release.HasInstaller;
        now.Click += (_, _) => StartDownload(UpdateChoice.InstallNow);
        actions.Children.Add(cancel);
        actions.Children.Add(later);
        actions.Children.Add(now);
        Grid.SetColumn(actions, 1);
        footer.Children.Add(actions);
        panel.Children.Add(footer);
        return panel;
    }

    private Control BuildProgress(UpdateChoice selected)
    {
        var panel = new StackPanel { Margin = new Thickness(26, 24, 26, 22), Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = "正在下载更新", FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Ink });
        panel.Children.Add(new TextBlock { Text = $"ESP32CubeMX {release.Version.ToString(3)}   ·   当前版本 {current.ToString(3)}", FontSize = 12, Foreground = Muted });
        progressDetail = new TextBlock { Text = "正在连接更新服务器…", FontSize = 13, Foreground = Ink };
        progressCounter = new TextBlock { Text = $"0% · 0.0 / {release.Size / 1048576.0:F1} MB", FontSize = 12, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Right };
        var labels = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        labels.Children.Add(progressDetail);
        Grid.SetColumn(progressCounter, 1);
        labels.Children.Add(progressCounter);
        panel.Children.Add(labels);
        progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 8, MinHeight = 8, Foreground = Accent, Background = Brush.Parse("#E4EEF1") };
        panel.Children.Add(progressBar);
        progressHint = new TextBlock
        {
            Text = selected == UpdateChoice.InstallLater ? "下载完成后将在下次启动时自动安装。" : "下载完成后将自动启动安装程序。",
            FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(progressHint);
        errorText = new TextBlock { Text = "", FontSize = 12, Foreground = Brush.Parse("#B4402F"), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        panel.Children.Add(errorText);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        progressButton = SecondaryButton("取消下载");
        progressButton.Click += (_, _) => OnProgressButtonClick();
        actions.Children.Add(progressButton);
        panel.Children.Add(actions);
        return panel;
    }

    private void StartDownload(UpdateChoice selected)
    {
        if (downloading) return;
        choice = selected;
        downloading = true;
        downloadStarted = true;
        downloadCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        Title = "正在下载更新";
        Content = BuildProgress(selected);
        _ = DownloadAsync();
    }

    private async Task DownloadAsync()
    {
        try
        {
            var progress = new Progress<long>(UpdateProgress);
            string file = await updater.DownloadAsync(release, progress, downloadCts!.Token);
            UpdateProgress(release.Size);
            Finish(new UpdateDialogResult(choice, file, null, true));
        }
        catch (OperationCanceledException)
        {
            Finish(new UpdateDialogResult(UpdateChoice.Cancel, null, null, true));
        }
        catch (Exception e)
        {
            ShowFailure(e.Message);
        }
    }

    private void UpdateProgress(long bytes)
    {
        if (allowClose || progressBar is null || progressDetail is null || progressCounter is null) return;
        double percent = release.Size <= 0 ? 0 : Math.Clamp(bytes * 100.0 / release.Size, 0, 100);
        progressBar.Value = percent;
        progressDetail.Text = percent >= 100 ? "下载完成，正在校验更新包…" : "正在下载更新包…";
        progressCounter.Text = $"{percent:F0}% · {Math.Max(bytes, 0) / 1048576.0:F1} / {release.Size / 1048576.0:F1} MB";
    }

    private void OnProgressButtonClick()
    {
        if (downloading)
        {
            if (progressButton is not null)
            {
                progressButton.IsEnabled = false;
                progressButton.Content = "正在取消…";
            }
            downloadCts?.Cancel();
            return;
        }
        Finish(new UpdateDialogResult(UpdateChoice.Cancel, null, error, downloadStarted));
    }

    private void ShowFailure(string message)
    {
        downloading = false;
        error = message;
        if (progressDetail is not null) progressDetail.Text = "下载失败";
        if (progressHint is not null) progressHint.Text = "请检查网络连接后重试。";
        if (errorText is not null)
        {
            errorText.Text = message;
            errorText.IsVisible = true;
        }
        if (progressButton is not null)
        {
            progressButton.Content = "关闭";
            progressButton.IsEnabled = true;
        }
    }

    private void Finish(UpdateDialogResult result)
    {
        if (completion.Task.IsCompleted) return;
        allowClose = true;
        completion.TrySetResult(result);
        Close();
    }

    private static void AddNotes(StackPanel target, string notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            target.Children.Add(new TextBlock { Text = "该版本暂无详细说明。", FontSize = 13, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
            return;
        }
        var lines = notes.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
        if (lines.Count > 0 && lines[0].StartsWith("#")) lines.RemoveAt(0);
        foreach (var line in lines)
        {
            if (line.StartsWith("#"))
            {
                target.Children.Add(new TextBlock { Text = line.TrimStart('#').Trim(), FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Ink, Margin = new Thickness(0, 4, 0, 0) });
            }
            else if (line.StartsWith("- ") || line.StartsWith("* "))
            {
                var row = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
                row.Children.Add(new TextBlock { Text = "•", FontSize = 14, Foreground = Accent, VerticalAlignment = VerticalAlignment.Top });
                var text = new TextBlock { Text = line[2..].Trim(), FontSize = 13, Foreground = Ink, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                target.Children.Add(row);
            }
            else
            {
                target.Children.Add(new TextBlock { Text = line, FontSize = 13, Foreground = Ink, TextWrapping = TextWrapping.Wrap });
            }
        }
        if (target.Children.Count == 0)
            target.Children.Add(new TextBlock { Text = "该版本暂无详细说明。", FontSize = 13, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
    }

    private static Button SecondaryButton(string label) => new()
    {
        Content = label, Background = Panel, BorderBrush = Edge, BorderThickness = new Thickness(1),
        Foreground = Ink, Padding = new Thickness(14, 7), CornerRadius = new CornerRadius(8), FontSize = 12.5
    };

    private static Button PrimaryButton(string label) => new()
    {
        Content = label, Background = Accent, BorderThickness = new Thickness(0),
        Foreground = Brushes.White, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
        FontSize = 12.5, FontWeight = FontWeight.SemiBold
    };
}
