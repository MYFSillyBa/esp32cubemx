using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>
/// STM32CubeMX clock-tree view. Every node, label and position comes from the
/// official clock-tree XML used by STM32CubeMX (x/y and posX/posY kept 1:1).
/// The view itself does not invent, rename or lay out clock elements.
/// </summary>
internal sealed class Stm32OfficialClockView : UserControl
{
    private const double OriginX = 190;
    private const double OriginY = 140;
    private const double LabelOriginX = 188;
    private const double LabelOriginY = 140;
    private static readonly IBrush SourceFill = Brush.Parse("#39A9DC");
    private static readonly IBrush SignalInk = Brush.Parse("#03234B");
    private static readonly IBrush ConstraintInk = Brush.Parse("#39A9DC");
    private static readonly IBrush ValueInk = Brush.Parse("#4F5251");
    private readonly Stm32OfficialClockGraph _graph;
    private readonly IReadOnlyDictionary<string, string> _iocValues;
    private readonly bool _verified;
    private readonly Action<Stm32OfficialClockNode> _select;
    private readonly string? _selected;

    public Stm32OfficialClockView(
        Stm32OfficialClockGraph graph,
        IReadOnlyDictionary<string, string> iocValues,
        bool verified,
        string? selected,
        Action<Stm32OfficialClockNode> select)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _iocValues = iocValues ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _verified = verified;
        _selected = selected;
        _select = select ?? throw new ArgumentNullException(nameof(select));

        var canvas = new Canvas { Background = Brushes.Transparent };
        var scroll = new ScrollViewer
        {
            Content = canvas,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Ui.Subtle,
            Height = 600
        };
        var root = new DockPanel();
        if (!_verified)
        {
            var status = new Border
            {
                Background = Ui.BrandYellowSoft,
                BorderBrush = Ui.BrandYellow,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(10, 6),
                Child = new TextBlock { Text = "配置待校验 · 以下为上次快照的官方时钟节点", Foreground = Ui.BrandYellowInk, FontSize = 12 }
            };
            DockPanel.SetDock(status, Dock.Top);
            root.Children.Add(status);
        }
        var source = new Border
        {
            Background = Brush.Parse("#F7FAFC"),
            BorderBrush = Ui.Edge,
            BorderThickness = new Thickness(1, 0, 1, 0),
            Padding = new Thickness(8, 3),
            Child = new TextBlock
            {
                Text = $"官方时钟树 · {graph.Name} · {graph.Nodes.Count} 个节点 / {graph.Labels?.Count ?? 0} 个标签 · 坐标来自 {Path.GetFileName(graph.SourceFile)}",
                FontSize = 11,
                Foreground = Ui.Muted
            }
        };
        DockPanel.SetDock(source, Dock.Bottom);
        root.Children.Add(source);
        root.Children.Add(scroll);
        Content = root;

