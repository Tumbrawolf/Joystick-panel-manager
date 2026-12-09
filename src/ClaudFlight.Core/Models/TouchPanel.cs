namespace ClaudFlight.Core.Models;

/// <summary>What a touch panel widget is.</summary>
public enum TouchWidgetKind
{
    /// <summary>Held while touched - a momentary button.</summary>
    Button,

    /// <summary>Tap on, tap off: stays pressed (and lit) until tapped again.</summary>
    Toggle,

    /// <summary>A fader driving an axis: where it's touched sets the value.</summary>
    Slider,

    /// <summary>Text only (a heading, a note) - no input.</summary>
    Label,
}

/// <summary>Where a slider goes when it's let go.</summary>
public enum SliderReturn
{
    /// <summary>Stays where it was left (a throttle).</summary>
    Stay,

    /// <summary>Springs back to the middle (a trim wheel, a rudder).</summary>
    Center,

    /// <summary>Springs back to the start (a brake lever).</summary>
    Minimum,
}

/// <summary>A layout of buttons, toggles and sliders shown full screen (or in a window) on a
/// touch screen. Each layout is its own virtual input device to the rest of ClaudFlight - its
/// buttons and sliders show in Live Monitor and are mapped to vJoy like any stick's - with Id as
/// the device's ID. Widgets sit on a grid of Columns x Rows cells, so a layout fits any screen.</summary>
public sealed class TouchPanelLayout
{
    public const int MaxCells = 24;
    public const int MaxButtons = 128;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Touch panel";
    public int Columns { get; set; } = 8;
    public int Rows { get; set; } = 5;

    /// <summary>The panel's background colour, "#RRGGBB".</summary>
    public string Background { get; set; } = "#1E1E1E";

    /// <summary>Space between widgets, in pixels.</summary>
    public double Gap { get; set; } = 8;

    public List<TouchWidget> Widgets { get; set; } = [];

    /// <summary>The lowest button number no button or toggle uses, or null when all are taken.</summary>
    public int? NextFreeButton(TouchWidget? ignore = null)
    {
        var used = Widgets.Where(w => w != ignore && w.InputKind == ControlKind.Button).Select(w => w.Input).ToHashSet();
        for (var i = 0; i < MaxButtons; i++) if (!used.Contains(i)) return i;
        return null;
    }

    /// <summary>The first axis no slider uses, or null when all eight are taken.</summary>
    public AxisType? NextFreeAxis(TouchWidget? ignore = null)
    {
        var used = Widgets.Where(w => w != ignore && w.InputKind == ControlKind.Axis).Select(w => w.Input).ToHashSet();
        foreach (var axis in Enum.GetValues<AxisType>()) if (!used.Contains((int)axis)) return axis;
        return null;
    }

    /// <summary>True if the cells are inside the grid and no widget (but ignore) covers any of them.</summary>
    public bool IsFree(int column, int row, int columnSpan, int rowSpan, TouchWidget? ignore = null)
    {
        if (column < 0 || row < 0 || columnSpan < 1 || rowSpan < 1) return false;
        if (column + columnSpan > Columns || row + rowSpan > Rows) return false;
        return !Widgets.Any(w => w != ignore
            && column < w.Column + w.ColumnSpan && w.Column < column + columnSpan
            && row < w.Row + w.RowSpan && w.Row < row + rowSpan);
    }

    /// <summary>The first free spot (reading order) for a widget this size, or null if there's none.</summary>
    public (int Column, int Row)? FindSpace(int columnSpan, int rowSpan)
    {
        for (var row = 0; row < Rows; row++)
        {
            for (var column = 0; column < Columns; column++)
            {
                if (IsFree(column, row, columnSpan, rowSpan)) return (column, row);
            }
        }
        return null;
    }

    /// <summary>Makes a layout read from a file safe to use: sizes in range, widgets inside the
    /// grid and not covering each other, every input number valid and used once.</summary>
    public void Repair()
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Name ??= "Touch panel";
        Background = TouchColors.IsValid(Background) ? Background : "#1E1E1E";
        Columns = Math.Clamp(Columns, 1, MaxCells);
        Rows = Math.Clamp(Rows, 1, MaxCells);
        Gap = double.IsFinite(Gap) ? Math.Clamp(Gap, 0, 40) : 8;

