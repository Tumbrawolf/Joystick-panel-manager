using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.TouchPanels;

namespace ClaudFlight.App;

/// <summary>Draws a touch panel layout and works it: touching (or clicking) a button holds it,
/// a toggle flips, a slider follows the finger. Each finger is tracked on its own, so several
/// buttons and sliders can be worked at once. Used by the panel's own window and by the Touch
/// Panels tab's preview, which can also be put in edit mode: widgets are then picked, dragged
/// to another cell and resized by their corner instead of pressed.</summary>
internal sealed class TouchPanelView : Border
{
    private const int MouseContact = -1;

    private readonly LinesGrid _grid = new() { Background = Brushes.Transparent };
    private readonly Dictionary<int, TouchWidgetElement> _contacts = [];
    private TouchPanelLayout _layout = new();
    private TouchPanelDevice? _device;
    private bool _editMode;
    private TouchWidget? _selected;

    // Edit mode: the drag in progress (moving, or resizing by the corner handle).
    private TouchWidgetElement? _dragging;
    private bool _resizing;
    private Point _dragStart;
    private (int Column, int Row, int ColumnSpan, int RowSpan) _dragFrom;

    public TouchPanelView()
    {
        Child = _grid;
        SnapsToDevicePixels = true;
        Focusable = false;

        Loaded += (_, _) => { if (_device is not null) _device.StateChanged += Device_StateChanged; RefreshState(); };
        Unloaded += (_, _) => { ReleaseContacts(); if (_device is not null) _device.StateChanged -= Device_StateChanged; };
    }

    /// <summary>A widget was picked in edit mode (null = none).</summary>
    public event Action<TouchWidget?>? SelectionChanged;

    /// <summary>A widget was moved or resized in edit mode (the layout is already changed).</summary>
    public event Action? LayoutEdited;

    /// <summary>An empty cell was double-clicked in edit mode: column, row.</summary>
    public event Action<int, int>? EmptyCellDoubleClicked;

    public TouchPanelLayout Layout => _layout;

