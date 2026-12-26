using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>Native in-app package UI. Only the manager reads/writes package data.</summary>
internal sealed class Stm32SupportPackageWindow : Window
{
    private readonly Stm32SupportPackageManager manager;
    private readonly TreeView tree = Id(new TreeView { MinHeight = 220 }, "SupportPackTree");
    private readonly TextBox search = Id(new TextBox { Watermark = "搜索系列、支持包、版本…" }, "SupportPackSearch");
    private readonly ComboBox filter = Id(new ComboBox { ItemsSource = new[] { "全部", "已安装 / 内置", "可安装", "其他" }, SelectedIndex = 0, MinWidth = 144 }, "SupportPackFilter");
    private readonly Button refresh = Action("刷新 / 检测链接", "SupportPackRefresh"), install = Action("安装选中版本", "SupportPackInstall", true),
        remove = Action("卸载选中版本", "SupportPackUninstall"), importFile = Action("从本地文件导入…", "SupportPackImportFile"),
        importUrl = Action("通过 URL 导入", "SupportPackImportUrl"), cancel = Action("取消操作", "SupportPackCancel"),
        close = Action("关闭", "SupportPackClose"), expand = Action("全部展开", "SupportPackExpand"), collapse = Action("全部折叠", "SupportPackCollapse");
    private readonly TextBox url = Id(new TextBox { Watermark = "粘贴支持包 HTTPS 下载地址", MinWidth = 240 }, "SupportPackUrl");
    private readonly TextBlock status = Id(Text(""), "SupportPackStatus"), summary = Id(Text(""), "SupportPackSummary"),
        heading = Id(Text("选择一个支持包版本", true), "SupportPackHeading");
    private readonly TextBlock details = Id(Text("展开 STM32 系列，查看版本、来源和安装状态。"), "SupportPackDetails");
    private readonly ProgressBar progress = Id(new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, IsVisible = false }, "SupportPackProgress");
    private IReadOnlyList<Stm32SupportPackageVersion> rows = [];
    private Stm32SupportPackageVersion? selected;
    private CancellationTokenSource? operation;
    private bool rebuilding, confirming, closed;
    private readonly Func<Task<string?>>? localFilePicker;

    public Stm32SupportPackageWindow(Stm32SupportPackageManager? manager = null) : this(manager, null) { }
    // In-process test seam; production always uses the native file picker.
    internal Stm32SupportPackageWindow(Stm32SupportPackageManager? manager, Func<Task<string?>>? localFilePicker)
    {
        this.manager = manager ?? new Stm32SupportPackageManager();
        this.localFilePicker = localFilePicker;
        Title = "SECubemx · STM32 支持包管理";
        Icon = Ui.AppIcon; Width = 1030; Height = 710; MinWidth = 830; MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false; Background = Ui.Page; Foreground = Ui.Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        var root = new Grid { Margin = new Thickness(14), RowDefinitions = new("Auto,Auto,*,Auto,Auto"), RowSpacing = 10 };
        var intro = new StackPanel { Spacing = 3 };
        intro.Children.Add(Id(Text("STM32 支持包管理", true), "SupportPackPageTitle"));
        intro.Children.Add(Text("在同一入口管理设备资料和固件支持包。内置、外部识别包不可从此处卸载；安装状态不代表每种外设都支持代码生成。"));
        root.Children.Add(intro);
        var bar = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto,Auto"), ColumnSpacing = 8 };
        bar.Children.Add(search);
        foreach (var (c, i) in new (Control, int)[] { (filter, 1), (refresh, 2), (expand, 3), (collapse, 4) })
        { Grid.SetColumn(c, i); bar.Children.Add(c); }
        Grid.SetRow(bar, 1); root.Children.Add(bar);
        var left = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 8 };
        left.Children.Add(summary); Grid.SetRow(tree, 1); left.Children.Add(tree);
        var right = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10 };
        right.Children.Add(heading);
        var detailScroll = new ScrollViewer { Content = details, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        Grid.SetRow(detailScroll, 1); right.Children.Add(detailScroll);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(install); buttons.Children.Add(remove);
        Grid.SetRow(buttons, 2); right.Children.Add(buttons);
        var body = new Grid { ColumnDefinitions = new("1.3*,*"), ColumnSpacing = 10 };
        body.Children.Add(Card(left)); var detailCard = Card(right); Grid.SetColumn(detailCard, 1); body.Children.Add(detailCard);
        Grid.SetRow(body, 2); root.Children.Add(body);
        var import = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8 };
        import.Children.Add(importFile); Grid.SetColumn(url, 1); import.Children.Add(url);
        Grid.SetColumn(importUrl, 2); import.Children.Add(importUrl);
        var importCard = Card(import); Grid.SetRow(importCard, 3); root.Children.Add(importCard);
        var feedback = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 8 };
        var statusArea = new StackPanel { Spacing = 6, Children = { status, progress } }; feedback.Children.Add(statusArea);
        Grid.SetColumn(cancel, 1); feedback.Children.Add(cancel); Grid.SetColumn(close, 2); feedback.Children.Add(close);
        Grid.SetRow(feedback, 4); root.Children.Add(feedback);
        Content = root;

        search.TextChanged += (_, _) => Rebuild();
        filter.SelectionChanged += (_, _) => Rebuild();
        refresh.Click += async (_, _) => await ExecuteAsync("正在重扫目录并检查官方链接…", async (_, ct) =>
        {
            rows = await this.manager.RefreshAsync(ct);
        }, "支持包目录已刷新。链接状态仅代表本次检测，目录不是实时最新版本保证。", true);
        expand.Click += (_, _) => SetExpanded(true);
        collapse.Click += (_, _) => SetExpanded(false);
        tree.SelectionChanged += (_, _) =>
        {
            if (!rebuilding) { selected = (tree.SelectedItem as TreeViewItem)?.Tag as Stm32SupportPackageVersion; ShowSelection(); }
        };
        install.Click += async (_, _) =>
        {
            if (selected is not { Available: true, Installed: false, Bundled: false } row) return;
            await ExecuteAsync("正在安装 " + row.Id + " " + row.Version + "…",
                (p, ct) => this.manager.InstallAsync(row, p, ct), "安装已完成");
        };
        remove.Click += async (_, _) =>
        {
            if (operation is not null || confirming || selected is not { Installed: true, Bundled: false } row) return;
            confirming = true; SetEnabled();
            bool accepted;
            try { accepted = await ConfirmRemoveAsync(row); }
            finally { confirming = false; SetEnabled(); }
            if (accepted && !closed)
                await ExecuteAsync("正在卸载 " + row.Id + " " + row.Version + "…",
                    (_, ct) => this.manager.UninstallAsync(row.Id, row.Version, ct), "卸载已完成");
        };
        importFile.Click += async (_, _) =>
        {
            if (operation is not null || confirming) return;
            confirming = true; SetEnabled();
            string? file = null;
            try
            {
                if (this.localFilePicker is not null) file = await this.localFilePicker();
                else
                {
                    var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = "导入 STM32 支持包", AllowMultiple = false,
                        FileTypeFilter = [new("支持包归档") { Patterns = ["*.zip", "*.pack"] }]
                    });
                    file = files.FirstOrDefault()?.TryGetLocalPath();
                }
            }
            catch (Exception ex) { SetStatus("打开文件失败：" + ex.Message, true); }
            finally { confirming = false; SetEnabled(); }
            if (!string.IsNullOrWhiteSpace(file))
                await ExecuteAsync("正在校验并导入文件…", (p, ct) => this.manager.ImportFileAsync(file, p, ct), "本地支持包已导入");
        };
        importUrl.Click += async (_, _) =>
        {
            if (!Uri.TryCreate(url.Text?.Trim(), UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(address.UserInfo))
            { SetStatus("请输入有效的 HTTPS 支持包下载地址。", true); return; }
            await ExecuteAsync("正在校验并导入下载包…",
                (p, ct) => this.manager.ImportUrlAsync(address.AbsoluteUri, p, ct), "URL 支持包已导入");
        };
        url.TextChanged += (_, _) => SetEnabled();
        cancel.Click += (_, _) => { operation?.Cancel(); SetStatus("正在取消，等待包管理器结束操作…"); SetEnabled(); };
        close.Click += (_, _) => Close();
        Closing += (_, e) =>
        {
            if (operation is not null)
            {
                e.Cancel = true; operation.Cancel();
                SetStatus("正在取消操作。完成后可关闭窗口。"); SetEnabled();
            }
        };
        Closed += (_, _) => { closed = true; operation?.Cancel(); };
        Reload("已读取本机及随软件提供的支持包索引；已列出的可安装版本仍需验证实际下载。");
    }

    private static T Id<T>(T control, string name) where T : Control { AutomationProperties.SetAutomationId(control, name); return control; }
    private static TextBlock Text(string text, bool title = false) => new()
    { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = title ? Ui.Ink : Ui.Muted, FontSize = title ? 17 : 12.5, FontWeight = title ? FontWeight.SemiBold : FontWeight.Normal };
    private static Button Action(string text, string id, bool primary = false) => Id(new Button
    { Content = text, Padding = new Thickness(11, 7), Background = primary ? Ui.Accent : Ui.Panel, Foreground = primary ? Brushes.White : Ui.Ink, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) }, id);
    private static Border Card(Control content) => new()
    { Background = Ui.Panel, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(12), Child = content };

    private void SetStatus(string text, bool error = false)
    { status.Text = text; status.Foreground = error ? Brush.Parse("#B42318") : Ui.Muted; }
    private void Reload(string message)
    {
        try { rows = manager.Snapshot(); Rebuild(); SetStatus(message); }
        catch (Exception ex) { Rebuild(); SetStatus("读取支持包失败：" + ex.Message, true); }
    }
    private void SetEnabled()
    {
        bool idle = operation is null && !confirming && !closed;
        refresh.IsEnabled = importFile.IsEnabled = idle;
        importUrl.IsEnabled = idle && !string.IsNullOrWhiteSpace(url.Text);
        install.IsEnabled = idle && selected is { Available: true, Installed: false, Bundled: false };
        remove.IsEnabled = idle && selected is { Installed: true, Bundled: false };
        cancel.IsEnabled = operation is { IsCancellationRequested: false };
        close.IsEnabled = idle;
    }
    private bool Matches(Stm32SupportPackageVersion row)
    {
        if (filter.SelectedIndex == 1 && !row.Installed && !row.Bundled) return false;
        if (filter.SelectedIndex == 2 && (!row.Available || row.Installed || row.Bundled)) return false;
        if (filter.SelectedIndex == 3 && (row.Installed || row.Bundled || row.Available)) return false;
        string q = search.Text?.Trim() ?? "";
        return q.Length == 0 || new[] { row.Family, row.Id, row.Version, row.Source, row.Kind, row.Notes }.Any(x => x.Contains(q, StringComparison.OrdinalIgnoreCase));
    }
    private static string Label(Stm32SupportPackageVersion row)
    {
        if (row.Bundled) return row.State.Contains("外部", StringComparison.Ordinal) ? "外部已安装 · 只读" : "内置 · 只读";
        if (row.Installed) return "已安装";
        return row.State switch { "在线可下载" => "在线可下载", "官方链接当前不可用" => "链接不可用", var s when s.Contains("离线索引", StringComparison.Ordinal) => "离线索引 · 待验证", _ => row.Available ? "可安装" : "不可用" };
    }
    private static Version? NumericVersion(string version) => Version.TryParse(version.TrimStart('v', 'V'), out var parsed) ? parsed : null;
    private void Rebuild()
    {
        if (rebuilding || closed) return;
        rebuilding = true;
        try
        {
            var previous = selected;
            tree.Items.Clear();
            selected = null;
            TreeViewItem? selectedNode = null;
            var visible = rows.Where(Matches).ToArray();
            foreach (var f in visible.GroupBy(x => x.Family, StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                var family = new TreeViewItem { Header = $"{f.Key}  ·  {f.Count(x => x.Installed || x.Bundled)}/{f.Count()} 个版本", IsExpanded = true };
                tree.Items.Add(family);
                foreach (var p in f.GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var pack = new TreeViewItem { Header = p.Key, IsExpanded = p.Any(x => x.Installed || x.Bundled) || visible.Length <= 15 };
                    family.Items.Add(pack);
                    foreach (var row in p.OrderByDescending(x => NumericVersion(x.Version)).ThenByDescending(x => x.Version, StringComparer.OrdinalIgnoreCase))
                    {
                        var version = new TreeViewItem { Header = row.Version + "   " + Label(row), Tag = row };
                        pack.Items.Add(version);
                        if (previous is not null && row.Id == previous.Id && row.Version == previous.Version)
                        { selectedNode = version; pack.IsExpanded = true; }
                    }
                }
            }
            // Keep the exact selection when refreshing. Never silently select an
            // unrelated version that could then be installed/uninstalled.
            if (selectedNode is not null)
            {
                tree.SelectedItem = selectedNode; selected = (Stm32SupportPackageVersion)selectedNode.Tag!;
            }
            else tree.SelectedItem = null;
            summary.Text = $"共 {rows.Count} 个版本 · 已安装 / 内置 {rows.Count(x => x.Installed || x.Bundled)} · 可安装 {rows.Count(x => x.Available && !x.Installed && !x.Bundled)}" +
                (visible.Length != rows.Count ? $" · 当前显示 {visible.Length}" : "") +
                (visible.Length == 0 ? " · 无匹配支持包" : "");
        }
        finally { rebuilding = false; ShowSelection(); }
    }
    private void SetExpanded(bool expanded)
    {
        foreach (var family in tree.Items.OfType<TreeViewItem>())
        { family.IsExpanded = expanded; foreach (var pack in family.Items.OfType<TreeViewItem>()) pack.IsExpanded = expanded; }
    }
    private void ShowSelection()
    {
        if (selected is { } row)
        {
            heading.Text = row.Family + " · " + row.Id;
            var size = row.Size is {} n ? n.ToString("N0", CultureInfo.InvariantCulture) + " 字节" : "未报告";
            details.Text = $"版本：{row.Version}\n状态：{Label(row)}\n类别：{(row.Kind == "Firmware" ? "固件支持包" : row.Kind == "DFP" ? "器件描述包（DFP）" : row.Kind)}\n大小：{size}\n来源：{(row.Source == "Local archive" ? "本地归档" : row.Source)}\n\n{NoteText(row.Notes)}\n\n管理器状态：{row.State}" +
                (row.Bundled ? "\n该包由软件或外部官方安装提供，本窗口不修改该包。" : "");
        }
        else { heading.Text = "选择一个支持包版本"; details.Text = "展开 STM32 系列，查看版本、来源和安装状态。"; }
        SetEnabled();
    }

    private static string NoteText(string notes) => notes
        .Replace("ST official full firmware archive; MD5 from ST release metadata (integrity, not signature). Generation is checked separately for the selected MCU.", "ST 官方完整固件包；按 ST 发布资料的 MD5 校验完整性（不是数字签名）。具体芯片的生成支持另行确认。")
        .Replace("Official descriptor snapshot; all required descriptor bytes checked with SHA256, pinned compatible version.", "官方器件描述符快照；按 SHA256 检查所需文件，限定兼容版本。")
        .Replace("External complete SDK; read-only in SECubemx.", "已发现外部完整 SDK；SECubemx 仅读取。")
        .Replace("Built-in verified data; not removable.", "内置并经校验的器件资料，不可卸载。")
        .Replace("Verified official descriptor hashes and exact compatible pack version.", "已核对官方器件描述符哈希及兼容的准确包版本。")
        .Replace("User-selected local SDK; layout and manifest validated, vendor checksum not confirmed.", "用户选择的本地 SDK；布局及清单已验证，但未确认厂商校验和。")
        .Replace("Official archive MD5 matched; SHA256 recorded; generation coverage depends on MCU.", "官方归档 MD5 已匹配，已记录 SHA256；生成覆盖范围取决于芯片。");
    private async Task ExecuteAsync(string starting, Func<IProgress<Stm32SupportPackageProgress>, CancellationToken, Task> action, string completed, bool refreshedRows = false)
    {
        if (operation is not null || confirming || closed) return;
        using var lifetime = new CancellationTokenSource();
        operation = lifetime; SetEnabled(); progress.IsVisible = true; progress.IsIndeterminate = true; SetStatus(starting);
        var reporter = new Progress<Stm32SupportPackageProgress>(p =>
        {
            if (closed || !ReferenceEquals(operation, lifetime) || lifetime.IsCancellationRequested) return;
            progress.IsIndeterminate = !p.TotalBytes.HasValue || p.TotalBytes <= 0;
            if (p.TotalBytes is > 0) progress.Value = Math.Clamp(100.0 * p.BytesReceived / p.TotalBytes.Value, 0, 100);
            SetStatus(p.Message + (p.TotalBytes is > 0 ? $" · {p.BytesReceived:N0} / {p.TotalBytes:N0} 字节" : ""));
        });
        try { await action(reporter, lifetime.Token); if (refreshedRows) { Rebuild(); SetStatus(completed); } else Reload(completed); }
        catch (OperationCanceledException) { Reload("操作已取消。已重新读取实际安装状态。"); }
        catch (Exception ex)
        {
            try { rows = manager.Snapshot(); Rebuild(); }
            catch { /* keep the previous verified display rather than fabricate a state */ }
            SetStatus("操作失败：" + ex.Message, true);
        }
        finally
        {
            operation = null; progress.IsVisible = false; progress.IsIndeterminate = false; SetEnabled();
        }
    }
    private async Task<bool> ConfirmRemoveAsync(Stm32SupportPackageVersion row)
    {
        var dialog = new Window
        {
            Title = "卸载支持包", Icon = Ui.AppIcon, Width = 485, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Ui.Page, ShowInTaskbar = false
        };
        var controls = new StackPanel { Margin = new Thickness(18), Spacing = 14 };
        controls.Children.Add(Text("卸载 " + row.Id + " " + row.Version + "？", true));
        controls.Children.Add(Text("仅移除 SECubemx 管理的这个支持包版本。不会删除工程、其他版本或 STM32CubeMX 的官方安装。依赖该版本的工程可能需要重新安装。"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var no = Action("取消", "SupportPackRemoveCancel"); var yes = Action("确认卸载", "SupportPackRemoveConfirm", true);
        no.Click += (_, _) => dialog.Close(false); yes.Click += (_, _) => dialog.Close(true); buttons.Children.Add(no); buttons.Children.Add(yes);
        controls.Children.Add(buttons); dialog.Content = controls;
        return await dialog.ShowDialog<bool>(this);
    }
}