        var widgets = (Widgets ?? []).Where(w => w is not null && Enum.IsDefined(w.Kind)).ToList();
        Widgets = [];
        var ids = new HashSet<Guid>();
        foreach (var widget in widgets)
        {
            widget.Repair();
            if (!ids.Add(widget.Id)) widget.Id = Guid.NewGuid();
            widget.ColumnSpan = Math.Min(widget.ColumnSpan, Columns);
            widget.RowSpan = Math.Min(widget.RowSpan, Rows);
            widget.Column = Math.Clamp(widget.Column, 0, Columns - widget.ColumnSpan);
            widget.Row = Math.Clamp(widget.Row, 0, Rows - widget.RowSpan);
            if (!IsFree(widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan))
            {
                if (FindSpace(widget.ColumnSpan, widget.RowSpan) is not { } spot) continue;
                (widget.Column, widget.Row) = spot;
            }

            var taken = widget.InputKind switch
            {
                ControlKind.Button => Widgets.Any(w => w.InputKind == ControlKind.Button && w.Input == widget.Input)
                    || widget.Input is < 0 or >= MaxButtons,
                ControlKind.Axis => Widgets.Any(w => w.InputKind == ControlKind.Axis && w.Input == widget.Input)
                    || !Enum.IsDefined((AxisType)widget.Input),
                _ => false,
            };
            if (taken)
            {
                int? free = widget.InputKind == ControlKind.Button ? NextFreeButton() : (int?)NextFreeAxis();
                if (free is not { } input) continue;
                widget.Input = input;
            }
            Widgets.Add(widget);
        }
    }
}

/// <summary>One button, toggle, slider or label on a touch panel.</summary>
public sealed class TouchWidget
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public TouchWidgetKind Kind { get; set; }
    public string Label { get; set; } = "";

    public int Column { get; set; }
    public int Row { get; set; }
    public int ColumnSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;

    /// <summary>Button/Toggle: the panel's 0-based button number. Slider: the AxisType (as int)
    /// it drives. Unused for a label.</summary>
    public int Input { get; set; }

    /// <summary>The widget's colour, "#RRGGBB".</summary>
    public string Color { get; set; } = TouchColors.Default;

    /// <summary>Multiplies the text size the widget would pick for its size (0.5..2).</summary>
    public double TextScale { get; set; } = 1;

    /// <summary>Slider only: true = moves up and down (bottom is the start), false = left to right.</summary>
    public bool Vertical { get; set; } = true;

    /// <summary>Slider only: where it goes when let go.</summary>
    public SliderReturn Return { get; set; }

    /// <summary>The kind of input it is on the panel's device, or null for a label.</summary>
    public ControlKind? InputKind => Kind switch
    {
        TouchWidgetKind.Button or TouchWidgetKind.Toggle => ControlKind.Button,
        TouchWidgetKind.Slider => ControlKind.Axis,
        _ => null,
    };

    /// <summary>"Button 3", "Axis Z" - the input this widget is on its panel's device.</summary>
    public string InputName => InputKind switch
    {
        ControlKind.Button => $"Button {Input + 1}",
        ControlKind.Axis => $"Axis {(AxisType)Input}",
        _ => "",
    };

    internal void Repair()
    {
        Label ??= "";
        Color = TouchColors.IsValid(Color) ? Color : TouchColors.Default;
        TextScale = double.IsFinite(TextScale) ? Math.Clamp(TextScale, 0.5, 2) : 1;
        ColumnSpan = Math.Clamp(ColumnSpan, 1, TouchPanelLayout.MaxCells);
        RowSpan = Math.Clamp(RowSpan, 1, TouchPanelLayout.MaxCells);
        if (!Enum.IsDefined(Return)) Return = SliderReturn.Stay;
    }
}

/// <summary>The colours offered for widgets and panel backgrounds.</summary>
public static class TouchColors
{
    public const string Default = "#3A6EA5";

    public static readonly IReadOnlyList<(string Name, string Hex)> Widget =
    [
        ("Blue", "#3A6EA5"),
        ("Teal", "#2A9D8F"),
        ("Green", "#3F9B3F"),
        ("Yellow", "#D4A017"),
        ("Orange", "#E07B24"),
        ("Red", "#C0392B"),
        ("Purple", "#7D4CA8"),
        ("Grey", "#6B6B6B"),
        ("White", "#E6E6E6"),
    ];

    public static readonly IReadOnlyList<(string Name, string Hex)> Background =
    [
        ("Charcoal", "#1E1E1E"),
        ("Black", "#000000"),
        ("Slate", "#2B3440"),
        ("Cockpit green", "#28332B"),
        ("Light grey", "#D8D8D8"),
    ];

    /// <summary>True for "#RRGGBB".</summary>
    public static bool IsValid(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && hex.Skip(1).All(Uri.IsHexDigit);
}
