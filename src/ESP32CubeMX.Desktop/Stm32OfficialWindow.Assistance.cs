using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    private readonly AiUsageCounter _aiUsage = new();
    private readonly List<JsonObject> _aiHistory = [];
    private readonly List<string> _aiTranscript = [];
    private Window? _aiWindow;
    private TextBlock? _aiTranscriptView;
    private TextBlock? _aiUsageView;
    private TextBox? _aiInput;
    private Button? _aiSend;
    private CancellationTokenSource? _aiRequest;
    private string _schematicProjectId = "";
    private string _schematicUuid = "";

    // ------------------------------------------------------------------ AI assistant

    private Task ShowAiAsync()
    {
        if (_aiWindow is not null)
        {
            _aiWindow.Activate();
            return Task.CompletedTask;
        }

        var window = new Window
        {
            Title = "STM32 AI 配置助手",
            Icon = Ui.AppIcon,
            Width = 760,
            Height = 640,
            MinWidth = 520,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Ui.Panel,
            Foreground = Ui.Ink,
            FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI")
        };

        var transcript = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ui.Ink,
            FontSize = 13,
            Margin = new Thickness(16, 12, 16, 12)
        };
        var scroll = new ScrollViewer
        {
            Content = transcript,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };

        var usage = new TextBlock { Foreground = Ui.Muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var input = new TextBox
        {
            Watermark = "描述需要的 STM32 配置，例如：USART1 异步 115200，PA9/PA10",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            MaxHeight = 140
        };
        var send = new Button
        {
            Content = "发送",
            Background = Brush.Parse("#6545B5"),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 8),
            FontWeight = FontWeight.SemiBold
        };
        var clear = new Button { Content = "清空对话", Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8) };
        var settings = new Button { Content = "AI 设置", Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8) };

        var bottom = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Margin = new Thickness(16, 0, 16, 14),
            ColumnSpacing = 8,
            RowSpacing = 8
        };
        Grid.SetColumnSpan(input, 2);
        bottom.Children.Add(input);
        Grid.SetRow(send, 1);
        Grid.SetColumn(send, 1);
        bottom.Children.Add(send);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        footer.Children.Add(usage);
        footer.Children.Add(clear);
        footer.Children.Add(settings);
        Grid.SetRow(footer, 1);
        bottom.Children.Add(footer);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(scroll);
        Grid.SetRow(bottom, 1);
        root.Children.Add(bottom);
        window.Content = root;

        _aiWindow = window;
        _aiTranscriptView = transcript;
        _aiUsageView = usage;
        _aiInput = input;
        _aiSend = send;

        send.Click += async (_, _) => await SendAiAsync();
        input.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && !e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift))
            {
                e.Handled = true;
                await SendAiAsync();
            }
        };
        clear.Click += (_, _) => ClearAiConversation();
        settings.Click += (_, _) => OpenAiSettings();
        window.Closed += (_, _) =>
        {
            _aiRequest?.Cancel();
            _aiWindow = null;
            _aiTranscriptView = null;
            _aiUsageView = null;
            _aiInput = null;
            _aiSend = null;
        };

        RenderAiTranscript();
        window.Show(this);
        return Task.CompletedTask;
    }

    private void OpenAiSettings()
    {
        var window = new Window
        {
            Title = "AI 配置",
            Icon = Ui.AppIcon,
            Width = 620,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Ui.Panel,
            Foreground = Ui.Ink,
            FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI")
        };
        var cts = new CancellationTokenSource();
        window.Closed += (_, _) => cts.Cancel();
        window.Content = new AiSettingsPage(() => window.Close(), cts.Token);
        window.Show(this);
    }

    private void ClearAiConversation()
    {
        _aiHistory.Clear();
        _aiTranscript.Clear();
        RenderAiTranscript();
    }

    private void RenderAiTranscript()
    {
        if (_aiTranscriptView is null) return;
        _aiTranscriptView.Text = _aiTranscript.Count == 0
            ? "向助手描述需要的 STM32 配置。助手会读取当前器件、外设与时钟信息，并在应用前由 STM32CubeMX 校验。"
            : string.Join("\n\n", _aiTranscript);
        if (_aiUsageView is not null)
        {
            var rate = _aiUsage.CacheRate;
            _aiUsageView.Text = $"请求 {_aiUsage.Requests} · 输入 {_aiUsage.InputTokens} · 输出 {_aiUsage.OutputTokens}"
                + (rate.HasValue ? $" · 缓存命中 {rate.Value:0.0}%" : "");
        }
    }

    private void AppendAi(string role, string text)
    {
        _aiTranscript.Add($"[{role}] {text}");
        RenderAiTranscript();
    }

    private async Task SendAiAsync()
    {
        if (_aiInput is null || _aiSend is null) return;
        var text = _aiInput.Text?.Trim() ?? "";
        if (text.Length == 0) return;

        var settings = AiSettingsStore.Load();
        if (!settings.IsConfigured)
        {
            AppendAi("系统", "尚未配置 AI 服务。请先在“AI 设置”中填写 API 地址与模型。");
            return;
        }

        _aiInput.Text = "";
        AppendAi("你", text);
        _aiHistory.Add(new JsonObject { ["role"] = "user", ["content"] = text });

        _aiRequest?.Cancel();
        _aiRequest = new CancellationTokenSource();
        var token = _aiRequest.Token;
        _aiSend.IsEnabled = false;

        try
        {
            using var client = new AiApiClient(settings);
            var tools = Stm32OfficialAssistance.BuildToolSchema();
            var messages = new List<JsonObject> { BuildSystemMessage() };
            messages.AddRange(_aiHistory);

            for (var round = 0; round < 6; round++)
            {
                var reply = await client.CompleteAsync(messages, tools, token);
                _aiUsage.Add(reply.Usage);
                RenderAiTranscript();

                if (reply.Calls.Count == 0)
                {
                    var content = reply.Message["content"]?.GetValue<string>() ?? "";
                    if (content.Length > 0) AppendAi("助手", content);
                    _aiHistory.Add(reply.Message);
                    break;
                }

                _aiHistory.Add(reply.Message);
                messages.Add(reply.Message);

                foreach (var call in reply.Calls)
                {
                    var result = await HandleAiToolAsync(call, token);
                    var toolMessage = new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = call.Id,
                        ["content"] = result
                    };
                    _aiHistory.Add(toolMessage);
                    messages.Add(toolMessage);
                }
            }
        }
        catch (OperationCanceledException)
        {
            AppendAi("系统", "请求已取消。");
        }
        catch (Exception ex)
        {
            AppendAi("系统", "AI 请求失败：" + ex.Message);
        }
        finally
        {
            if (_aiSend is not null) _aiSend.IsEnabled = true;
        }
    }

    private JsonObject BuildSystemMessage()
    {
        var builder = new StringBuilder();
        builder.AppendLine("你是 STM32CubeMX 官方配置助手。只能通过提供的工具读取器件信息或提交结构化动作。");
        builder.AppendLine("不要输出 shell 命令、文件路径或任何外部配置。若需求不明确，请先向用户提问。");
        if (device is not null)
        {
            builder.AppendLine($"当前器件：{device.Entry.ReferenceName}（{device.Entry.DescriptorName}），封装 {device.Entry.Package}，系列 {device.Entry.Family}。");
            builder.AppendLine("外设实例：" + string.Join(", ", device.Peripherals.Select(p => p.Instance)));
        }
        if (project is not null)
        {
            builder.AppendLine($"当前工程：{project.Name}，动作数 {project.Actions.Count}。");
            var recent = project.Actions.TakeLast(20).Select(Stm32CubeMxEngine.RenderAction);
            builder.AppendLine("最近动作：" + string.Join(" | ", recent));
        }
        return new JsonObject { ["role"] = "system", ["content"] = builder.ToString() };
    }

    private async Task<string> HandleAiToolAsync(AiToolCall call, CancellationToken token)
    {
        try
        {
            using var args = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments);
            switch (call.Name)
            {
                case "get_device":
                    return DescribeDevice();
                case "get_peripheral":
                    return DescribePeripheral(args.RootElement);
                case "get_clock":
                    return DescribeClock();
                case "propose_actions":
                    return await ProposeActionsAsync(args.RootElement, token);
                default:
                    return $"{{\"error\":\"Unknown tool '{call.Name}'.\"}}";
            }
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message });
        }
    }

    private string DescribeDevice()
    {
        if (device is null) return JsonSerializer.Serialize(new { error = "No device selected." });
        var pins = device.Pins.Select(p => new
        {
            p.Name,
            p.Position,
            p.Type,
            Signals = p.Signals.Select(s => new { s.Name, s.Alternate }).ToArray()
        }).ToArray();
        return JsonSerializer.Serialize(new
        {
            reference = device.Entry.ReferenceName,
            descriptor = device.Entry.DescriptorName,
            package = device.Entry.Package,
            family = device.Entry.Family,
            peripherals = device.Peripherals.Select(p => p.Instance).ToArray(),
            pins
        });
    }

    private string DescribePeripheral(JsonElement args)
    {
        if (device is null) return JsonSerializer.Serialize(new { error = "No device selected." });
        var instance = args.TryGetProperty("instance", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        var ip = device.Peripherals.FirstOrDefault(p => string.Equals(p.Instance, instance, StringComparison.OrdinalIgnoreCase));
        if (ip is null) return JsonSerializer.Serialize(new { error = $"Peripheral '{instance}' not found." });
        var profile = database.LoadProfile(ip);
        return JsonSerializer.Serialize(new
        {
            instance = ip.Instance,
            ip = ip.Name,
            modes = profile.Modes.Select(m => new { m.Name, m.Signals }).ToArray(),
            parameters = profile.Parameters.Select(p => new
            {
                p.Name,
                p.DefaultValue,
                p.Minimum,
                p.Maximum,
                choices = p.Choices.Select(c => c.Value).ToArray()
            }).ToArray()
        });
    }

    private string DescribeClock()
    {
        if (device is null) return JsonSerializer.Serialize(new { error = "No device selected." });
        var graph = database.LoadClock(device);
        return JsonSerializer.Serialize(new
        {
            name = graph.Name,
            nodes = graph.Nodes.Select(n => new { n.Id, n.Kind, n.Parameter, n.Enable }).ToArray()
        });
    }

    private async Task<string> ProposeActionsAsync(JsonElement args, CancellationToken token)
    {
        if (device is null || project is null)
            return JsonSerializer.Serialize(new { error = "No STM32 project is open." });

        if (!args.TryGetProperty("actions", out var actionsElement) || actionsElement.ValueKind != JsonValueKind.Array)
            return JsonSerializer.Serialize(new { error = "propose_actions requires an actions array." });

        var actions = new List<Stm32OfficialAction>();
        var parseErrors = new List<string>();
        foreach (var item in actionsElement.EnumerateArray())
        {
            if (Stm32OfficialAssistance.TryParseAction(item, out var action, out var error) && action is not null)
                actions.Add(action);
            else
                parseErrors.Add(error);
        }

        if (parseErrors.Count > 0)
            return JsonSerializer.Serialize(new { error = "Invalid actions.", details = parseErrors });

        var validationErrors = Stm32OfficialAssistance.ValidateActions(device, database, actions);
        if (validationErrors.Count > 0)
            return JsonSerializer.Serialize(new { error = "Actions failed official validation.", details = validationErrors });

        var fingerprint = Stm32OfficialProjectStore.Fingerprint(project);
        var candidate = Stm32OfficialProjectStore.Clone(project);
        candidate.Actions.AddRange(actions);

        var run = await engine.ValidateAsync(candidate, null, token);
        if (!run.Succeeded)
        {
            var reasons = run.Errors.Count > 0 ? run.Errors : ["Native validation rejected the candidate configuration."];
            AppendAi("系统", "候选配置未通过原生校验：" + string.Join("；", reasons));
            return JsonSerializer.Serialize(new { error = "Native validation failed.", details = reasons });
        }

        if (project is null || Stm32OfficialProjectStore.Fingerprint(project) != fingerprint)
        {
            AppendAi("系统", "工程在 AI 处理期间已发生变化，候选配置未应用。");
            return JsonSerializer.Serialize(new { error = "Workspace changed while validating; candidate discarded." });
        }

        if(!AddActions(actions))return JsonSerializer.Serialize(new { error = "Native validation rejected the actions; workspace unchanged." });
        AppendAi("系统", $"已应用 {actions.Count} 个动作：" + string.Join("；", actions.Select(Stm32CubeMxEngine.RenderAction)));
        return JsonSerializer.Serialize(new { applied = actions.Count });
    }

    // ------------------------------------------------------------------ schematic import

    private async Task ImportSchematicAsync(bool live)
    {
        if (device is null || project is null)
        {
            await MessageAsync("导入原理图", "请先选择 STM32 器件并打开工程。");
            return;
        }

        SchematicSnapshot? snapshot = null;
        if (live)
        {
            snapshot = await ReadLiveSnapshotAsync();
        }
        else
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择原理图快照 JSON",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("原理图快照") { Patterns = ["*.json"] }]
            });
            var file = files.FirstOrDefault();
            if (file is null) return;
            try
            {
                var json = await File.ReadAllTextAsync(file.Path.LocalPath);
                snapshot = SchematicSnapshotReader.Parse(json);
            }
            catch (Exception ex)
            {
                await MessageAsync("导入原理图", "读取快照失败：" + ex.Message);
                return;
            }
        }

        if (snapshot is null) return;

        _schematicProjectId = snapshot.ProjectId;
        _schematicUuid = snapshot.SchematicUuid;

        Stm32OfficialAssistance.SchematicImportPlan plan;
        try
        {
            plan = Stm32OfficialAssistance.BuildImportPlan(snapshot, device, database);
        }
        catch (Exception ex)
        {
            await MessageAsync("导入原理图", ex.Message);
            return;
        }

        var selected = await ShowImportPreviewAsync(plan);
        if (selected is null || selected.Count == 0) return;

        var actions = new List<Stm32OfficialAction>();
        var existingPins = ExistingPinAssignments(project);
        var conflicts = new List<string>();

        foreach (var match in selected)
        {
            if (existingPins.TryGetValue(match.CanonicalPin, out var existing) && !string.IsNullOrWhiteSpace(existing))
            {
                if (!string.Equals(existing, match.Signal, StringComparison.OrdinalIgnoreCase))
                    conflicts.Add($"{match.CanonicalPin}: 保留手动配置 {existing}（原理图 {match.Signal}）");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(match.Mode) && !string.IsNullOrWhiteSpace(match.Peripheral))
                actions.Add(new Stm32OfficialAction(Stm32OfficialActionKind.Mode, match.Peripheral, match.Mode));
            actions.Add(new Stm32OfficialAction(Stm32OfficialActionKind.Pin, match.CanonicalPin, match.Signal));
        }

        if (actions.Count == 0)
        {
            await MessageAsync("导入原理图", conflicts.Count > 0
                ? "没有可应用的新引脚。\n" + string.Join("\n", conflicts)
                : "没有可应用的引脚。");
            return;
        }

        var fingerprint = Stm32OfficialProjectStore.Fingerprint(project);
        var candidate = Stm32OfficialProjectStore.Clone(project);
        candidate.Actions.AddRange(actions);

        var run = await engine.ValidateAsync(candidate);
        if (!run.Succeeded)
        {
            var reasons = run.Errors.Count > 0 ? run.Errors : ["STM32CubeMX 拒绝了候选配置。"];
            await MessageAsync("导入原理图", "候选配置未通过原生校验：\n" + string.Join("\n", reasons));
            return;
        }

        if (project is null || Stm32OfficialProjectStore.Fingerprint(project) != fingerprint)
        {
            await MessageAsync("导入原理图", "工程在导入期间已发生变化，未应用任何更改。");
            return;
        }

        if(!AddActions(actions)){await MessageAsync("导入原理图","原生规则不支持此配置，工程未修改。");return;}
        var summary = $"已应用 {actions.Count} 个动作。";
        if (conflicts.Count > 0) summary += "\n保留的手动配置：\n" + string.Join("\n", conflicts);
        await MessageAsync("导入原理图", summary);
    }

    private async Task<SchematicSnapshot?> ReadLiveSnapshotAsync()
    {
        await using var server = SchematicConnectorServer.Start();
        var wait = new SchematicWaitWindow(server.Port);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        wait.Closed += (_, _) => cts.Cancel();
        wait.Show(this);
        try
        {
            var json = await server.WaitForSnapshotAsync(cts.Token);
            wait.Close();
            return SchematicSnapshotReader.Parse(json);
        }
        catch (OperationCanceledException)
        {
            wait.Close();
            return null;
        }
        catch (Exception ex)
        {
            wait.Close();
            await MessageAsync("导入原理图", "连接失败：" + ex.Message);
            return null;
        }
    }

    private async Task<List<Stm32OfficialAssistance.PinMatch>?> ShowImportPreviewAsync(Stm32OfficialAssistance.SchematicImportPlan plan)
    {
        var window = new Window
        {
            Title = "原理图导入预览",
            Icon = Ui.AppIcon,
            Width = 760,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Ui.Panel,
            Foreground = Ui.Ink,
            FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI")
        };

        var list = new StackPanel { Spacing = 6, Margin = new Thickness(16) };
        var checks = new List<(CheckBox Box, Stm32OfficialAssistance.PinMatch Match)>();

        list.Children.Add(new TextBlock { Text = $"控制器：{plan.Controller.Reference}（{plan.Controller.Name}）", FontWeight = FontWeight.SemiBold });

        foreach (var match in plan.Confirmed)
        {
            var box = new CheckBox { IsChecked = true, Content = $"{match.CanonicalPin} → {match.Signal}  [{match.Net}]  ({match.Reason})" };
            checks.Add((box, match));
            list.Children.Add(box);
        }

        if (plan.Ambiguous.Count > 0)
        {
            list.Children.Add(new TextBlock { Text = "存在歧义（默认不勾选）：", Foreground = Brush.Parse("#A32B3C"), Margin = new Thickness(0, 8, 0, 0) });
            foreach (var match in plan.Ambiguous)
            {
                var box = new CheckBox { IsChecked = false, Content = $"{match.CanonicalPin} → {match.Signal}  [{match.Net}]  ({match.Reason})" };
                checks.Add((box, match));
                list.Children.Add(box);
            }
        }

        if (plan.Unidentified.Count > 0)
        {
            list.Children.Add(new TextBlock { Text = "未识别：", Foreground = Ui.Muted, Margin = new Thickness(0, 8, 0, 0) });
            foreach (var item in plan.Unidentified)
                list.Children.Add(new TextBlock { Text = item, Foreground = Ui.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        }

        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };

        var apply = new Button { Content = "应用所选", Background = Brush.Parse("#6545B5"), Foreground = Brushes.White, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 8) };
        var skip = new Button { Content = "跳过", Padding = new Thickness(16, 8), CornerRadius = new CornerRadius(8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(16, 0, 16, 14) };
        buttons.Children.Add(skip);
        buttons.Children.Add(apply);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(scroll);
        Grid.SetRow(buttons, 1);
        root.Children.Add(buttons);
        window.Content = root;

        List<Stm32OfficialAssistance.PinMatch>? result = null;
        apply.Click += (_, _) =>
        {
            result = checks.Where(c => c.Box.IsChecked == true).Select(c => c.Match).ToList();
            window.Close();
        };
        skip.Click += (_, _) => window.Close();

        await window.ShowDialog(this);
        return result;
    }

    private static Dictionary<string, string> ExistingPinAssignments(Stm32OfficialProject project)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in project.Actions)
        {
            if (action.Kind == Stm32OfficialActionKind.ClearPinout) result.Clear();
            else if (action.Kind == Stm32OfficialActionKind.Pin)
            {
                if (string.IsNullOrWhiteSpace(action.Name)) result.Remove(action.Target);
                else result[action.Target] = action.Name;
            }
        }
        return result;
    }
}
