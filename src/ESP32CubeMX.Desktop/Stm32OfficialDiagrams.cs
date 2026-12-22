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
/// Physical top-view package drawing built only from the official descriptor pin positions.
/// No pin mapping is guessed: every pad/ball label comes from <see cref="Stm32OfficialPin.Position"/>.
/// </summary>
internal sealed class Stm32OfficialPackageView : UserControl
{
    private const double PadSize = 14;
    private const double PadGap = 6;
    private const double BodyMargin = 26;
    private const double LabelWidth = 168;
    private const double LabelHeight = 18;
    private const double MinZoom = 0.6;
    private const double MaxZoom = 3.0;

    private static readonly Regex NumberedPackageRegex = new(
        "(QFP|QFN|UFQFPN|VFQFPN|UQFN)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex TwoSidePackageRegex = new(
        "(SO|SSOP|TSSOP|MSOP|DFN)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex BallRegex = new(
        "^([A-Za-z]+)([0-9]+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex NumberRegex = new(
        "^[0-9]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Stm32OfficialDevice _device;
    private readonly IReadOnlyDictionary<string, string> _assignments;
    private readonly Action<Stm32OfficialPin> _select;
    private string? _selected;
    private double _zoom = 1.0;
    private readonly ScrollViewer _scroll;
    private readonly Canvas _canvas;
    private readonly TextBlock _zoomLabel;

    public Stm32OfficialPackageView(
        Stm32OfficialDevice device,
        IReadOnlyDictionary<string, string> assignments,
        string? selected,
        Action<Stm32OfficialPin> select)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _assignments = assignments ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _select = select ?? throw new ArgumentNullException(nameof(select));
        _selected = selected;

        _canvas = new Canvas { Background = Brushes.Transparent };
        _scroll = new ScrollViewer
        {
            Content = _canvas,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Ui.Subtle,
            MinHeight = 320
        };

        _zoomLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Ui.Muted,
            FontSize = 12,
            Margin = new Thickness(8, 0, 0, 0)
        };

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 6)
        };
        toolbar.Children.Add(MakeZoomButton("缩小", "缩小封装视图", () => SetZoom(_zoom / 1.2)));
        toolbar.Children.Add(MakeZoomButton("放大", "放大封装视图", () => SetZoom(_zoom * 1.2)));
        toolbar.Children.Add(MakeZoomButton("重置", "重置封装视图缩放", () => SetZoom(1.0)));
        toolbar.Children.Add(_zoomLabel);

        var root = new DockPanel { Margin = new Thickness(0) };
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(_scroll);
        Content = root;

        Rebuild();
    }

    private Button MakeZoomButton(string text, string accessibleName, Action action)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(10, 4),
            FontSize = 12,
            Background = Ui.Panel,
            Foreground = Ui.Ink,
            BorderBrush = Ui.Edge,
            BorderThickness = new Thickness(1)
        };
        button.Click += (_, _) => action();
        Avalonia.Automation.AutomationProperties.SetName(button, accessibleName);
        return button;
    }

    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        Rebuild();
    }

    private void Rebuild()
    {
        _canvas.Children.Clear();
        _zoomLabel.Text = $"{Math.Round(_zoom * 100)}%";

        var physical = new List<Stm32OfficialPin>();
        var virtualPins = new List<Stm32OfficialPin>();
        foreach (var pin in _device.Pins)
        {
            if (pin.IsVirtual) virtualPins.Add(pin);
            else physical.Add(pin);
        }

        var packageName = _device.Entry.Package ?? "";
        var numbered = physical.Where(p => NumberRegex.IsMatch(p.Position.Trim())).ToList();
        var balls = physical.Where(p => BallRegex.IsMatch(p.Position.Trim())).ToList();

        bool isNumberedPackage = NumberedPackageRegex.IsMatch(packageName) && numbered.Count > 0;
        bool isTwoSide = TwoSidePackageRegex.IsMatch(packageName) && numbered.Count > 0;
        bool isBallPackage = (packageName.Contains("BGA", StringComparison.OrdinalIgnoreCase)
            || packageName.Contains("WLCSP", StringComparison.OrdinalIgnoreCase)
            || packageName.Contains("CSP", StringComparison.OrdinalIgnoreCase))
            && balls.Count > 0;

        if (isBallPackage)
        {
            BuildBallGrid(balls);
        }
        else if (isTwoSide)
        {
            BuildTwoSide(numbered);
        }
        else if (isNumberedPackage)
        {
            BuildPerimeter(numbered);
        }
        else
        {
            BuildPadList(physical);
        }

        if (virtualPins.Count > 0)
        {
            BuildVirtualList(virtualPins);
        }
    }

    private void BuildPerimeter(List<Stm32OfficialPin> pins)
    {
        var ordered = pins
            .Select(p => (Pin: p, Number: int.TryParse(p.Position.Trim(), out var n) ? n : int.MaxValue))
            .OrderBy(x => x.Number)
            .Select(x => x.Pin)
            .ToList();

        int count = ordered.Count;
        int perSide = (int)Math.Ceiling(count / 4.0);
        double bodySide = perSide * (PadSize + PadGap) + PadGap;
        double totalWidth = bodySide + 2 * (BodyMargin + LabelWidth);
        double totalHeight = bodySide + 2 * (BodyMargin + LabelHeight);

        double bodyX = BodyMargin + LabelWidth;
        double bodyY = BodyMargin + LabelHeight;

        var body = new Border
        {
            Width = bodySide,
            Height = bodySide,
            Background = Ui.Ink,
            BorderBrush = Ui.Muted,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6)
        };
        Canvas.SetLeft(body, bodyX);
        Canvas.SetTop(body, bodyY);
        _canvas.Children.Add(body);

        var pin1 = new Border
        {
            Width = 8,
            Height = 8,
            Background = Ui.BrandYellow,
            CornerRadius = new CornerRadius(4)
        };
        Canvas.SetLeft(pin1, bodyX + 8);
        Canvas.SetTop(pin1, bodyY + 8);
        _canvas.Children.Add(pin1);

        var title = new TextBlock
        {
            Text = $"{_device.Entry.Package} · {count} 引脚",
            Foreground = Brushes.White,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Center,
            Width = bodySide - 16
        };
        Canvas.SetLeft(title, bodyX + 8);
        Canvas.SetTop(title, bodyY + bodySide / 2 - 10);
        _canvas.Children.Add(title);

        for (int i = 0; i < count; i++)
        {
            var pin = ordered[i];
            int side = i / perSide;
            int index = i % perSide;
            double offset = PadGap + index * (PadSize + PadGap);

            double padX, padY;
            double labelX, labelY;
            switch (side)
            {
                case 0: // left, top to bottom
                    padX = bodyX - PadSize - 2;
                    padY = bodyY + offset;
                    labelX = padX - LabelWidth - 4;
                    labelY = padY + (PadSize - LabelHeight) / 2;
                    break;
                case 1: // bottom, left to right
                    padX = bodyX + offset;
                    padY = bodyY + bodySide + 2;
                    labelX = padX - LabelWidth / 2 + PadSize / 2;
                    labelY = padY + PadSize + 2;
                    break;
                case 2: // right, bottom to top
                    padX = bodyX + bodySide + 2;
                    padY = bodyY + bodySide - offset - PadSize;
                    labelX = padX + PadSize + 4;
                    labelY = padY + (PadSize - LabelHeight) / 2;
                    break;
                default: // top, right to left
                    padX = bodyX + bodySide - offset - PadSize;
                    padY = bodyY - PadSize - 2;
                    labelX = padX - LabelWidth / 2 + PadSize / 2;
                    labelY = padY - LabelHeight - 2;
                    break;
            }

            AddPin(pin, padX, padY, labelX, labelY, LabelWidth);
        }

        _canvas.Width = totalWidth * _zoom;
        _canvas.Height = totalHeight * _zoom;
        _canvas.RenderTransform = new ScaleTransform(_zoom, _zoom);
    }

    private void BuildTwoSide(List<Stm32OfficialPin> pins)
    {
        var ordered = pins
            .Select(p => (Pin: p, Number: int.TryParse(p.Position.Trim(), out var n) ? n : int.MaxValue))
            .OrderBy(x => x.Number)
            .Select(x => x.Pin)
            .ToList();

        int count = ordered.Count;
        int perSide = (int)Math.Ceiling(count / 2.0);
        double bodyWidth = perSide * (PadSize + PadGap) + PadGap;
        double bodyHeight = 90;
        double totalWidth = bodyWidth + 2 * (BodyMargin + LabelWidth);
        double totalHeight = bodyHeight + 2 * (BodyMargin + LabelHeight);

        double bodyX = BodyMargin + LabelWidth;
        double bodyY = BodyMargin + LabelHeight;

        var body = new Border
        {
            Width = bodyWidth,
            Height = bodyHeight,
            Background = Ui.Ink,
            BorderBrush = Ui.Muted,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(4)
        };
        Canvas.SetLeft(body, bodyX);
        Canvas.SetTop(body, bodyY);
        _canvas.Children.Add(body);

        var pin1 = new Border
        {
            Width = 8,
            Height = 8,
            Background = Ui.BrandYellow,
            CornerRadius = new CornerRadius(4)
        };
        Canvas.SetLeft(pin1, bodyX + 8);
        Canvas.SetTop(pin1, bodyY + 8);
        _canvas.Children.Add(pin1);

        var title = new TextBlock
        {
            Text = $"{_device.Entry.Package} · {count} 引脚",
            Foreground = Brushes.White,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Center,
            Width = bodyWidth - 16
        };
        Canvas.SetLeft(title, bodyX + 8);
        Canvas.SetTop(title, bodyY + bodyHeight / 2 - 10);
        _canvas.Children.Add(title);

        for (int i = 0; i < count; i++)
        {
            var pin = ordered[i];
            bool bottom = i >= perSide;
            int index = bottom ? i - perSide : i;
            double offset = PadGap + index * (PadSize + PadGap);

            double padX = bodyX + offset;
            double padY = bottom ? bodyY + bodyHeight + 2 : bodyY - PadSize - 2;
            double labelX = padX - LabelWidth / 2 + PadSize / 2;
            double labelY = bottom ? padY + PadSize + 2 : padY - LabelHeight - 2;

            AddPin(pin, padX, padY, labelX, labelY, LabelWidth);
        }

        _canvas.Width = totalWidth * _zoom;
        _canvas.Height = totalHeight * _zoom;
        _canvas.RenderTransform = new ScaleTransform(_zoom, _zoom);
    }

    private void BuildBallGrid(List<Stm32OfficialPin> pins)
    {
        var parsed = new List<(Stm32OfficialPin Pin, string Row, int Column)>();
        foreach (var pin in pins)
        {
            var match = BallRegex.Match(pin.Position.Trim());
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups[2].Value, out var column)) continue;
            parsed.Add((pin, match.Groups[1].Value.ToUpperInvariant(), column));
        }

        if (parsed.Count == 0)
        {
            BuildPadList(pins);
            return;
        }

        var rows = parsed.Select(p => p.Row).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToList();
        var columns = parsed.Select(p => p.Column).Distinct().OrderBy(c => c).ToList();
        int rowCount = rows.Count;
        int columnCount = columns.Count;

        double cell = PadSize + PadGap;
        double gridWidth = columnCount * cell + PadGap;
        double gridHeight = rowCount * cell + PadGap;
        double totalWidth = gridWidth + 2 * (BodyMargin + LabelWidth);
        double totalHeight = gridHeight + 2 * (BodyMargin + LabelHeight);

        double gridX = BodyMargin + LabelWidth;
        double gridY = BodyMargin + LabelHeight;

        var body = new Border
        {
            Width = gridWidth,
            Height = gridHeight,
            Background = Ui.Ink,
            BorderBrush = Ui.Muted,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6)
        };
        Canvas.SetLeft(body, gridX);
        Canvas.SetTop(body, gridY);
        _canvas.Children.Add(body);

        var pin1 = new Border
        {
            Width = 8,
            Height = 8,
            Background = Ui.BrandYellow,
            CornerRadius = new CornerRadius(4)
        };
        Canvas.SetLeft(pin1, gridX + 6);
        Canvas.SetTop(pin1, gridY + 6);
        _canvas.Children.Add(pin1);

        var rowIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int r = 0; r < rowCount; r++) rowIndex[rows[r]] = r;
        var columnIndex = new Dictionary<int, int>();
        for (int c = 0; c < columnCount; c++) columnIndex[columns[c]] = c;

        foreach (var (pin, row, column) in parsed)
        {
            int r = rowIndex[row];
            int c = columnIndex[column];
            double padX = gridX + PadGap + c * cell;
            double padY = gridY + PadGap + r * cell;
            double labelX = padX - LabelWidth / 2 + PadSize / 2;
            double labelY = padY + PadSize + 2;
            AddPin(pin, padX, padY, labelX, labelY, LabelWidth);
        }

        _canvas.Width = totalWidth * _zoom;
        _canvas.Height = totalHeight * _zoom;
        _canvas.RenderTransform = new ScaleTransform(_zoom, _zoom);
    }

    private void BuildPadList(List<Stm32OfficialPin> pins)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(8) };
        panel.Children.Add(new TextBlock
        {
            Text = "未识别的封装类型：以下为官方描述符中的真实焊盘/引脚列表",
            Foreground = Ui.Muted,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 6)
        });

        foreach (var pin in pins)
        {
            panel.Children.Add(MakePinButton(pin, $"{pin.Name} · {pin.Position} · {pin.Type}"));
        }

        _canvas.Children.Add(panel);
        _canvas.Width = 520 * _zoom;
        _canvas.Height = Math.Max(200, panel.Children.Count * 30) * _zoom;
        _canvas.RenderTransform = new ScaleTransform(_zoom, _zoom);
    }

    private void BuildVirtualList(List<Stm32OfficialPin> pins)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(8) };
        panel.Children.Add(new TextBlock
        {
            Text = "虚拟引脚",
            Foreground = Ui.Muted,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });

        foreach (var pin in pins)
        {
            panel.Children.Add(MakePinButton(pin, $"{pin.Name} · {pin.Position}"));
        }

        Canvas.SetLeft(panel, 8);
        Canvas.SetTop(panel, _canvas.Height / Math.Max(_zoom, 0.01) + 12);
        _canvas.Children.Add(panel);
        _canvas.Height += Math.Max(60, panel.Children.Count * 30) * _zoom;
    }

    private void AddPin(Stm32OfficialPin pin, double padX, double padY, double labelX, double labelY, double labelWidth)
    {
        bool isSelected = string.Equals(_selected, pin.Name, StringComparison.OrdinalIgnoreCase);
        bool assigned = _assignments.TryGetValue(pin.Name, out var assignment) && !string.IsNullOrWhiteSpace(assignment);
        bool power = IsPowerOrGround(pin);

        IBrush fill = isSelected
            ? Ui.Accent
            : power
                ? Brush.Parse("#9AA7B2")
                : assigned
                    ? Brush.Parse("#2E9E8F")
                    : Brush.Parse("#DCE4EA");

        IBrush border = isSelected ? Ui.BrandYellow : Ui.Muted;

        var pad = new Button
        {
            Width = PadSize,
            Height = PadSize,
            Padding = new Thickness(0),
            Background = fill,
            BorderBrush = border,
            BorderThickness = new Thickness(isSelected ? 2 : 1),
            CornerRadius = new CornerRadius(3),
            Content = null
        };
        string accessible = $"引脚 {pin.Name}，位置 {pin.Position}" + (assigned ? $"，已分配 {assignment}" : "");
        Avalonia.Automation.AutomationProperties.SetName(pad, accessible);
        ToolTip.SetTip(pad, $"{pin.Name} ({pin.Position}) {pin.Type}" + (assigned ? $" → {assignment}" : ""));
        pad.Click += (_, _) => _select(pin);

        Canvas.SetLeft(pad, padX);
        Canvas.SetTop(pad, padY);
        _canvas.Children.Add(pad);

        string labelText = assigned ? $"{pin.Name} · {assignment}" : pin.Name;
        var label = new TextBlock
        {
            Text = labelText,
            Width = labelWidth,
            Height = LabelHeight,
            FontSize = 10,
            Foreground = isSelected ? Ui.Accent : Ui.Ink,
            FontWeight = isSelected ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(label, $"{pin.Name} ({pin.Position}) {pin.Type}" + (assigned ? $" → {assignment}" : ""));
        Canvas.SetLeft(label, labelX);
        Canvas.SetTop(label, labelY);
        _canvas.Children.Add(label);
    }

    private Button MakePinButton(Stm32OfficialPin pin, string text)
    {
        bool isSelected = string.Equals(_selected, pin.Name, StringComparison.OrdinalIgnoreCase);
        bool assigned = _assignments.TryGetValue(pin.Name, out var assignment) && !string.IsNullOrWhiteSpace(assignment);
        var button = new Button
        {
            Content = text + (assigned ? $" → {assignment}" : ""),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 4),
            FontSize = 12,
            Background = isSelected ? Ui.Accent : assigned ? Brush.Parse("#E3F4F1") : Ui.Panel,
            Foreground = isSelected ? Brushes.White : Ui.Ink,
            BorderBrush = Ui.Edge,
            BorderThickness = new Thickness(1)
        };
        Avalonia.Automation.AutomationProperties.SetName(button, $"引脚 {pin.Name}，位置 {pin.Position}");
        button.Click += (_, _) => _select(pin);
        return button;
    }

    private static bool IsPowerOrGround(Stm32OfficialPin pin)
    {
        if (pin.Type.Contains("POWER", StringComparison.OrdinalIgnoreCase)) return true;
        if (pin.Type.Contains("GROUND", StringComparison.OrdinalIgnoreCase)) return true;
        if (pin.Name.StartsWith("VDD", StringComparison.OrdinalIgnoreCase)) return true;
        if (pin.Name.StartsWith("VSS", StringComparison.OrdinalIgnoreCase)) return true;
        if (pin.Name.StartsWith("VDDA", StringComparison.OrdinalIgnoreCase)) return true;
        if (pin.Name.StartsWith("VSSA", StringComparison.OrdinalIgnoreCase)) return true;
        if (pin.Name.StartsWith("VBAT", StringComparison.OrdinalIgnoreCase)) return true;
        if (pin.Name.StartsWith("VREF", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// <summary>
/// Clock tree view built from the official clock graph. Nodes are arranged in dependency columns,
/// edges are drawn only for exact named sources, and values come from the current ioc snapshot.
/// </summary>