        Build(canvas);
    }

    private void Build(Canvas canvas)
    {
        var nodes = _graph.Nodes;
        if (nodes.Count == 0)
        {
            canvas.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_graph.MissingReason) ? "当前芯片没有可显示的时钟图资料。" : $"时钟图资料不可用：{_graph.MissingReason}",
                Foreground = Ui.Muted,
                FontSize = 13,
                Margin = new Thickness(16)
            });
            canvas.Width = 480;
            canvas.Height = 120;
            return;
        }

        var byId = new Dictionary<string, Stm32OfficialClockNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes) byId.TryAdd(node.Id, node);
        var rects = nodes.ToDictionary(node => node, NodeRect);

        // Wires are drawn first, using the official node coordinates and from/to ids.
        foreach (var node in nodes)
        {
            if (!rects.TryGetValue(node, out var to)) continue;
            foreach (var input in node.Inputs)
            {
                if (string.IsNullOrWhiteSpace(input.From)) continue;
                if (!byId.TryGetValue(input.From, out var fromNode) || !rects.TryGetValue(fromNode, out var from)) continue;
                AddWire(canvas, from, to, node.Kind);
            }
        }

        foreach (var node in nodes)
        {
            if (rects.TryGetValue(node, out var rect)) canvas.Children.Add(BuildNodeControl(node, rect));
        }

        // Labels come after nodes and never participate in hit testing, so every
        // visible text from the official clock XML remains readable on top.
        foreach (var label in _graph.Labels ?? [])
        {
            if (string.IsNullOrWhiteSpace(label.Text)) continue;
            var block = new TextBlock
            {
                Text = label.Text,
                FontSize = 12,
                FontWeight = label.Kind.Contains("muxLabel", StringComparison.OrdinalIgnoreCase) ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = label.Kind.Equals("Signal", StringComparison.OrdinalIgnoreCase) ? SignalInk
                    : label.Kind.Contains("constraint", StringComparison.OrdinalIgnoreCase) ? ConstraintInk
                    : ValueInk,
                IsHitTestVisible = false
            };
            if (label.Kind.Contains("SpecialInfo", StringComparison.OrdinalIgnoreCase))
                block.FontWeight = FontWeight.Bold;
            Canvas.SetLeft(block, label.X - LabelOriginX);
            Canvas.SetTop(block, label.Y - LabelOriginY);
            canvas.Children.Add(block);
        }

        foreach (var button in _graph.Buttons ?? [])
        {
            var check = new CheckBox { Content = button.Text, FontSize = 11, IsHitTestVisible = false, IsChecked = false };
            Canvas.SetLeft(check, button.X - OriginX);
            Canvas.SetTop(check, button.Y - OriginY);
            canvas.Children.Add(check);
        }

        double maxX = rects.Values.Max(r => r.Right) + 24;
        double maxY = rects.Values.Max(r => r.Bottom) + 24;
        foreach (var label in _graph.Labels ?? [])
        {
            maxX = Math.Max(maxX, label.X - LabelOriginX + Math.Min(420, Math.Max(30, label.Text.Length * 6.5)));
            maxY = Math.Max(maxY, label.Y - LabelOriginY + 22);
        }
        canvas.Width = Math.Max(1150, maxX + 24);
        canvas.Height = Math.Max(560, maxY + 24);
    }

    private static Rect NodeRect(Stm32OfficialClockNode node)
    {
        int inputs = node.Inputs.Count(i => !string.IsNullOrWhiteSpace(i.From));
        if (node.Id.Equals("CortexPrescaler", StringComparison.OrdinalIgnoreCase))
            return new Rect(node.X - OriginX, node.Y - 136, 55, 20);
        return node.Kind.ToLowerInvariant() switch
        {
            "fixedsource" => new Rect(node.X - OriginX, node.Y - 136, 55, 25),
            "variedsource" => new Rect(node.X - OriginX, node.Y - 135, 55, 27),
            "devisor" or "multiplicator" => new Rect(node.X - OriginX, node.Y - 136, 34, 24),
            "output" or "activeoutput" => new Rect(node.X - OriginX, node.Y - OriginY, 60, 24),
            "multiplexor" => new Rect(node.X - (inputs >= 4 ? 192 : inputs == 2 ? 190 : 189), node.Y - (inputs == 2 ? 135 : 138), 17, inputs <= 2 ? 50 : 90),
            _ => new Rect(node.X - OriginX, node.Y - 136, 60, 24)
        };
    }

    private static void AddWire(Canvas canvas, Rect from, Rect to, string destinationKind)
    {
        var pen = new Pen(Brush.Parse("#91AFC1"), 1.15);
        var start = new Point(from.Right, from.Y + from.Height / 2);
        var end = new Point(to.Left, to.Y + to.Height / 2);
        double mid = start.X + (end.X - start.X) / 2;
        // Mostly-horizontal pins use the familiar CubeMX elbow; long hops use a short vertical bus.
        var points = new List<Point> { start };
        if (Math.Abs(end.Y - start.Y) > 1)
        {
            points.Add(new Point(mid, start.Y));
            points.Add(new Point(mid, end.Y));
        }
        points.Add(end);
        for (int i = 1; i < points.Count; i++)
        {
            canvas.Children.Add(new Avalonia.Controls.Shapes.Line
            {
                StartPoint = points[i - 1], EndPoint = points[i],
                Stroke = pen.Brush, StrokeThickness = pen.Thickness
            });
        }
    }

    private Control BuildNodeControl(Stm32OfficialClockNode node, Rect rect)
    {
        if (node.Kind.Equals("multiplexor", StringComparison.OrdinalIgnoreCase)) return BuildMuxControl(node, rect);
        bool selected = string.Equals(_selected, node.Id, StringComparison.OrdinalIgnoreCase);
        bool source = node.Kind.Contains("source", StringComparison.OrdinalIgnoreCase);
        IBrush fill = selected ? Ui.Accent : source ? SourceFill : Brushes.White;
        IBrush border = selected ? Ui.BrandYellow : Brush.Parse("#4F5251");
        IBrush ink = selected ? Brushes.White : ValueInk;

        var button = new Button
        {
            Width = rect.Width,
            Height = rect.Height,
            Padding = new Thickness(1, 0, 1, 0),
            Background = fill,
            BorderBrush = border,
            BorderThickness = new Thickness(selected ? 2 : 1),
            CornerRadius = new CornerRadius(0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 15.5,
            Foreground = ink,
            Content = new TextBlock
            {
                Text = DisplayValue(node), FontSize = 15.5, FontWeight = source ? FontWeight.Bold : FontWeight.Normal,
                Foreground = ink, HorizontalAlignment = HorizontalAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
        ToolTip.SetTip(button, $"STM32CubeMX 时钟节点：{node.Id}\n类型：{node.Kind}\n参数：{node.Parameter}"
            + (node.Enable.Length > 0 ? $"\n使能条件：{node.Enable}" : "")
            + $"\n官方坐标：({node.X}, {node.Y})");
        Avalonia.Automation.AutomationProperties.SetName(button, $"STM32CubeMX 时钟节点 {node.Id}");
        button.Click += (_, _) => _select(node);
        Canvas.SetLeft(button, rect.X);
        Canvas.SetTop(button, rect.Y);
        return button;
    }

    private Control BuildMuxControl(Stm32OfficialClockNode node, Rect rect)
    {
        // CubeMX lays out multiplexers as a narrow radio-button column, while the
        // option names come from the separate official signal labels.
        var host = new Canvas { Width = rect.Width, Height = rect.Height };
        var current = CurrentRaw(node);
        var inputs = node.Inputs.Where(i => !string.IsNullOrWhiteSpace(i.From)).ToArray();
        for (int i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            var radio = new RadioButton
            {
                Width = 16, Height = 16, MinWidth = 0, Padding = new Thickness(0), Margin = new Thickness(0),
                IsChecked = !string.IsNullOrWhiteSpace(input.RefValue) && string.Equals(input.RefValue, current, StringComparison.OrdinalIgnoreCase),
                IsHitTestVisible = false, Focusable = false, GroupName = "official_mux_" + node.Id
            };
            double y = inputs.Length <= 1 ? (rect.Height - 16) / 2 : (rect.Height - 16) * i / (inputs.Length - 1);
            Canvas.SetLeft(radio, 0);
            Canvas.SetTop(radio, y);
            host.Children.Add(radio);
        }
        var hit = new Button
        {
            Width = rect.Width, Height = rect.Height, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(0)
        };
        ToolTip.SetTip(hit, $"STM32CubeMX 时钟选择节点：{node.Id}\n类型：{node.Kind}\n参数：{node.Parameter}"
            + (node.Enable.Length > 0 ? $"\n使能条件：{node.Enable}" : ""));
        Avalonia.Automation.AutomationProperties.SetName(hit, $"STM32CubeMX 时钟节点 {node.Id}");
        hit.Click += (_, _) => _select(node);
        host.Children.Add(hit);
        Canvas.SetLeft(host, rect.X);
        Canvas.SetTop(host, rect.Y);
        return host;
    }

    private string? CurrentRaw(Stm32OfficialClockNode node)
    {
        foreach (var part in node.Parameter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var raw = Lookup(part);
            if (!string.IsNullOrWhiteSpace(raw)) return raw.Trim();
        }
        return null;
    }

    private string DisplayValue(Stm32OfficialClockNode node)
    {
        if (string.IsNullOrWhiteSpace(node.Parameter)) return string.Empty;
        string? raw = null;
        foreach (var part in node.Parameter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            raw = Lookup(part);
            if (!string.IsNullOrWhiteSpace(raw)) break;
        }
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        raw = raw.Trim();
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            bool frequency = node.Parameter.Contains("Freq", StringComparison.OrdinalIgnoreCase)
                || node.Parameter.Contains("Value", StringComparison.OrdinalIgnoreCase)
                || node.Parameter.Contains("HSE_VALUE", StringComparison.OrdinalIgnoreCase)
                || node.Parameter.Contains("HSI_VALUE", StringComparison.OrdinalIgnoreCase)
                || node.Parameter.Contains("LSI_VALUE", StringComparison.OrdinalIgnoreCase)
                || node.Parameter.Contains("LSE_VALUE", StringComparison.OrdinalIgnoreCase);
            return frequency ? FormatFrequencyValue(number) : number.ToString("0.###", CultureInfo.InvariantCulture);
        }

        // Official RCC values are enum names. Show the same short form CubeMX
        // puts in the editable clock boxes, e.g. RCC_HCLK_DIV4 -> 4, RCC_SYSCLKSOURCE_PLLCLK -> PLLCLK.
        var div = Regex.Match(raw, @"(?:^|_)DIV(?<n>\d+)$", RegexOptions.IgnoreCase);
        if (div.Success) return div.Groups["n"].Value;
        if (raw.All(ch => char.IsUpper(ch) || char.IsDigit(ch) || ch == '_') && raw.Contains('_'))
        {
            var last = raw.LastIndexOf('_');
            if (last >= 0 && last + 1 < raw.Length) return raw[(last + 1)..];
        }
        return raw;
    }

    private string? Lookup(string parameter)
    {
        string[] candidates = { $"RCC.{parameter}", $"RCC.{parameter}.Ext", parameter };
        foreach (var candidate in candidates)
            if (_iocValues.TryGetValue(candidate, out var value) && !string.IsNullOrWhiteSpace(value)) return value;
        foreach (var pair in _iocValues)
            if ((pair.Key.EndsWith($"RCC.{parameter}", StringComparison.OrdinalIgnoreCase)
                || pair.Key.EndsWith($"RCC.{parameter}.Ext", StringComparison.OrdinalIgnoreCase))
                && !string.IsNullOrWhiteSpace(pair.Value)) return pair.Value;
        return null;
    }

    private static string FormatFrequencyValue(double value)
    {
        // CubeMX exposes the unit separately in the label (for example
        // "SYSCLK (MHz)" / "To RTC (KHz)"), so the numeric field itself is
        // scaled without appending a unit. Keep up to three decimal places.
        if (value >= 1_000_000) return (value / 1_000_000).ToString("0.###", CultureInfo.InvariantCulture);
        if (value >= 1_000) return (value / 1_000).ToString("0.###", CultureInfo.InvariantCulture);
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