    public TouchWidget? Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            foreach (var element in Elements) element.IsSelected = _editMode && element.Widget == value;
        }
    }

    /// <summary>True: clicks pick, move and resize widgets instead of pressing them.</summary>
    public bool EditMode
    {
        get => _editMode;
        set
        {
            if (_editMode == value) return;
            ReleaseContacts();
            _editMode = value;
            _grid.ShowLines = value;
            Selected = _selected;
        }
    }

    private IEnumerable<TouchWidgetElement> Elements => _grid.Children.OfType<TouchWidgetElement>();

    /// <summary>Shows a layout (again, after it's been changed), worked through device - or just
    /// drawn, if device is null.</summary>
    public void Show(TouchPanelLayout layout, TouchPanelDevice? device)
    {
        ReleaseContacts();
        if (!ReferenceEquals(device, _device) && IsLoaded)
        {
            if (_device is not null) _device.StateChanged -= Device_StateChanged;
            if (device is not null) device.StateChanged += Device_StateChanged;
        }
        _layout = layout;
        _device = device;

        Background = Brush(layout.Background);
        Padding = new Thickness(layout.Gap / 2);
        _grid.LineBrush = IsLight(ParseColor(layout.Background)) ? new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)) : new SolidColorBrush(Color.FromArgb(60, 255, 255, 255));
        _grid.Children.Clear();
        _grid.ColumnDefinitions.Clear();
        _grid.RowDefinitions.Clear();
        for (var i = 0; i < layout.Columns; i++) _grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < layout.Rows; i++) _grid.RowDefinitions.Add(new RowDefinition());

        foreach (var widget in layout.Widgets)
        {
            var element = new TouchWidgetElement(widget) { Margin = new Thickness(layout.Gap / 2) };
            Place(element);
            _grid.Children.Add(element);
        }
        if (_selected is not null && !layout.Widgets.Contains(_selected)) _selected = null;
        Selected = _selected;
        _grid.InvalidateVisual();
        RefreshState();
    }

    private static void Place(TouchWidgetElement element)
    {
        var w = element.Widget;
        Grid.SetColumn(element, w.Column);
        Grid.SetRow(element, w.Row);
        Grid.SetColumnSpan(element, w.ColumnSpan);
        Grid.SetRowSpan(element, w.RowSpan);
    }

    private void Device_StateChanged()
    {
        if (Dispatcher.CheckAccess()) RefreshState();
        else Dispatcher.BeginInvoke(RefreshState);
    }

    private void RefreshState()
    {
        foreach (var element in Elements) element.ShowState(_device);
    }

    // ---- Touch ----

    // Touches don't come through WPF (its touch support is switched off for the whole app, see the
    // project file): the panel's window reads them from Windows itself (TouchPanelWindow) and
    // hands them over here, by screen pixel. That way Windows never turns them into mouse clicks,
    // which would move the pointer and could take focus from the game.

    /// <summary>A finger (or pen) touched down at this point on the screen.</summary>
    public void PointerDown(uint pointerId, Point screen)
    {
        if (_editMode || PresentationSource.FromVisual(this) is null) return;
        var key = PointerKey(pointerId);
        EndContact(key);
        if (InputHitTest(PointFromScreen(screen)) is not DependencyObject hit) return;
        if (Hit(hit) is not { } element || element.Widget.InputKind is null) return;
        _contacts[key] = element;
        Down(element, element.PointFromScreen(screen));
    }

    /// <summary>A finger that's down moved.</summary>
    public void PointerMove(uint pointerId, Point screen)
    {
        if (PresentationSource.FromVisual(this) is null) return;
        if (_contacts.TryGetValue(PointerKey(pointerId), out var element)) Move(element, element.PointFromScreen(screen));
    }

    /// <summary>A finger was lifted (or Windows took the contact away).</summary>
    public void PointerUp(uint pointerId) => EndContact(PointerKey(pointerId));

    /// <summary>Contact keys for touches, apart from the mouse's (-1).</summary>
    private static int PointerKey(uint pointerId) => (int)(pointerId & 0x7FFF_FFFF);

    // ---- Mouse (and the preview on the Touch Panels tab) ----

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true;
        var element = Hit(e.OriginalSource);

        if (_editMode)
        {
            StartEditDrag(element, e);
            return;
        }

        if (element?.Widget.InputKind is null || !CaptureMouse()) return;
        _contacts[MouseContact] = element;
        Down(element, e.GetPosition(element));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_editMode)
        {
            ContinueEditDrag(e.GetPosition(_grid));
            return;
        }
        if (_contacts.TryGetValue(MouseContact, out var element)) Move(element, e.GetPosition(element));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture(); // ends the contact or drag via OnLostMouseCapture
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndContact(MouseContact);
        EndEditDrag();
    }

    // ---- Working the widgets ----

    private void Down(TouchWidgetElement element, Point at)
    {
        if (_device is null) return;
        var widget = element.Widget;
        switch (widget.Kind)
        {
            case TouchWidgetKind.Button: _device.Press(widget.Input); break;
            case TouchWidgetKind.Toggle: _device.Toggle(widget.Input); break;
            case TouchWidgetKind.Slider: _device.SetAxis((AxisType)widget.Input, element.SliderValueAt(at)); break;
        }
    }

    private void Move(TouchWidgetElement element, Point at)
    {
        if (_device is not null && element.Widget.Kind == TouchWidgetKind.Slider)
        {
            _device.SetAxis((AxisType)element.Widget.Input, element.SliderValueAt(at));
        }
    }

    private void EndContact(int id)
    {
        if (!_contacts.Remove(id, out var element) || _device is null) return;
        var widget = element.Widget;
        if (widget.Kind == TouchWidgetKind.Button) _device.Release(widget.Input);
        else if (widget.Kind == TouchWidgetKind.Slider && widget.Return != SliderReturn.Stay && !_contacts.ContainsValue(element))
        {
            _device.SetAxis((AxisType)widget.Input, TouchPanelDevice.RestValue(widget.Return));
        }
    }

    /// <summary>Lets go of everything this view is holding (before the layout is redrawn, or the view goes away).</summary>
    private void ReleaseContacts()
    {
        foreach (var id in _contacts.Keys.ToList()) EndContact(id);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private TouchWidgetElement? Hit(object source)
    {
        for (var node = source as DependencyObject; node is not null && node != this; node = VisualTreeHelper.GetParent(node))
        {
            if (node is TouchWidgetElement element) return element;
        }
        return null;
    }

    // ---- Edit mode ----

    private void StartEditDrag(TouchWidgetElement? element, MouseButtonEventArgs e)
    {
        if (element is null)
        {
            Selected = null;
            SelectionChanged?.Invoke(null);
            if (e.ClickCount == 2 && CellAt(e.GetPosition(_grid)) is { } cell) EmptyCellDoubleClicked?.Invoke(cell.Column, cell.Row);
            return;
        }

        var widget = element.Widget;
        if (Selected != widget)
        {
            Selected = widget;
            SelectionChanged?.Invoke(widget);
        }
        if (!CaptureMouse()) return;
        _dragging = element;
        _resizing = element.IsOnResizeHandle(e.GetPosition(element));
        _dragStart = e.GetPosition(_grid);
        _dragFrom = (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan);
    }

    private void ContinueEditDrag(Point at)
    {
        if (_dragging is null || _grid.ActualWidth <= 0 || _grid.ActualHeight <= 0) return;
        var cellWidth = _grid.ActualWidth / _layout.Columns;
        var cellHeight = _grid.ActualHeight / _layout.Rows;
        var dx = (int)Math.Round((at.X - _dragStart.X) / cellWidth);
        var dy = (int)Math.Round((at.Y - _dragStart.Y) / cellHeight);

        var (column, row, columnSpan, rowSpan) = _dragFrom;
        if (_resizing)
        {
            columnSpan = Math.Clamp(columnSpan + dx, 1, _layout.Columns - column);
            rowSpan = Math.Clamp(rowSpan + dy, 1, _layout.Rows - row);
        }
        else
        {
            column = Math.Clamp(column + dx, 0, _layout.Columns - columnSpan);
            row = Math.Clamp(row + dy, 0, _layout.Rows - rowSpan);
        }

        var widget = _dragging.Widget;
        if ((column, row, columnSpan, rowSpan) == (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan)) return;
        if (!_layout.IsFree(column, row, columnSpan, rowSpan, widget)) return;
        (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan) = (column, row, columnSpan, rowSpan);
        Place(_dragging);
    }

    private void EndEditDrag()
    {
        if (_dragging is null) return;
        var widget = _dragging.Widget;
        var moved = _dragFrom != (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan);
        _dragging = null;
        if (moved) LayoutEdited?.Invoke();
    }

    private (int Column, int Row)? CellAt(Point at)
    {
        if (_grid.ActualWidth <= 0 || _grid.ActualHeight <= 0) return null;
        var column = (int)(at.X / (_grid.ActualWidth / _layout.Columns));
        var row = (int)(at.Y / (_grid.ActualHeight / _layout.Rows));
        if (column < 0 || row < 0 || column >= _layout.Columns || row >= _layout.Rows) return null;
        return (column, row);
    }

    // ---- Colours ----

    internal static Color ParseColor(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return Colors.Gray; }
    }

    internal static SolidColorBrush Brush(string hex) => new(ParseColor(hex));

    internal static bool IsLight(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 150;

    internal static Color Mix(Color a, Color b, double amountOfB) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * amountOfB),
        (byte)(a.G + (b.G - a.G) * amountOfB),
        (byte)(a.B + (b.B - a.B) * amountOfB));

    /// <summary>The panel's cell grid, with the cell lines drawn while editing.</summary>
    private sealed class LinesGrid : Grid
    {
        private bool _showLines;

        public Brush LineBrush { get; set; } = Brushes.Gray;

        public bool ShowLines
        {
            get => _showLines;
            set { _showLines = value; InvalidateVisual(); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!_showLines || ColumnDefinitions.Count == 0 || RowDefinitions.Count == 0) return;
            var pen = new Pen(LineBrush, 1) { DashStyle = DashStyles.Dash };
            var cellWidth = ActualWidth / ColumnDefinitions.Count;
            var cellHeight = ActualHeight / RowDefinitions.Count;
            for (var i = 0; i <= ColumnDefinitions.Count; i++) dc.DrawLine(pen, new Point(i * cellWidth, 0), new Point(i * cellWidth, ActualHeight));
            for (var i = 0; i <= RowDefinitions.Count; i++) dc.DrawLine(pen, new Point(0, i * cellHeight), new Point(ActualWidth, i * cellHeight));
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            InvalidateVisual();
        }
    }
}

