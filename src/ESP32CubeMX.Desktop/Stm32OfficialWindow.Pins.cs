using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    private const string GpioIpName = "GPIO";

    private static readonly string[] GpioParameterNames =
    {
        "GPIO_PuPd", "GPIO_Speed", "GPIO_ModeDefaultOutputPP", "GPIO_ModeDefaultEXTI",
        "GPIO_Label", "GPIO_OutputLevel", "GPIO_Alternate", "GPIO_ExtiPin", "GPIO_ExtiPort"
    };

    private static readonly string[] GpioModeTokens =
    {
        "GPIO_Input", "GPIO_Output", "GPIO_Analog", "GPIO_EVENTOUT", "GPIO_EXTI"
    };

    private static readonly string[] GpioModeSignalNames =
    {
        "GPIO_Input", "GPIO_Output", "GPIO_Analog", "GPIO_EVENTOUT", "GPIO_EXTI"
    };

    private Control BuildPinConfiguration()
    {
        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("300,*,380"),
            Margin = new Thickness(0)
        };

        var left = BuildPinLeftColumn();
        Grid.SetColumn(left, 0);
        root.Children.Add(left);

        var center = BuildPinCenterColumn();
        Grid.SetColumn(center, 1);
        root.Children.Add(center);

        var right = BuildPinRightColumn();
        Grid.SetColumn(right, 2);
        root.Children.Add(right);

        return root;
    }

    private Control BuildPinLeftColumn()
    {
        var panel = new DockPanel { Margin = new Thickness(8) };

        var search = new TextBox
        {
            Watermark = "搜索外设 / 实例",
            Margin = new Thickness(0, 0, 0, 6)
        };
        search.TextChanged += (_, _) => RefreshIpList(search.Text);
        DockPanel.SetDock(search, Dock.Top);
        panel.Children.Add(search);

        var filter = new ComboBox
        {
            ItemsSource = new[] { "全部", "已配置", "未配置" },
            SelectedIndex = 0,
            Margin = new Thickness(0, 0, 0, 6)
        };
        filter.SelectionChanged += (_, _) => RefreshIpList(search.Text);
        DockPanel.SetDock(filter, Dock.Top);
        panel.Children.Add(filter);

        var list = new ListBox
        {
            Background = Ui.Panel,
            BorderBrush = Ui.Edge,
            BorderThickness = new Thickness(1),
            ItemTemplate = new FuncDataTemplate<string>((s, _) => new TextBlock
            {
            Text = s ?? "",
                FontSize = 12,
                Foreground = Ui.Ink,
                TextTrimming = TextTrimming.CharacterEllipsis
            })
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is string text && !string.IsNullOrWhiteSpace(text))
            {
                var ip = ResolveIpFromLabel(text);
                if (ip is not null)
                {
                    selectedIp = ip.Instance;
                    selectedPin = null;
                    RefreshWorkspace();
                }
            }
        };
        panel.Children.Add(list);

        _pinIpList = list;
        _pinIpFilter = filter;
        _pinIpSearch = search;
        RefreshIpList("");
        return panel;
    }

    private Control BuildPinCenterColumn()
    {
        var panel = new DockPanel { Margin = new Thickness(8) };

        var header = new TextBlock
        {
            Text = "物理封装",
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Ui.Ink,
            Margin = new Thickness(0, 0, 0, 6)
        };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);

        if (device is null)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "尚未加载芯片。",
                Foreground = Ui.Muted,
                Margin = new Thickness(8)
            });
            return panel;
        }

        var view = new Stm32OfficialPackageView(
            device,
            PinAssignments,
            selectedPin,
            pin =>
            {
                selectedPin = pin.Name;
                selectedIp = null;
                RefreshWorkspace();
            });
        panel.Children.Add(view);
        return panel;
    }

    private Control BuildPinRightColumn()
    {
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Ui.Subtle
        };

        var content = new StackPanel { Spacing = 8, Margin = new Thickness(8) };

        if (device is null)
        {
            content.Children.Add(Text("尚未加载芯片。", false));
            scroll.Content = content;
            return scroll;
        }

        if (!string.IsNullOrWhiteSpace(selectedPin))
        {
            content.Children.Add(BuildPinEditor(selectedPin));
        }
        else if (!string.IsNullOrWhiteSpace(selectedIp))
        {
            content.Children.Add(BuildIpEditor(selectedIp));
        }
        else
        {
            content.Children.Add(Text("请选择左侧外设或中间封装上的引脚。", false));
        }

        scroll.Content = content;
        return scroll;
    }

    private Control BuildPinEditor(string pinName)
    {
        var pin = device!.Pins.FirstOrDefault(p => string.Equals(p.Name, pinName, StringComparison.OrdinalIgnoreCase));
        if (pin is null)
        {
            return Card(Text($"引脚 {pinName} 不在当前芯片描述符中。", false));
        }

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Text($"引脚 {pin.Name}", true));
        stack.Children.Add(Text($"位置 {pin.Position} · 类型 {pin.Type}", false));

        if (pin.IsVirtual)
        {
            stack.Children.Add(Text("虚拟引脚", false));
        }

        var signals = pin.Signals;
        if (signals.Count == 0)
        {
            stack.Children.Add(Text("该引脚没有官方信号定义。", false));
            return Card(stack);
        }

        var signalLabels = new List<string>();
        var signalMap = new Dictionary<string, Stm32OfficialSignal>(StringComparer.Ordinal);
        foreach (var signal in signals)
        {
            var label = signal.Name;
            if (signal.Alternate is int af) label += $" · AF{af}";
            if (!string.IsNullOrWhiteSpace(signal.IoModes)) label += $" · {signal.IoModes}";
            signalLabels.Add(label);
            signalMap[label] = signal;
        }

        var signalList = new ListBox
        {
            ItemsSource = signalLabels,
            Height = 180,
            Background = Ui.Panel,
            BorderBrush = Ui.Edge,
            BorderThickness = new Thickness(1),
            ItemTemplate = new FuncDataTemplate<string>((s, _) => new TextBlock
            {
            Text = s ?? "",
                FontSize = 12,
                Foreground = Ui.Ink,
                TextTrimming = TextTrimming.CharacterEllipsis
            })
        };
        stack.Children.Add(signalList);

        var pendingSignal = new TextBlock { Foreground = Ui.Muted, FontSize = 12 };
        stack.Children.Add(pendingSignal);

        var gpioParams = new List<Control>();
        var gpioValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var gpioProfile = LoadGpioProfile();

        if (gpioProfile is not null)
        {
            foreach (var name in GpioParameterNames)
            {
                var parameter = gpioProfile.Parameters.FirstOrDefault(p =>
                    string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (parameter is null) continue;

                var control = BuildParameterControl(parameter, gpioValues, name);
                gpioParams.Add(Field(parameter.Label.Length > 0 ? parameter.Label : parameter.Name, control));
            }
        }

        foreach (var control in gpioParams) stack.Children.Add(control);

        var apply = MakeButton("应用", async () =>
        {
            if (signalList.SelectedItem is not string selectedLabel || !signalMap.TryGetValue(selectedLabel, out var signal))
            {
                SetStatus("请先选择一个信号。");
                return;
            }

            var actions = new List<Stm32OfficialAction>
            {
                new(Stm32OfficialActionKind.Pin, pin.Name, signal.Name)
            };

            foreach (var pair in gpioValues)
            {
                if (string.IsNullOrWhiteSpace(pair.Value)) continue;
                actions.Add(new Stm32OfficialAction(Stm32OfficialActionKind.GpioParameter, pin.Name, pair.Key, pair.Value));
            }

            AddActions(actions);
            SetStatus($"已添加引脚 {pin.Name} → {signal.Name} 的待执行动作。");
            await Task.CompletedTask;
        }, true);
        stack.Children.Add(apply);

        var clear = MakeButton("清除引脚", async () =>
        {
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.Pin, pin.Name, "") });
            SetStatus($"已添加清除引脚 {pin.Name} 的动作。");
            await Task.CompletedTask;
        });
        stack.Children.Add(clear);

        signalList.SelectionChanged += (_, _) =>
        {
            if (signalList.SelectedItem is string label && signalMap.TryGetValue(label, out var signal))
            {
                pendingSignal.Text = $"待应用：{signal.Name}" + (signal.Alternate is int af ? $" (AF{af})" : "");
            }
        };

        return Card(stack);
    }

    private Control BuildIpEditor(string instance)
    {
        var ip = device!.Peripherals.FirstOrDefault(p =>
            string.Equals(p.Instance, instance, StringComparison.OrdinalIgnoreCase));
        if (ip is null)
        {
            return Card(Text($"外设 {instance} 不在当前芯片描述符中。", false));
        }

        var profile = database.LoadProfile(ip);
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Text($"{ip.Name} · {ip.Instance}", true));
        stack.Children.Add(Text($"版本 {ip.Version}", false));

        if (!string.IsNullOrWhiteSpace(profile.MissingReason))
        {
            stack.Children.Add(Text($"资料不可用：{profile.MissingReason}", false));
            stack.Children.Add(MakeButton("查询", async () => await QueryAsync("profile", ip.Instance)));
            return Card(stack);
        }

        var modes = profile.Modes.Where(m => !m.Abstract).ToList();
        var modeLabels = modes.Select(m => m.Name).ToList();
        var modeList = new ListBox
        {
            ItemsSource = modeLabels,
            Height = 140,
            Background = Ui.Panel,
            BorderBrush = Ui.Edge,
            BorderThickness = new Thickness(1),
            ItemTemplate = new FuncDataTemplate<string>((s, _) => new TextBlock
            {
            Text = s ?? "",
                FontSize = 12,
                Foreground = Ui.Ink,
                TextTrimming = TextTrimming.CharacterEllipsis
            })
        };
        stack.Children.Add(modeList);

        var addMode = MakeButton("添加模式", async () =>
        {
            if (modeList.SelectedItem is not string modeName)
            {
                SetStatus("请先选择一个模式。");
                return;
            }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.Mode, ip.Instance, modeName) });
            SetStatus($"已添加模式 {modeName}。");
            await Task.CompletedTask;
        }, true);
        stack.Children.Add(addMode);

        var queryRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        queryRow.Children.Add(MakeButton("查询可用模式", async () => await QueryAsync("available", ip.Instance)));
        queryRow.Children.Add(MakeButton("查询活动模式", async () => await QueryAsync("active", ip.Instance)));
        stack.Children.Add(queryRow);

        var tabs = new TabControl
        {
            Margin = new Thickness(0, 6, 0, 0)
        };

        tabs.Items.Add(new TabItem
        {
            Header = "参数",
            Content = BuildIpParameterTab(ip, profile, modeList)
        });
        tabs.Items.Add(new TabItem
        {
            Header = "DMA",
            Content = BuildIpDmaTab(ip)
        });
        tabs.Items.Add(new TabItem
        {
            Header = "NVIC",
            Content = BuildIpNvicTab(ip)
        });
        tabs.Items.Add(new TabItem
        {
            Header = "GPIO",
            Content = BuildIpGpioTab(ip)
        });

        stack.Children.Add(tabs);
        return Card(stack);
    }

    private Control BuildIpParameterTab(Stm32OfficialIp ip, Stm32OfficialIpProfile profile, ListBox modeList)
    {
        var panel = new StackPanel { Spacing = 6 };

        var search = new TextBox { Watermark = "搜索参数" };
        panel.Children.Add(search);

        var paramList = new ListBox
        {
            Height = 200,
            Background = Ui.Panel,
            BorderBrush = Ui.Edge,
            BorderThickness = new Thickness(1),
            ItemTemplate = new FuncDataTemplate<string>((s, _) => new TextBlock
            {
            Text = s ?? "",
                FontSize = 12,
                Foreground = Ui.Ink,
                TextTrimming = TextTrimming.CharacterEllipsis
            })
        };
        panel.Children.Add(paramList);

        var valueBox = new TextBox { Watermark = "参数值" };
        panel.Children.Add(Field("值", valueBox));

        var apply = MakeButton("应用参数", async () =>
        {
            if (paramList.SelectedItem is not string label || string.IsNullOrWhiteSpace(valueBox.Text))
            {
                SetStatus("请选择参数并填写值。");
                return;
            }
            var name = label.Split(' ')[0];
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.IpParameter, ip.Instance, name, valueBox.Text.Trim()) });
            SetStatus($"已添加参数 {name}。");
            await Task.CompletedTask;
        }, true);
        panel.Children.Add(apply);

        void Refresh(string? filter)
        {
            var names = new List<string>();
            var modeName = modeList.SelectedItem as string;
            var mode = profile.Modes.FirstOrDefault(m => string.Equals(m.Name, modeName, StringComparison.OrdinalIgnoreCase));
            var inherited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (mode is not null)
            {
                foreach (var p in mode.Parameters) inherited.Add(p);
                var baseName = mode.BaseMode;
                while (!string.IsNullOrWhiteSpace(baseName))
                {
                    var baseMode = profile.Modes.FirstOrDefault(m => string.Equals(m.Name, baseName, StringComparison.OrdinalIgnoreCase));
                    if (baseMode is null) break;
                    foreach (var p in baseMode.Parameters) inherited.Add(p);
                    baseName = baseMode.BaseMode;
                }
            }

            foreach (var parameter in profile.Parameters)
            {
                if (!parameter.Visible) continue;
                if (mode is not null && inherited.Count > 0 && !inherited.Contains(parameter.Name)) continue;
                if (!string.IsNullOrWhiteSpace(filter) && parameter.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var text = parameter.Name;
                if (!string.IsNullOrWhiteSpace(parameter.DefaultValue)) text += $" = {parameter.DefaultValue}";
                if (parameter.Choices.Count > 0) text += $" [{string.Join("/", parameter.Choices.Select(c => c.Value))}]";
                names.Add(text);
            }
            paramList.ItemsSource = names;
        }

        search.TextChanged += (_, _) => Refresh(search.Text);
        modeList.SelectionChanged += (_, _) => Refresh(search.Text);
        Refresh("");
        return panel;
    }

    private Control BuildIpDmaTab(Stm32OfficialIp ip)
    {
        var panel = new StackPanel { Spacing = 6 };
        var requestBox = new TextBox { Watermark = "DMA 请求" };
        panel.Children.Add(Field("请求", requestBox));

        var flowBox = new TextBox { Watermark = "Flow" };
        panel.Children.Add(Field("Flow", flowBox));

        var paramBox = new TextBox { Watermark = "参数" };
        panel.Children.Add(Field("参数", paramBox));

        var valueBox = new TextBox { Watermark = "值" };
        panel.Children.Add(Field("值", valueBox));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(MakeButton("添加 DMA", async () =>
        {
            if (string.IsNullOrWhiteSpace(requestBox.Text)) { SetStatus("请填写 DMA 请求。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.DmaAdd, requestBox.Text.Trim()) });
            await Task.CompletedTask;
        }, true));
        row.Children.Add(MakeButton("删除 DMA", async () =>
        {
            if (string.IsNullOrWhiteSpace(requestBox.Text)) { SetStatus("请填写 DMA 请求。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.DmaDelete, requestBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置 Flow", async () =>
        {
            if (string.IsNullOrWhiteSpace(requestBox.Text) || string.IsNullOrWhiteSpace(flowBox.Text)) { SetStatus("请填写请求与 Flow。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.DmaFlow, requestBox.Text.Trim(), flowBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置参数", async () =>
        {
            if (string.IsNullOrWhiteSpace(requestBox.Text) || string.IsNullOrWhiteSpace(paramBox.Text)) { SetStatus("请填写请求与参数。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.DmaParameter, requestBox.Text.Trim(), paramBox.Text.Trim(), (valueBox.Text??"").Trim(), (flowBox.Text??"").Trim()) });
            await Task.CompletedTask;
        }));
        panel.Children.Add(row);
        return panel;
    }

    private Control BuildIpNvicTab(Stm32OfficialIp ip)
    {
        var panel = new StackPanel { Spacing = 6 };
        var irqBox = new TextBox { Watermark = "IRQ 编号" };
        panel.Children.Add(Field("IRQ", irqBox));

        var priorityBox = new TextBox { Watermark = "优先级" };
        panel.Children.Add(Field("优先级", priorityBox));

        var subBox = new TextBox { Watermark = "子优先级" };
        panel.Children.Add(Field("子优先级", subBox));

        var handlerBox = new TextBox { Watermark = "处理函数" };
        panel.Children.Add(Field("处理函数", handlerBox));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(MakeButton("启用", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text)) { SetStatus("请填写 IRQ。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicEnable, irqBox.Text.Trim()) });
            await Task.CompletedTask;
        }, true));
        row.Children.Add(MakeButton("禁用", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text)) { SetStatus("请填写 IRQ。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicDisable, irqBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置优先级", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text) || string.IsNullOrWhiteSpace(priorityBox.Text)) { SetStatus("请填写 IRQ 与优先级。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicPriority, irqBox.Text.Trim(), "", priorityBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置子优先级", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text) || string.IsNullOrWhiteSpace(subBox.Text)) { SetStatus("请填写 IRQ 与子优先级。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicSubpriority, irqBox.Text.Trim(), "", subBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置处理函数", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text) || string.IsNullOrWhiteSpace(handlerBox.Text)) { SetStatus("请填写 IRQ 与处理函数。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicHandler, irqBox.Text.Trim(), handlerBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        panel.Children.Add(row);
        return panel;
    }

    private Control BuildIpGpioTab(Stm32OfficialIp ip)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Text("GPIO 参数请在上方引脚编辑器中选择具体引脚后配置。", false));
        return panel;
    }

    private Stm32OfficialIpProfile? LoadGpioProfile()
    {
        if (device is null) return null;
        var gpio = device.Peripherals.FirstOrDefault(p =>
            string.Equals(p.Name, GpioIpName, StringComparison.OrdinalIgnoreCase));
        return gpio is null ? null : database.LoadProfile(gpio);
    }

    private Control BuildParameterControl(Stm32OfficialParameter parameter, Dictionary<string, string> values, string key)
    {
        if (parameter.Choices.Count > 0)
        {
            var combo = new ComboBox
            {
                ItemsSource = parameter.Choices.Select(c => c.Value).ToList(),
                SelectedItem = parameter.DefaultValue
            };
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is string v) values[key] = v;
            };
            return combo;
        }

        var box = new TextBox { Text = parameter.DefaultValue };
        box.TextChanged += (_, _) => values[key] = box.Text ?? "";
        return box;
    }

    private void RefreshIpList(string? filter)
    {
        if (_pinIpList is null || device is null) return;

        var filterMode = _pinIpFilter?.SelectedIndex ?? 0;
        var labels = new List<string>();
        foreach (var ip in device.Peripherals)
        {
            var label = $"{ip.Name} · {ip.Instance}";
            if (!string.IsNullOrWhiteSpace(filter) && label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;

            bool configured = PinAssignments.Values.Any(v =>
                !string.IsNullOrWhiteSpace(v) && v.StartsWith(ip.Instance, StringComparison.OrdinalIgnoreCase));
            if (filterMode == 1 && !configured) continue;
            if (filterMode == 2 && configured) continue;

            labels.Add(label);
        }

        _pinIpList.ItemsSource = labels;
    }

    private Stm32OfficialIp? ResolveIpFromLabel(string label)
    {
        if (device is null) return null;
        var instance = label.Contains('·') ? label[(label.IndexOf('·') + 1)..].Trim() : label.Trim();
        return device.Peripherals.FirstOrDefault(p =>
            string.Equals(p.Instance, instance, StringComparison.OrdinalIgnoreCase));
    }

    private ListBox? _pinIpList;
    private ComboBox? _pinIpFilter;
    private TextBox? _pinIpSearch;
}
