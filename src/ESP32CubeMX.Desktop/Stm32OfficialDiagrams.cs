using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
    private IReadOnlyDictionary<string, string> _assignments;
    private readonly Action<Stm32OfficialPin> _select;
    private Stm32OfficialPin? _selectedPin;
    private readonly Stm32PackageCamera _camera;
    private readonly Action<Stm32OfficialPin, Control>? _context;
    private readonly Canvas _viewport;
    private readonly MatrixTransform _transform = new();
    private readonly PackagePointerGesture _gesture = new();
    private readonly Cursor _hand = new(StandardCursorType.Hand);
    private Size _physicalSize;
    private IPointer? _pointer;
    private Control? _pressedAnchor;
    private readonly Canvas _canvas;
    private readonly TextBlock _zoomLabel;

    public Stm32OfficialPackageView(
        Stm32OfficialDevice device,
        IReadOnlyDictionary<string, string> assignments,
        string? selected,
        Action<Stm32OfficialPin> select,
        Stm32PackageCamera? camera = null,
        Action<Stm32OfficialPin, Control>? context = null,
        string? selectedPosition = null)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _assignments = assignments ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _select = select ?? throw new ArgumentNullException(nameof(select));
        IndexPhysicalPositions();
        SetSelection(selected, selectedPosition);

        _camera = camera ?? new Stm32PackageCamera();
        _camera.UseDevice(device.Entry.Id);
        _context = context;
        _viewport = new Canvas { Background = Ui.Subtle, ClipToBounds = true, MinHeight = 220 };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_viewport, "stm32-pin-viewport");
        _canvas = new Canvas
        {
            Background = Brushes.Transparent,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute),
            RenderTransform = _transform
        };
        _viewport.Children.Add(_canvas);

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
        toolbar.Children.Add(MakeZoomButton("缩小", "缩小封装视图", () => ZoomAt(_camera.Zoom / 1.2, Center)));
        toolbar.Children.Add(MakeZoomButton("放大", "放大封装视图", () => ZoomAt(_camera.Zoom * 1.2, Center)));
        toolbar.Children.Add(MakeZoomButton("适应", "缩放并居中显示整个芯片", () => { _camera.Reset(); PlaceDrawing(); }));
        toolbar.Children.Add(_zoomLabel);
        toolbar.Children.Add(new TextBlock { Text = "左/右键拖动 · 滚轮缩放", FontSize = 11, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });

        var root = new DockPanel { Margin = new Thickness(0) };
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(_viewport);
        Content = root;
        PrepareInput();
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

    public double ZoomFactor => _camera.Zoom;
    public Vector PanOffset => _camera.Pan;
    public void UpdatePins(IReadOnlyDictionary<string, string> assignments, string? selected, string? selectedPosition = null)
    {
        _assignments = assignments;
        SetSelection(selected, selectedPosition);
        Rebuild();
    }

    private Point Center => new(_viewport.Bounds.Width / 2, _viewport.Bounds.Height / 2);
    private void ZoomAt(double zoom, Point anchor)
    {
        _camera.ZoomAt(zoom, anchor, _viewport.Bounds.Size);
        PlaceDrawing();
    }

    private void PlaceDrawing()
    {
        _zoomLabel.Text = $"{Math.Round(_camera.Zoom * 100)}%";
        if (_viewport.Bounds.Width <= 0 || _viewport.Bounds.Height <= 0 || _physicalSize.Width <= 0) return;
        var (scale, origin) = _camera.Placement(_viewport.Bounds.Size, _physicalSize);
        _transform.Matrix = new Matrix(scale, 0, 0, scale, origin.X, origin.Y);
    }

    private void PrepareInput()
    {
        _viewport.AddHandler(PointerPressedEvent, ViewportPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _viewport.AddHandler(PointerMovedEvent, ViewportMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _viewport.AddHandler(PointerReleasedEvent, ViewportReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _viewport.AddHandler(PointerWheelChangedEvent, ViewportWheel, RoutingStrategies.Tunnel, handledEventsToo: true);
        _viewport.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _pointer && e.Pointer.Captured != _viewport) FinishPointer();
        };
        _viewport.SizeChanged += (_, _) => PlaceDrawing();
    }

    private void ViewportPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse) return; // preserve native touch/pen button activation
        var properties = e.GetCurrentPoint(_viewport).Properties;
        var mouseButton = properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => MouseButton.Left,
            PointerUpdateKind.RightButtonPressed => MouseButton.Right,
            _ => MouseButton.None
        };
        if (mouseButton == MouseButton.None) return;
        if (_pointer != null) { e.Handled = true; return; }
        if (!_gesture.Begin(e.GetPosition(_viewport), mouseButton)) return;
        _pressedAnchor = null;
        for (Visual? visual = e.Source as Visual; visual != null && visual != _viewport; visual = visual.GetVisualParent())
        {
            if (visual is Control { Tag: Stm32OfficialPin } anchor) { _pressedAnchor = anchor; break; }
        }
        _pointer = e.Pointer;
        _pointer.Capture(_viewport);
        e.Handled = true;
    }

    private void MoveCamera(Point here)
    {
        var delta = _gesture.Move(here);
        if (!_gesture.Dragging) return;
        _camera.PanBy(delta);
        _viewport.Cursor = _hand;
        PlaceDrawing();
    }

    private void ViewportMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _pointer) return;
        MoveCamera(e.GetPosition(_viewport));
        e.Handled = true;
    }

    private void ViewportReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _pointer) return;
        e.Handled = true;
        if (e.InitialPressMouseButton != _gesture.Button) return;
        MoveCamera(e.GetPosition(_viewport)); // handle release without a final move event
        var button = _gesture.Button;
        var hit = _gesture.Dragging ? null : _pressedAnchor;
        if (hit != null && (hit.GetVisualRoot() == null || !new Rect(hit.Bounds.Size).Contains(e.GetPosition(hit)))) hit = null;
        FinishPointer();
        if (e.Pointer.Captured == _viewport) e.Pointer.Capture(null);
        if (hit is not { Tag: Stm32OfficialPin pin }) return;
        if (button == MouseButton.Left) { if (hit is Button b) b.Focus(); _select(pin); }
        else if (button == MouseButton.Right) _context?.Invoke(pin, hit);
    }

    private void ViewportWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0) return;
        ZoomAt(_camera.Zoom * Stm32PackageCamera.WheelFactor(e.Delta.Y), e.GetPosition(_viewport));
        e.Handled = true;
    }

    private void FinishPointer()
    {
        _pointer = null;
        _pressedAnchor = null;
        _gesture.Clear();
        _viewport.Cursor = null;
    }

    // A position identifies a pad; an I/O name does not. Some packages multiplex several
    // official I/O identities onto one numbered lead or ball, while VDD/VSS occur at many pads.
    private readonly List<List<Stm32OfficialPin>> _physicalGroups = [];
    private readonly Dictionary<string, List<Stm32OfficialPin>> _byPosition = new(StringComparer.Ordinal);
    private readonly HashSet<string> _repeatedNames = new(StringComparer.OrdinalIgnoreCase);

    private static string? PositionKey(string? position)
    {
        string text = (position ?? "").Trim().ToUpperInvariant();
        if (text is "" or "?" or "-" or "N/A") return null; // unknown positions are independent records
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
            return n.ToString(CultureInfo.InvariantCulture);
        var ball = BallRegex.Match(text);
        return ball.Success && int.TryParse(ball.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out n)
            ? ball.Groups[1].Value + n.ToString(CultureInfo.InvariantCulture)
            : text;
    }

    internal static bool SamePhysicalPosition(string? left, string? right) =>
        PositionKey(left) is string key && string.Equals(key, PositionKey(right), StringComparison.Ordinal);

    private void IndexPhysicalPositions()
    {
        foreach (var pin in _device.Pins.Where(p => !p.IsVirtual))
        {
            var key = PositionKey(pin.Position);
            if (key is not null && _byPosition.TryGetValue(key, out var group))
            {
                group.Add(pin);
                continue;
            }
            var singleton = new List<Stm32OfficialPin> { pin };
            _physicalGroups.Add(singleton);
            if (key is not null) _byPosition.Add(key, singleton);
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in _physicalGroups)
            foreach (var name in group.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!seen.Add(name)) _repeatedNames.Add(name);
    }

    private void SetSelection(string? name, string? position)
    {
        var sameName = _device.Pins.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        _selectedPin = sameName.FirstOrDefault(p => SamePhysicalPosition(p.Position, position)) ?? sameName.FirstOrDefault();
    }

    private Stm32OfficialPin Representative(List<Stm32OfficialPin> aliases) =>
        aliases.FirstOrDefault(p => ReferenceEquals(_selectedPin, p))
        ?? aliases.FirstOrDefault(p => _assignments.TryGetValue(p.Name, out var value) && !string.IsNullOrWhiteSpace(value))
        ?? aliases[0];

    private string PinTip(Stm32OfficialPin pin, string? assignment)
    {
        string tip = $"{pin.Name} ({pin.Position}) {pin.Type}" + (!string.IsNullOrWhiteSpace(assignment) ? $" → {assignment}" : "");
        if (PositionKey(pin.Position) is string k && _byPosition.TryGetValue(k, out var group) && group.Count > 1)
            tip += "\n同一物理焊盘的官方名称：" + string.Join(" / ", group.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase));
        return tip;
    }

    private void RegisterPin(Control control, Stm32OfficialPin pin)
    {
        control.Tag = pin;
        Avalonia.Automation.AutomationProperties.SetAutomationId(control, "stm32-pin-" + pin.Name
            + (_repeatedNames.Contains(pin.Name) ? "-" + (PositionKey(pin.Position) ?? pin.Position) : ""));
    }

    private void Rebuild()
    {
        _canvas.Children.Clear();

        var physical = _physicalGroups.Select(Representative).ToList();
        var virtualPins = _device.Pins.Where(p => p.IsVirtual).ToList();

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

        _physicalSize = new Size(_canvas.Width, _canvas.Height);
        // Preserve physical EP/other named pads with no perimeter ordinal or ball coordinate.
        var supplemental = isBallPackage ? physical.Except(balls).ToList()
            : isTwoSide || isNumberedPackage ? physical.Except(numbered).ToList() : [];
        if (supplemental.Count > 0) AppendPinList(supplemental, "其他官方焊盘");
        if (virtualPins.Count > 0) AppendPinList(virtualPins, "虚拟引脚");
        PlaceDrawing();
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
        double labelBand = LabelWidth + PadSize + 12;
        double totalWidth = bodySide + 2 * (BodyMargin + LabelWidth);
        double totalHeight = bodySide + 2 * labelBand;

        double bodyX = BodyMargin + LabelWidth;
        double bodyY = labelBand;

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
            double labelRotation = 0;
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
                    labelX = padX + PadSize / 2 - LabelWidth / 2;
                    labelY = padY + PadSize + 6 + LabelWidth / 2 - LabelHeight / 2;
                    labelRotation = -90;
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
                    labelX = padX + PadSize / 2 - LabelWidth / 2;
                    labelY = padY - 6 - LabelWidth / 2 - LabelHeight / 2;
                    labelRotation = 90;
                    break;
            }

            AddPin(pin, padX, padY, labelX, labelY, LabelWidth, labelRotation);
        }

        _canvas.Width = totalWidth;
        _canvas.Height = totalHeight;
    }

    private void BuildTwoSide(List<Stm32OfficialPin> pins)
    {
        var ordered = pins
            .Select(p => (Pin: p, Number: int.TryParse(p.Position.Trim(), out var n) ? n : int.MaxValue))
            .OrderBy(x => x.Number)
            .Select(x => x.Pin)
            .ToList();

        int count = ordered.Count;
        // Only apply the conventional two-edge geometry to complete 1..N lead sets.
        // A gap, odd count or numbered exposed pad is not evidence of its physical location.
        if (count == 0 || count % 2 != 0 || ordered.Where((pin, i) =>
                !int.TryParse(pin.Position.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n != i + 1).Any())
        {
            BuildPadList(ordered);
            return;
        }

        int perSide = count / 2;
        double bodyWidth = 136;
        double bodyHeight = perSide * (PadSize + PadGap) + PadGap;
        double totalWidth = bodyWidth + 2 * (BodyMargin + LabelWidth);
        double totalHeight = bodyHeight + 2 * BodyMargin;

        double bodyX = BodyMargin + LabelWidth;
        double bodyY = BodyMargin;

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
            // Top view (ST DS12992, figures 3 and 5): pin 1 at upper left;
            // left edge counts down, right edge counts up. Opposite leads sum to N + 1.
            bool right = i >= perSide;
            int row = right ? count - 1 - i : i;
            double padX = right ? bodyX + bodyWidth + 2 : bodyX - PadSize - 2;
            double padY = bodyY + PadGap + row * (PadSize + PadGap);
            double labelX = right ? padX + PadSize + 4 : padX - LabelWidth - 4;
            double labelY = padY + (PadSize - LabelHeight) / 2;
            AddPin(pin, padX, padY, labelX, labelY, LabelWidth);
        }

        _canvas.Width = totalWidth;
        _canvas.Height = totalHeight;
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

        var rows = parsed.Select(p => p.Row).Distinct().OrderBy(r => r.Length).ThenBy(r => r, StringComparer.Ordinal).ToList();
        var columns = parsed.Select(p => p.Column).Distinct().OrderBy(c => c).ToList();
        var rowIndex = rows.Select((row, i) => (row, i)).ToDictionary(x => x.row, x => x.i, StringComparer.Ordinal);
        var columnIndex = columns.Select((column, i) => (column, i)).ToDictionary(x => x.column, x => x.i);

        static string ShortName(string name)
        {
            int cut = name.IndexOfAny(['-', '(', ' ']);
            if (cut > 0) name = name[..cut];
            if (name.Length > 7)
            {
                int underscore = name.IndexOf('_');
                if (underscore > 0) name = name[..underscore];
            }
            return name;
        }

        int maxName = parsed.Max(p => ShortName(p.Pin.Name).Length);
        const double cellWidth = 42;
        const double cellHeight = 42;
        const double cellGap = 6;
        double strideX = cellWidth + cellGap;
        double strideY = cellHeight + cellGap;
        const double leftHeader = 30;
        const double topHeader = 20;
        const double margin = 12;
        double gridX = leftHeader + margin;
        double gridY = topHeader + margin;
        double gridWidth = columns.Count * strideX - cellGap;
        double gridHeight = rows.Count * strideY - cellGap;

        var body = new Border
        {
            Width = gridWidth + 16,
            Height = gridHeight + 16,
            Background = Ui.Ink,
            BorderBrush = Ui.Muted,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6)
        };
        Canvas.SetLeft(body, gridX - 8);
        Canvas.SetTop(body, gridY - 8);
        _canvas.Children.Add(body);

        // BGA/WLCSP ball labels are displayed inside their own cells.  The
        // previous implementation put a 168px label under every 20px ball,
        // causing labels to overlap over the whole package.
        for (int c = 0; c < columns.Count; c++)
        {
            var label = new TextBlock { Text = columns[c].ToString(), FontSize = 10, Foreground = Ui.Muted, Width = cellWidth, TextAlignment = TextAlignment.Center };
            Canvas.SetLeft(label, gridX + c * strideX);
            Canvas.SetTop(label, 2);
            _canvas.Children.Add(label);
        }
        for (int r = 0; r < rows.Count; r++)
        {
            var label = new TextBlock { Text = rows[r], FontSize = 10, Foreground = Ui.Muted, Width = leftHeader - 4, TextAlignment = TextAlignment.Right };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, gridY + r * strideY + 6);
            _canvas.Children.Add(label);
        }

        foreach (var (pin, row, column) in parsed)
        {
            int r = rowIndex[row];
            int c = columnIndex[column];
            bool selected = ReferenceEquals(_selectedPin, pin);
            bool assigned = _assignments.TryGetValue(pin.Name, out var assignment) && !string.IsNullOrWhiteSpace(assignment);
            bool power = IsPowerOrGround(pin);
            IBrush fill = selected ? Ui.Accent : power ? Brush.Parse("#9AA7B2") : assigned ? Brush.Parse("#2E9E8F") : Brush.Parse("#DCE4EA");
            IBrush ink = selected || assigned ? Brushes.White : Ui.Ink;
            var button = new Button
            {
                Width = cellWidth, Height = cellHeight, Padding = new Thickness(0), CornerRadius = new CornerRadius(21),
                Background = fill, BorderBrush = selected ? Ui.BrandYellow : Ui.Muted,
                BorderThickness = new Thickness(selected ? 2 : 1),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Content = new TextBlock { Text = ShortName(pin.Name), FontSize = maxName > 5 ? 7.8 : maxName > 4 ? 9 : 10.2, Foreground = ink, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            string accessible = $"引脚 {pin.Name}，位置 {pin.Position}" + (assigned ? $"，已分配 {assignment}" : "");
            Avalonia.Automation.AutomationProperties.SetName(button, accessible);
            ToolTip.SetTip(button, PinTip(pin, assignment));
            RegisterPin(button, pin);
            button.Click += (_, _) => _select(pin);
            Canvas.SetLeft(button, gridX + c * strideX);
            Canvas.SetTop(button, gridY + r * strideY);
            _canvas.Children.Add(button);
        }

        _canvas.Width = (gridX + gridWidth + margin + 8);
        _canvas.Height = (gridY + gridHeight + margin + 8);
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
        _canvas.Width = 520;
        _canvas.Height = Math.Max(200, panel.Children.Count * 30);
    }

    private void AppendPinList(List<Stm32OfficialPin> pins, string title)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(8) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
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
        Canvas.SetTop(panel, _canvas.Height + 12);
        _canvas.Children.Add(panel);
        _canvas.Height += Math.Max(60, panel.Children.Count * 30);
    }

    private void AddPin(Stm32OfficialPin pin, double padX, double padY, double labelX, double labelY, double labelWidth, double labelRotation = 0)
    {
        bool isSelected = ReferenceEquals(_selectedPin, pin);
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
        ToolTip.SetTip(pad, PinTip(pin, assignment));
        RegisterPin(pad, pin);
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
        label.Tag = pin; // label and pad point at the same pin; only the pad owns its automation ID
        if (labelRotation != 0)
        {
            label.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
            label.RenderTransform = new RotateTransform(labelRotation);
        }
        ToolTip.SetTip(label, PinTip(pin, assignment));
        Canvas.SetLeft(label, labelX);
        Canvas.SetTop(label, labelY);
        _canvas.Children.Add(label);
    }

    private Button MakePinButton(Stm32OfficialPin pin, string text)
    {
        bool isSelected = ReferenceEquals(_selectedPin, pin);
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
        RegisterPin(button, pin);
        ToolTip.SetTip(button, PinTip(pin, assignment));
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
