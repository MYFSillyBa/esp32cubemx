using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed class EspIdfSetupDialog : Window
{
    private static readonly IBrush Ink = Ui.Ink, Muted = Ui.Muted, Accent = Ui.Accent, Panel = Ui.Panel, Edge = Ui.Edge, Subtle = Ui.Subtle;
    private readonly ComboBox versionBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12.5, MaxDropDownHeight = 360 };
    private readonly TextBox pathBox = new() { Text = EspIdfInstaller.DefaultBasePath, FontSize = 12.5 };
    private readonly CheckBox consent = new() { Content = "我同意下载并安装 ESP-IDF 及相关工具链", FontSize = 12.5, Foreground = Ink };
    private readonly Button installButton = new() { Content = "下载并安装" };
    private readonly Button cancelButton = new() { Content = "取消" };
    private readonly TextBlock versionNote = new() { FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock setupError = new() { FontSize = 12, Foreground = Brush.Parse("#B4402F"), TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly string? target;
    private readonly List<string> logLines = [];
    private readonly CancellationTokenSource lifetime = new();
    private ProgressBar? progressBar;
    private TextBlock? progressStatus;
    private TextBlock? progressError;
    private Button? closeButton;
    private TextBlock? logText;
    private ScrollViewer? logScroll;
    private bool installing;

    public static async Task<string?> InstallAsync(Window owner, string? initialVersion = null, string? target = null)
    {
        var dialog = new EspIdfSetupDialog(initialVersion, target);
        return await dialog.ShowDialog<string?>(owner);
    }

    private EspIdfSetupDialog(string? initialVersion, string? target)
    {
        this.target = target;
        Title = "安装 ESP-IDF";
        Icon = Ui.AppIcon;
        Width = 720;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Panel;
        Foreground = Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

        var available = EspIdfInstaller.VersionOptions
            .Where(option => target is null || IdfVersionSupport.SupportsTarget(option.Version, target))
            .ToArray();
        if (available.Length == 0) available = EspIdfInstaller.VersionOptions.ToArray();
        versionBox.ItemsSource = available;
        EspIdfVersionOption? initial = null;
        if (!string.IsNullOrWhiteSpace(initialVersion))
        {
            initial = available.FirstOrDefault(option => string.Equals(option.Version, initialVersion.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        versionBox.SelectedItem = initial ?? available[0];

        Secondary(installButton);
        Secondary(cancelButton);
        installButton.Background = Accent;
        installButton.Foreground = Brushes.White;
        installButton.BorderThickness = new Thickness(0);
        installButton.FontWeight = FontWeight.SemiBold;
        installButton.Padding = new Thickness(18, 8);
        cancelButton.Padding = new Thickness(16, 8);
        cancelButton.IsCancel = true;
        installButton.IsDefault = true;

        var heading = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "安装 ESP-IDF", FontSize = 23, FontWeight = FontWeight.SemiBold, Foreground = Ink },
                new TextBlock { Text = $"由 Espressif 官方 ESP-IDF Installation Manager 自动下载并安装。软件已适配 ESP-IDF {IdfVersionSupport.SupportedRange}。", FontSize = 12.5, Foreground = Muted, TextWrapping = TextWrapping.Wrap }
            }
        };

        var fields = new StackPanel { Spacing = 9 };
        fields.Children.Add(Label("ESP-IDF 版本"));
        fields.Children.Add(versionBox);
        fields.Children.Add(versionNote);
        if (target is not null)
            fields.Children.Add(new TextBlock { Text = $"仅列出支持 {ChipCatalog.Get(target).Name} 的版本。安装后，软件会按所选版本生成对应的依赖、构建配置与源码。", FontSize = 11.5, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        fields.Children.Add(new Border { Height = 1, Background = Edge, Margin = new Thickness(0, 4) });
        fields.Children.Add(Label("安装根目录"));
        var browse = SecondaryButton("更改…");
        var pathRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        pathRow.Children.Add(pathBox);
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        fields.Children.Add(pathRow);
        fields.Children.Add(new TextBlock { Text = "ESP-IDF 版本文件与工具链会安装到该目录下，不会覆盖其他已安装的版本。", FontSize = 11.5, Foreground = Muted, TextWrapping = TextWrapping.Wrap });

        var source = new StackPanel { Spacing = 8 };
        source.Children.Add(Label("下载地址（自动选择）"));
        source.Children.Add(new TextBlock { Text = "开始下载时先 ping www.google.com：连通时使用官方源，不通时自动使用国内镜像，不需要用户手动选择。", FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        source.Children.Add(LinkRow("官方地址", EspIdfInstaller.Official.EimCliUrl));
        source.Children.Add(new Border { Height = 1, Background = Edge });
        source.Children.Add(LinkRow("国内镜像", EspIdfInstaller.Mirror.EimCliUrl));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) };
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(installButton);

        var body = new StackPanel { Margin = new Thickness(26, 22, 26, 22), Spacing = 13 };
        body.Children.Add(heading);
        body.Children.Add(Group(fields));
        body.Children.Add(Group(source));
        body.Children.Add(new TextBlock { Text = "安装可能需要下载数 GB 的源码和工具链，并等待几分钟。请保持网络连接，安装期间请勿关闭窗口。", FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(consent);
        body.Children.Add(setupError);
        body.Children.Add(buttons);
        Content = body;

        versionBox.SelectionChanged += (_, _) =>
        {
            UpdateVersionNote();
            UpdateSetupState();
        };
        pathBox.TextChanged += (_, _) => UpdateSetupState();
        consent.IsCheckedChanged += (_, _) => UpdateSetupState();
        browse.Click += async (_, _) => await BrowseAsync();
        installButton.Click += (_, _) => StartInstall();
        cancelButton.Click += (_, _) => Close(null);
        Closing += (_, args) => { if (installing) args.Cancel = true; };
        Closed += (_, _) => lifetime.Dispose();
        UpdateVersionNote();
        UpdateSetupState();
    }

    private void UpdateVersionNote()
    {
        versionNote.Text = versionBox.SelectedItem is EspIdfVersionOption option
            ? $"{option.Description}。软件会按此版本生成对应的工程配置与源码。"
            : "";
    }

    private void UpdateSetupState()
    {
        setupError.IsVisible = false;
        installButton.IsEnabled = consent.IsChecked == true && versionBox.SelectedItem is EspIdfVersionOption && !string.IsNullOrWhiteSpace(pathBox.Text);
    }

    private async Task BrowseAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择 ESP-IDF 安装根目录", AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is string folder) pathBox.Text = folder;
        }
        catch (Exception exception)
        {
            ShowSetupError("无法打开文件夹选择器：" + exception.Message);
        }
    }

    private void ShowSetupError(string message)
    {
        setupError.Text = message;
        setupError.IsVisible = true;
    }

    private void StartInstall()
    {
        if (installing || versionBox.SelectedItem is not EspIdfVersionOption option) return;
        string rawPath = pathBox.Text?.Trim() ?? "";
        if (rawPath.Length == 0 || consent.IsChecked != true) return;
        string basePath;
        try { basePath = Path.GetFullPath(rawPath); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ShowSetupError("安装目录路径无效。");
            return;
        }
        string trimmed = basePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? root = Path.GetPathRoot(basePath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(trimmed, root, StringComparison.OrdinalIgnoreCase))
        {
            ShowSetupError("请不要直接安装到磁盘根目录，请选择专用文件夹。");
            return;
        }
        if (File.Exists(basePath))
        {
            ShowSetupError("安装目录指向了一个文件，请选择文件夹。");
            return;
        }
        installing = true;
        Title = "正在安装 ESP-IDF";
        Content = BuildProgressContent();
        _ = InstallCoreAsync(basePath, option);
    }

    private Control BuildProgressContent()
    {
        progressBar = new ProgressBar { Height = 10, Minimum = 0, Maximum = 100, IsIndeterminate = true };
        progressStatus = new TextBlock { Text = "准备中…", FontSize = 13, Foreground = Ink, TextWrapping = TextWrapping.Wrap };
        progressError = new TextBlock { FontSize = 12, Foreground = Brush.Parse("#B4402F"), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        logText = new TextBlock { FontFamily = new("Cascadia Mono, Consolas"), FontSize = 10.5, Foreground = Brush.Parse("#D8E6EC"), TextWrapping = TextWrapping.Wrap };
        logScroll = new ScrollViewer
        {
            Content = logText, Height = 210, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        closeButton = SecondaryButton("关闭");
        closeButton.IsVisible = false;
        closeButton.HorizontalAlignment = HorizontalAlignment.Right;
        closeButton.Click += (_, _) => Close(null);
        var stack = new StackPanel { Margin = new Thickness(26, 22, 26, 22), Spacing = 12 };
        stack.Children.Add(new TextBlock { Text = "正在安装 ESP-IDF", FontSize = 23, FontWeight = FontWeight.SemiBold, Foreground = Ink });
        stack.Children.Add(progressStatus);
        stack.Children.Add(progressBar);
        stack.Children.Add(progressError);
        stack.Children.Add(new Border
        {
            Background = Brush.Parse("#0F1B23"), BorderBrush = Brush.Parse("#263846"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Child = logScroll
        });
        stack.Children.Add(closeButton);
        return stack;
    }

    private async Task InstallCoreAsync(string basePath, EspIdfVersionOption option)
    {
        try
        {
            SetProgress("正在检测下载源（ping www.google.com）…");
            EspIdfDownloadSource preferred = await EspIdfInstaller.SelectSourceAsync(lifetime.Token);
            AppendLog($"www.google.com {(preferred == EspIdfInstaller.Official ? "可达" : "不可达")}，优先使用{preferred.Name}。");
            Directory.CreateDirectory(basePath);
            EspIdfDownloadSource source = await EnsureEimCliAsync(preferred);
            AppendLog($"ESP-IDF 安装器 v{EspIdfInstaller.EimVersion} 已就绪，使用{source.Name}。");
            bool versionDirectoryExisted = Directory.Exists(Path.Combine(basePath, option.Version));
            Exception? lastError = null;
            bool installed = false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (attempt > 0)
                    {
                        source = source == EspIdfInstaller.Official ? EspIdfInstaller.Mirror : EspIdfInstaller.Official;
                        AppendLog($"正在自动改用{source.Name}重试安装。");
                        if (!versionDirectoryExisted)
                        {
                            string partial = Path.Combine(basePath, option.Version);
                            if (Directory.Exists(partial)) Directory.Delete(partial, true);
                        }
                    }
                    await RunEimInstallAsync(basePath, option, source);
                    installed = true;
                    break;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    lastError = exception;
                    AppendLog($"{source.Name}安装失败：{exception.Message}");
                    if (attempt == 0)
                    {
                        EspIdfDownloadSource next = source == EspIdfInstaller.Official ? EspIdfInstaller.Mirror : EspIdfInstaller.Official;
                        SetProgress($"{source.Name}安装失败，正在自动改用{next.Name}重试…");
                    }
                }
            }
            if (!installed) throw lastError ?? new InvalidOperationException("ESP-IDF 安装失败。");

            string idfPath = EspIdfInstaller.FindInstalledIdfPath(basePath, option.Version)
                ?? throw new InvalidOperationException("安装程序已结束，但没有找到 ESP-IDF 安装目录。");
            string actualVersion = SdkRunner.ReadVersion(idfPath) ?? "未知版本";
            if (!IdfVersionSupport.IsSupported(actualVersion))
                throw new InvalidOperationException($"安装结果为 {actualVersion}，不在软件适配范围（{IdfVersionSupport.SupportedRange}）内。");
            if (target is not null && !IdfVersionSupport.SupportsTarget(actualVersion, target))
                throw new InvalidOperationException($"ESP-IDF {actualVersion} 不支持当前目标 {target}。");
            AppSettings.RememberInstalledIdf(idfPath);
            if (progressBar is not null) { progressBar.IsIndeterminate = false; progressBar.Value = 100; }
            SetProgress($"安装完成：ESP-IDF {actualVersion} 已就绪（{source.Name}）。");
            AppendLog("安装完成：" + idfPath);
            await Task.Delay(800, lifetime.Token);
            installing = false;
            Close(idfPath);
        }
        catch (OperationCanceledException)
        {
            installing = false;
            Close(null);
        }
        catch (Exception exception)
        {
            installing = false;
            SetProgress("安装失败");
            if (progressBar is not null) progressBar.IsIndeterminate = false;
            if (progressError is not null)
            {
                progressError.IsVisible = true;
                progressError.Text = "安装失败：" + exception.Message;
            }
            AppendLog("错误：" + exception.Message);
            if (closeButton is not null) closeButton.IsVisible = true;
        }
    }

    private async Task<EspIdfDownloadSource> EnsureEimCliAsync(EspIdfDownloadSource preferred)
    {
        string cliPath = EspIdfInstaller.EimCliCachePath;
        if (EspIdfInstaller.VerifyEimCli(cliPath))
        {
            if (progressBar is not null) { progressBar.IsIndeterminate = false; progressBar.Value = 100; }
            AppendLog("已使用校验通过的 ESP-IDF 安装器缓存。");
            return preferred;
        }
        EspIdfDownloadSource source = preferred;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (progressBar is not null) { progressBar.IsIndeterminate = false; progressBar.Value = 0; }
                SetProgress($"正在从{source.Name}下载 ESP-IDF 安装器…");
                var progress = new Progress<long>(bytes =>
                {
                    double percent = Math.Min(100, bytes * 100.0 / EspIdfInstaller.EimCliSize);
                    if (progressBar is not null) { progressBar.IsIndeterminate = false; progressBar.Value = percent; }
                    if (progressStatus is not null) progressStatus.Text = $"正在从{source.Name}下载 ESP-IDF 安装器… {percent:0}%";
                });
                await EspIdfInstaller.DownloadEimCliAsync(source, cliPath, progress, lifetime.Token);
                if (progressBar is not null) { progressBar.IsIndeterminate = false; progressBar.Value = 100; }
                return source;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AppendLog($"{source.Name}下载安装器失败：{exception.Message}");
                if (attempt == 0)
                {
                    source = source == EspIdfInstaller.Official ? EspIdfInstaller.Mirror : EspIdfInstaller.Official;
                    AppendLog($"正在自动改用{source.Name}重试下载。");
                    continue;
                }
                throw;
            }
        }
        throw new InvalidOperationException("ESP-IDF 安装器下载失败。");
    }

    private async Task RunEimInstallAsync(string basePath, EspIdfVersionOption option, EspIdfDownloadSource source)
    {
        string toolsDirectory = EspIdfInstaller.ToolsDirectory(basePath);
        Directory.CreateDirectory(toolsDirectory);
        string configPath = EspIdfInstaller.ConfigPath(basePath);
        File.WriteAllText(configPath, EspIdfInstaller.RenderConfig(basePath, source, option.Version), new UTF8Encoding(false));
        AppendLog($"使用{source.Name}安装 ESP-IDF {option.Version}（配置：{configPath}）。");
        if (progressBar is not null) { progressBar.IsIndeterminate = true; progressBar.Value = 0; }
        SetProgress($"正在使用{source.Name}下载并安装 ESP-IDF {option.Version} 及所需工具链，请稍候…");

        var psi = new ProcessStartInfo
        {
            FileName = EspIdfInstaller.EimCliCachePath,
            WorkingDirectory = basePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("--do-not-track");
        psi.ArgumentList.Add("true");
        psi.ArgumentList.Add("--esp-idf-json-path");
        psi.ArgumentList.Add(toolsDirectory);
        psi.ArgumentList.Add("--log-file");
        psi.ArgumentList.Add(Path.Combine(basePath, "eim-install.log"));
        psi.ArgumentList.Add("install");
        psi.ArgumentList.Add("--config");
        psi.ArgumentList.Add(configPath);
        foreach (string key in psi.Environment.Keys.Where(key =>
                     key.StartsWith("ESP_", StringComparison.OrdinalIgnoreCase)
                     || key.Equals("IDF_PATH", StringComparison.OrdinalIgnoreCase)
                     || key.Equals("IDF_TOOLS_PATH", StringComparison.OrdinalIgnoreCase)
                     || key.Equals("IDF_PYTHON_ENV_PATH", StringComparison.OrdinalIgnoreCase)).ToArray())
            psi.Environment.Remove(key);
        psi.Environment["PYTHONUTF8"] = "1";

        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new InvalidOperationException("无法启动 ESP-IDF 安装程序。");
        var output = PumpAsync(process.StandardOutput);
        var error = PumpAsync(process.StandardError);
        await process.WaitForExitAsync(lifetime.Token);
        await Task.WhenAll(output, error);
        if (process.ExitCode != 0) throw new InvalidOperationException($"ESP-IDF 安装程序退出码为 {process.ExitCode}，请查看上方日志末尾。");
    }

    private async Task PumpAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync() is string line) AppendLog(line);
    }

    private void AppendLog(string line)
    {
        string clean = Regex.Replace(line, @"\x1B\[[0-?]*[ -/]*[@-~]", "").TrimEnd();
        if (clean.Length == 0) return;
        logLines.Add(clean);
        if (logLines.Count > 200) logLines.RemoveRange(0, logLines.Count - 200);
        if (logText is not null) logText.Text = string.Join('\n', logLines);
        logScroll?.ScrollToEnd();
    }

    private void SetProgress(string message)
    {
        if (progressStatus is not null) progressStatus.Text = message;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Ink };

    private static Border Group(Control child) => new()
    {
        Background = Subtle, BorderBrush = Edge, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10), Padding = new Thickness(14), Child = child
    };

    private static Control LinkRow(string label, string url)
    {
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
        var info = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Ink },
                new TextBlock { Text = url, FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap }
            }
        };
        row.Children.Add(info);
        var open = SecondaryButton("打开链接");
        open.Padding = new Thickness(10, 5);
        open.FontSize = 11.5;
        open.Click += (_, _) => Ui.OpenUrl(url);
        Grid.SetColumn(open, 1);
        row.Children.Add(open);
        return row;
    }

    private static Button SecondaryButton(string text)
    {
        var button = new Button { Content = text };
        Secondary(button);
        return button;
    }

    private static void Secondary(Button button)
    {
        button.Background = Panel;
        button.BorderBrush = Edge;
        button.BorderThickness = new Thickness(1);
        button.Foreground = Ink;
        button.Padding = new Thickness(12, 6);
        button.CornerRadius = new CornerRadius(8);
        button.FontSize = 12.5;
    }
}
