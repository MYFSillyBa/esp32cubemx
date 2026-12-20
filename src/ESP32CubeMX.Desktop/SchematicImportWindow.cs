using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed class SchematicImportWindow : Window
{
    private static readonly IBrush Ink = Ui.Ink, Muted = Ui.Muted, Accent = Ui.Accent, Panel = Ui.Panel, Edge = Ui.Edge, Subtle = Ui.Subtle;
    private readonly SchematicSnapshot snapshot;
    private readonly bool updateMode;
    private SchematicRecognitionResult recognition;
    private SchematicUpdatePlan? updatePlan;
    private readonly ProjectConfig? currentProject;
    private readonly string sdkPath;
    private readonly Button aiButton=new(){Content="AI 辅助识别",Background=Brush.Parse("#6545B5"),Foreground=Brushes.White,Padding=new Thickness(14,7),CornerRadius=new CornerRadius(7)};
    private readonly TextBlock aiStatus=new(){Foreground=Muted,FontSize=12,TextWrapping=TextWrapping.Wrap};
    private readonly StackPanel aiIssueList=new(){Spacing=5};
    private readonly Expander aiIssues=new(){Header="AI 校验明细",IsVisible=false,IsExpanded=false};
    private readonly CancellationTokenSource lifetime=new();
    private ComboBox? controllerPicker;
    private bool aiBusy,updatingChecks;
    private readonly StackPanel items = new() { Spacing = 10 };
    private readonly TextBlock summary = new() { Foreground = Ink, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly TextBlock feedback = new() { Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock warnings = new() { Foreground = Brush.Parse("#825919"), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly Border warningBorder;
    private readonly Button apply;
    private readonly List<(CheckBox Box, SchematicProposal? Proposal, SchematicChange? Change)> options = [];

    public IReadOnlyList<SchematicProposal> SelectedProposals { get; private set; } = [];
    public IReadOnlyList<string> SelectedChangeIds { get; private set; } = [];
    public SchematicRecognitionResult? FinalRecognition { get; private set; }
    public SchematicUpdatePlan? FinalPlan=>updatePlan;

    public SchematicImportWindow(SchematicSnapshot snapshot,SchematicRecognitionResult recognition,SchematicUpdatePlan? updatePlan=null,ProjectConfig? currentProject=null,string sdkPath="")
    {
        this.snapshot = snapshot;
        this.recognition = recognition;
        this.updatePlan = updatePlan;
        this.currentProject=currentProject;
        this.sdkPath=sdkPath;
        updateMode = updatePlan is not null;
        Title = updateMode ? "从嘉立创EDA更新配置" : "从嘉立创EDA导入原理图";
        Icon = Ui.AppIcon;
        Width = 1000; Height = 760; MinWidth = 820; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Panel; Foreground = Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        warningBorder = new Border
        {
            Background = Brush.Parse("#FFF5DF"), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 8),
            IsVisible = false, Child = warnings
        };
        apply = new Button
        {
            Content = updateMode ? "应用更新" : "应用导入", Background = Accent, Foreground = Brushes.White, BorderThickness = new Thickness(0),
            Padding = new Thickness(20, 8), CornerRadius = new CornerRadius(8), FontWeight = FontWeight.SemiBold
        };
        apply.Click += OnApply;
        aiButton.Click+=async(_,_)=>await AnalyzeWithAiAsync();
        Closed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        Content = BuildLayout();
        ShowFirstImportOptions();
    }

    private Control BuildLayout()
    {
        var grid = new Grid { RowDefinitions = new("Auto,Auto,Auto,*,Auto"), Margin = new Thickness(22), RowSpacing = 8 };
        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(new TextBlock { Text = Title, FontSize = 23, FontWeight = FontWeight.SemiBold, Foreground = Ink });
        string when = snapshot.CapturedAt == DateTimeOffset.MinValue ? "" : snapshot.CapturedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        string name = string.IsNullOrWhiteSpace(snapshot.ProjectName) ? "未命名工程" : snapshot.ProjectName;
        heading.Children.Add(new TextBlock { Text = $"来源：嘉立创EDA {snapshot.ClientVersion} · {name} · {when}", Foreground = Muted, FontSize = 12.5 });
        grid.Children.Add(heading);

        if (!updateMode)
        {
            var control = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12 };
            control.Children.Add(new TextBlock { Text = "ESP32 主控", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            controllerPicker=combo;
            foreach (var candidate in recognition.Controllers)
                combo.Items.Add($"{candidate.Reference} · {candidate.DisplayName}");
            int initial = 0;
            if (recognition.SelectedController is not null)
            {
                for (int i = 0; i < recognition.Controllers.Count; i++)
                    if (recognition.Controllers[i].Reference == recognition.SelectedController.Reference && recognition.Controllers[i].PackageId == recognition.SelectedController.PackageId
                        && recognition.Controllers[i].Target == recognition.SelectedController.Target) initial = i;
            }
            combo.SelectedIndex = initial;
            var evidence = new TextBlock { Text = recognition.SelectedController?.Evidence ?? "请选择主控", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex < 0 || combo.SelectedIndex >= recognition.Controllers.Count) return;
                recognition = SchematicRecognizer.Recognize(snapshot, recognition.Controllers[combo.SelectedIndex]);
                evidence.Text = recognition.SelectedController?.Evidence ?? "";
                aiStatus.Text="";aiIssues.IsVisible=false;aiIssueList.Children.Clear();
                ShowFirstImportOptions();
            };
            var wrap = new StackPanel { Spacing = 0, Children = { combo, evidence } };
            Grid.SetColumn(wrap, 1); control.Children.Add(wrap);
            Grid.SetRow(control, 1); grid.Children.Add(control);
        }
        else
        {
            var selected = recognition.SelectedController;
            var info = new TextBlock
            {
                Text = $"主控：{selected?.Reference} · {selected?.DisplayName}",
                Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(info, 1); grid.Children.Add(info);
        }

        var aiRow=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=10};
        aiRow.Children.Add(aiStatus);Grid.SetColumn(aiButton,1);aiRow.Children.Add(aiButton);
        aiIssues.Content=new ScrollViewer{Content=aiIssueList,MaxHeight=150,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        var summaryStack = new StackPanel { Spacing = 8, Children = { summary,aiRow,aiIssues,warningBorder } };
        Grid.SetRow(summaryStack, 2); grid.Children.Add(summaryStack);
        var scroll = new ScrollViewer { Content = items, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 4) };
        Grid.SetRow(scroll, 3);
        grid.Children.Add(scroll);

        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 14 };
        footer.Children.Add(feedback);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var cancel = new Button { Content = "取消", Padding = new Thickness(18, 8), CornerRadius = new CornerRadius(8) };
        cancel.Click += (_, _) => Close(false);
        actions.Children.Add(cancel); actions.Children.Add(apply);
        Grid.SetColumn(actions, 1); footer.Children.Add(actions);
        Grid.SetRow(footer, 4); grid.Children.Add(footer);
        return grid;
    }

    private void ShowFirstImportOptions()
    {
        if (updateMode) { ShowUpdateOptions(); return; }
        items.Children.Clear(); options.Clear();
        if (recognition.SelectedController is null)
        {
            summary.Text = "未识别到主控。请关闭窗口并检查原理图主控的型号/封装。";
            apply.IsEnabled = false;
            SetWarnings(); return;
        }
        var peripherals = recognition.Proposals.Where(p => p.IsPeripheral).ToArray();
        var pins = recognition.Proposals.Where(p => p.IsPin).ToArray();
        var defaults=SchematicSyncPlanner.DefaultProposalIds(recognition);
        if (peripherals.Length > 0) AddSection("外设", peripherals.Select(p => (p.Title, p.Detail, p.Evidence, p.Confidence, OptionAction: (string?)null, Proposal: (SchematicProposal?)p, Change: (SchematicChange?)null, Default: defaults.Contains(p.Id))));
        if (pins.Length > 0) AddSection("引脚", pins.Select(p => (p.Title, p.Detail, p.Evidence, p.Confidence, OptionAction: (string?)null, Proposal: (SchematicProposal?)p, Change: (SchematicChange?)null, Default: defaults.Contains(p.Id))));
        if (recognition.Proposals.Count == 0) items.Children.Add(new TextBlock { Text = "没有可自动应用的配置项。仍可点“应用导入”创建主控和封装工程，随后在软件里手动配置。", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        UpdateSelectionSummary();
        apply.IsEnabled=true;RefreshAiButton();
        SetWarnings();
    }

    private void ShowUpdateOptions()
    {
        items.Children.Clear(); options.Clear();
        var plan = updatePlan!;
        var groups = plan.Changes.GroupBy(c => c.Category switch{"package"=>"具体型号与存储","peripheral"=>"外设",_=>"引脚"}).OrderBy(g => g.Key == "具体型号与存储"?0:g.Key=="外设"?1:2);
        foreach (var group in groups)
            AddSection(group.Key, group.Select(c => (c.Title, c.Reason.Length == 0 ? c.Detail : c.Reason + "\n" + c.Detail, c.Evidence, c.Confidence,
                OptionAction: (string?)(c.IsConflict ? "冲突" : c.IsRemoval ? "将移除" : c.Action == "Add" ? "新增" : "更新"),
                Proposal: (SchematicProposal?)null, Change: (SchematicChange?)c, Default: c.DefaultSelected)));
        int defaults = plan.Changes.Count(c => c.DefaultSelected);
        summary.Text = $"发现 {plan.Changes.Count} 项差异（其中冲突 {plan.Changes.Count(c => c.IsConflict)} 项）；默认勾选 {defaults} 项。取消不会修改工程。";
        apply.IsEnabled = plan.Changes.Count > 0;
        RefreshAiButton();
        SetWarnings();
    }

    private void SetWarnings()
    {
        warnings.Text = string.Join("\n", recognition.Warnings.Select(w => "提示 · " + w));
        warningBorder.IsVisible = recognition.Warnings.Count > 0;
        if (recognition.Warnings.Count == 0) warningBorder.IsVisible = false;
    }

    private void AddSection(string label, IEnumerable<(string Title, string Detail, string Evidence, SchematicConfidence Confidence, string? OptionAction, SchematicProposal? Proposal, SchematicChange? Change, bool Default)> entries)
    {
        var list = entries.ToArray();
        if (list.Length == 0) return;
        items.Children.Add(new TextBlock { Text = label, Foreground = Muted, FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        foreach (var entry in list)
        {
            var content = new StackPanel { Spacing = 2, MaxWidth = 850 };
            var title = new TextBlock { Text = entry.Title, Foreground = Ink, FontWeight = FontWeight.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
            content.Children.Add(title);
            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            badges.Children.Add(Badge(entry.Confidence switch { SchematicConfidence.Confirmed => "确定", SchematicConfidence.Probable => "推测", _ => "未识别" },
                entry.Confidence == SchematicConfidence.Confirmed ? Accent : Brush.Parse("#925B12")));
            if((entry.Proposal??entry.Change?.Incoming)?.Origin=="AI 辅助")badges.Children.Add(Badge("AI 辅助",Brush.Parse("#6545B5")));
            if(entry.Change?.Locked==true)badges.Children.Add(Badge("已锁定",Brush.Parse("#A32B3C")));
            if (entry.OptionAction is not null) badges.Children.Add(Badge(entry.OptionAction, entry.OptionAction == "冲突" ? Brush.Parse("#A32B3C") : Muted));
            content.Children.Add(badges);
            if (!string.IsNullOrWhiteSpace(entry.Detail)) content.Children.Add(new TextBlock { Text = entry.Detail, Foreground = Ink, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrWhiteSpace(entry.Evidence)) content.Children.Add(new TextBlock { Text = "依据：" + entry.Evidence, Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
            var box = new CheckBox { IsChecked = entry.Default,IsEnabled=entry.Proposal?.IsApplicable!=false&&entry.Change?.Locked!=true,Content = content, Margin = new Thickness(0, 0, 0, 10) };
            options.Add((box, entry.Proposal, entry.Change));
            string group=entry.Change?.GroupId??SchematicSyncPlanner.GroupOf(entry.Proposal);
            box.IsCheckedChanged+=(_,_)=>{
                if(updatingChecks)return;
                updatingChecks=true;
                try
                {
                    if(group.Length>0)foreach(var option in options.Where(o=>o.Box.IsEnabled&&(o.Change?.GroupId??SchematicSyncPlanner.GroupOf(o.Proposal))==group))
                        option.Box.IsChecked=box.IsChecked;
                }
                finally{updatingChecks=false;}
                UpdateSelectionSummary();
            };
            items.Children.Add(box);
        }
    }

    private void UpdateSelectionSummary()
    {
        if(updateMode)return;
        var pins=recognition.Proposals.Where(p=>p.IsPin).ToArray();
        int confirmed=pins.Count(p=>p.Confidence==SchematicConfidence.Confirmed),probable=pins.Count(p=>p.Confidence==SchematicConfidence.Probable),unknown=pins.Count(p=>!p.IsApplicable);
        int selected=options.Count(o=>o.Proposal?.IsPin==true&&o.Box.IsChecked==true),peripherals=options.Count(o=>o.Proposal?.IsPeripheral==true&&o.Box.IsChecked==true);
        summary.Text=$"已映射 {pins.Length} GPIO · 确定 {confirmed} · 推测 {probable} · 未识别 {unknown}\n当前勾选 {selected} GPIO / {pins.Length} · 外设 {peripherals} 项";
    }

    private void RefreshAiButton()
    {
        int count=recognition.Proposals.Count(p=>p.Confidence!=SchematicConfidence.Confirmed);
        bool configured=AiSettingsStore.Load().IsConfigured;
        aiButton.IsEnabled=!aiBusy&&configured&&count>0;
        if(string.IsNullOrWhiteSpace(aiStatus.Text))
            aiStatus.Text=configured?$"{count} 项待确认，可使用已配置的 AI 分析相关原理图网络。":"配置 AI 服务后可辅助识别复杂电路。";
    }

    private async Task AnalyzeWithAiAsync()
    {
        if(aiBusy)return;
        var settings=AiSettingsStore.Load();
        if(!settings.IsConfigured)return;
        aiBusy=true;aiButton.IsEnabled=false;apply.IsEnabled=false;
        if(controllerPicker is not null)controllerPicker.IsEnabled=false;
        aiIssues.IsVisible=false;aiIssueList.Children.Clear();
        aiStatus.Text="正在分析原理图器件、网络和主控功能…";
        try
        {
            var result=await SchematicAiAssistant.AnalyzeAsync(recognition,settings,SelectedSdk(),lifetime.Token);
            if(lifetime.IsCancellationRequested)return;
            recognition=result.Recognition;
            if(updateMode&&currentProject is not null)updatePlan=SchematicSyncPlanner.PlanUpdate(currentProject,recognition);
            aiStatus.Text=$"AI 新增或修正 {result.Accepted} 项 · 已有相同结果 {result.Unchanged} 项 · 拒绝 {result.Rejected} 项"+(result.Usage.CacheRate is double rate?$" · 缓存命中率 {rate:F1}%":"");
            foreach(var issue in result.Rejections.Distinct())aiIssueList.Children.Add(new TextBlock{Text=$"{issue.Item} · {issue.Reason}",Foreground=Muted,FontSize=12,TextWrapping=TextWrapping.Wrap});
            aiIssues.Header=$"查看 AI 未采用原因（{result.Rejections.Count}）";aiIssues.IsVisible=result.Rejections.Count>0;
            ShowFirstImportOptions();
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception error){if(!lifetime.IsCancellationRequested)aiStatus.Text="AI 识别失败："+error.Message;}
        finally
        {
            aiBusy=false;
            if(!lifetime.IsCancellationRequested){if(controllerPicker is not null)controllerPicker.IsEnabled=true;apply.IsEnabled=!updateMode||updatePlan?.Changes.Count>0;RefreshAiButton();}
        }
    }

    private string SelectedSdk()
    {
        string? target=recognition.SelectedController?.Target;
        if(target is null)return sdkPath;
        if(currentProject is not null)return currentProject.SdkPath;
        if(IdfVersionSupport.SupportsTarget(SdkRunner.ReadVersion(sdkPath),target))return sdkPath;
        return SdkRunner.DiscoverAll().FirstOrDefault(s=>IdfVersionSupport.SupportsTarget(s.Version,target))?.Path??"";
    }

    private bool CheckSelected(ProjectConfig next,ProjectConfig baseline)
    {
        var old=ConfigValidator.Validate(baseline).Where(d=>d.Severity=="错误").Select(d=>d.Message).ToHashSet();
        var errors=ConfigValidator.Validate(next).Where(d=>d.Severity=="错误"&&!old.Contains(d.Message)).ToArray();
        if(errors.Length==0)return true;
        feedback.Text="配置未通过校验，请调整勾选项。 "+string.Join("；",errors.Select(d=>d.Message));
        return false;
    }

    private static Control Badge(string text, IBrush color) => new Border
    {
        Background = Subtle, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2),
        Child = new TextBlock { Text = text, Foreground = color, FontSize = 11 }
    };

    private void OnApply(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!updateMode)
        {
            if (recognition.SelectedController is null) return;
            SelectedProposals = options.Where(item => item.Box.IsChecked == true && item.Proposal is not null).Select(item => item.Proposal!).ToArray();
            var empty=SchematicSyncPlanner.CreateProject(recognition,[],SelectedSdk());
            var candidate=SchematicSyncPlanner.CreateProject(recognition,SelectedProposals,SelectedSdk());
            if(!CheckSelected(candidate,empty))return;
            FinalRecognition = recognition;
            Close(true);
            return;
        }
        var ids = options.Where(item => item.Box.IsChecked == true && item.Change is not null).Select(item => item.Change!.Id).ToArray();
        if (ids.Length == 0)
        {
            feedback.Text = "请至少勾选一项差异，或点取消关闭窗口。";
            return;
        }
        SelectedChangeIds = ids;
        if(currentProject is not null&&!CheckSelected(SchematicSyncPlanner.ApplyUpdate(currentProject,updatePlan!,ids),currentProject))return;
        FinalRecognition = recognition;
        Close(true);
    }
}