/// <summary>One widget on a touch panel: draws itself for its kind and state.</summary>
internal sealed class TouchWidgetElement : Border
{
    private const double HandleSize = 18;

    private readonly Grid _root = new();
    private readonly TextBlock _text = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4) };
    private readonly TextBlock _valueText = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.75 };
    private readonly Border _fill = new();
    private readonly Border _lamp = new() { Height = 6, Margin = new Thickness(10, 6, 10, 0), VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(3) };
    private readonly Rectangle _selection = new() { Stroke = Brushes.Gold, StrokeThickness = 3, StrokeDashArray = [2, 1], IsHitTestVisible = false, Visibility = Visibility.Collapsed, RadiusX = 8, RadiusY = 8 };
    private readonly Border _handle = new() { Width = HandleSize, Height = HandleSize, Background = Brushes.Gold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Cursor = Cursors.SizeNWSE, Visibility = Visibility.Collapsed };
    private readonly Color _color;
    private readonly Color _textColor;
    private double _value = -1;
    private bool _pressed;

    public TouchWidgetElement(TouchWidget widget)
    {
        Widget = widget;
        _color = TouchPanelView.ParseColor(widget.Color);
        _textColor = TouchPanelView.IsLight(_color) ? Colors.Black : Colors.White;
        _text.Text = widget.Label;
        CornerRadius = new CornerRadius(8);
        ClipToBounds = false;

        switch (widget.Kind)
        {
            case TouchWidgetKind.Label:
                Background = Brushes.Transparent;
                _text.Foreground = new SolidColorBrush(_color);
                _text.FontWeight = FontWeights.SemiBold;
                _root.Children.Add(_text);
                break;

            case TouchWidgetKind.Slider:
                BorderThickness = new Thickness(2);
                BorderBrush = new SolidColorBrush(_color);
                Background = new SolidColorBrush(TouchPanelView.Mix(Colors.Black, _color, 0.18));
                _fill.Background = new SolidColorBrush(_color);
                _fill.CornerRadius = new CornerRadius(5);
                _fill.HorizontalAlignment = widget.Vertical ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
                _fill.VerticalAlignment = widget.Vertical ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
                _fill.BorderBrush = Brushes.White;
                _fill.BorderThickness = widget.Vertical ? new Thickness(0, 4, 0, 0) : new Thickness(0, 0, 4, 0);
                _root.Children.Add(_fill);
                var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                _text.Foreground = Brushes.White;
                _valueText.Foreground = Brushes.White;
                _text.Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 4, Opacity = 0.9 };
                _valueText.Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 4, Opacity = 0.9 };
                labels.Children.Add(_text);
                labels.Children.Add(_valueText);
                _root.Children.Add(labels);
                break;

            default:
                BorderThickness = new Thickness(2);
                BorderBrush = new SolidColorBrush(_color);
                _text.FontWeight = FontWeights.SemiBold;
                if (widget.Kind == TouchWidgetKind.Toggle) _root.Children.Add(_lamp);
                _root.Children.Add(_text);
                break;
        }

        _root.Children.Add(_selection);
        _root.Children.Add(_handle);
        Child = _root;
        ShowState(null);
    }

    public TouchWidget Widget { get; }

    public bool IsSelected
    {
        set
        {
            _selection.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            _handle.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public bool IsOnResizeHandle(Point at) =>
        _handle.Visibility == Visibility.Visible && at.X >= ActualWidth - HandleSize - 4 && at.Y >= ActualHeight - HandleSize - 4;

    /// <summary>The slider value (-1..1) for a touch at this point on it.</summary>
    public double SliderValueAt(Point at)
    {
        var fraction = Widget.Vertical
            ? 1 - at.Y / Math.Max(1, ActualHeight)
            : at.X / Math.Max(1, ActualWidth);
        return Math.Clamp(fraction, 0, 1) * 2 - 1;
    }

    /// <summary>Draws the widget as the device has it: pressed or not, toggled on or off, where a slider is.</summary>
    public void ShowState(TouchPanelDevice? device)
    {
        switch (Widget.Kind)
        {
            case TouchWidgetKind.Slider:
                _value = device?.GetAxis((AxisType)Widget.Input) ?? TouchPanelDevice.RestValue(Widget.Return);
                _valueText.Text = $"{(_value + 1) * 50:0}%";
                SizeFill();
                break;

            case TouchWidgetKind.Button or TouchWidgetKind.Toggle:
                _pressed = device?.IsPressed(Widget.Input) ?? false;
                var on = Widget.Kind == TouchWidgetKind.Toggle ? device?.IsToggledOn(Widget.Input) ?? false : _pressed;
                Background = new SolidColorBrush(on ? _color : TouchPanelView.Mix(Colors.Black, _color, _pressed ? 0.55 : 0.28));
                _text.Foreground = new SolidColorBrush(on ? _textColor : Colors.White);
                _lamp.Background = new SolidColorBrush(on ? Color.FromRgb(0x7C, 0xFC, 0x4C) : Color.FromArgb(90, 0, 0, 0));
                RenderTransformOrigin = new Point(0.5, 0.5);
                RenderTransform = _pressed ? new ScaleTransform(0.96, 0.96) : null;
                break;
        }
    }

    private void SizeFill()
    {
        var fraction = (_value + 1) / 2;
        if (Widget.Vertical)
        {
            _fill.Width = double.NaN;
            _fill.Height = Math.Max(0, (ActualHeight - 4) * fraction);
        }
        else
        {
            _fill.Height = double.NaN;
            _fill.Width = Math.Max(0, (ActualWidth - 4) * fraction);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        var size = Math.Min(ActualHeight * 0.28, ActualWidth * 0.2) * Widget.TextScale;
        if (Widget.Kind == TouchWidgetKind.Slider) size = Math.Min(ActualHeight * 0.16, ActualWidth * 0.2) * Widget.TextScale;
        _text.FontSize = Math.Clamp(size, 8, 96);
        _valueText.FontSize = Math.Clamp(size * 0.7, 7, 64);
        if (Widget.Kind == TouchWidgetKind.Slider) SizeFill();
    }
}
