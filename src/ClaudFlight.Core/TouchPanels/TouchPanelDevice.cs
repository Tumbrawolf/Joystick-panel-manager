using ClaudFlight.Core.Devices;
using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.TouchPanels;

/// <summary>A touch panel layout as an input device: its buttons and toggles are buttons, its
/// sliders axes, so everything downstream (Live Monitor, mappings, modes, the Layout tab) treats
/// it like any stick. The panel's window (or the editor's preview) presses and moves them; the
/// mapping engine polls them like hardware.
///
/// Several views can show the same panel at once, so a button stays down while any of them holds
/// it, and toggles and slider positions live here rather than in a view.</summary>
public sealed class TouchPanelDevice : IPhysicalDevice
{
    private readonly object _lock = new();
    private readonly Dictionary<int, int> _holds = [];
    private readonly HashSet<int> _toggledOn = [];
    private readonly Dictionary<AxisType, double> _axes = [];
    private HashSet<int> _toggleButtons = [];
    private Dictionary<int, string> _buttonNames = [];
    private Dictionary<AxisType, string> _axisNames = [];
    private List<AxisType> _presentAxes = [];
    private int _buttonCount;

    public TouchPanelDevice(TouchPanelLayout layout)
    {
        InstanceGuid = layout.Id;
        Update(layout);
    }

    public Guid InstanceGuid { get; }
    public string Name { get; private set; } = "";
    public int ButtonCount { get { lock (_lock) return _buttonCount; } }
    public int PovCount => 0;
    public IReadOnlyList<AxisType> PresentAxes { get { lock (_lock) return _presentAxes; } }
    public IReadOnlyDictionary<AxisType, string> AxisDeviceNames { get { lock (_lock) return _axisNames; } }
    public IReadOnlyDictionary<int, string> ButtonDeviceNames { get { lock (_lock) return _buttonNames; } }
    public bool IsLikelyGameController => true;

    /// <summary>A button was pressed or let go, a toggle flipped or a slider moved (raised on the
    /// thread that did it - the UI thread, for the panel's views).</summary>
    public event Action? StateChanged;

    /// <summary>"Touch panel: Engine" - shown until the user names the device otherwise.</summary>
    public static string DeviceName(TouchPanelLayout layout) => $"Touch panel: {layout.Name}";

    /// <summary>Takes on the layout's widgets (after an edit): their names, which buttons and
    /// axes exist, which buttons toggle. Inputs that are still there keep their state; a slider
    /// new to the panel starts where it rests.</summary>
    public void Update(TouchPanelLayout layout)
    {
        lock (_lock)
        {
            Name = DeviceName(layout);
            var buttons = layout.Widgets.Where(w => w.InputKind == ControlKind.Button).ToList();
            var sliders = layout.Widgets.Where(w => w.InputKind == ControlKind.Axis).ToList();

            _buttonCount = buttons.Count == 0 ? 0 : buttons.Max(w => w.Input) + 1;
            _buttonNames = buttons.Where(w => w.Label.Length > 0).ToDictionary(w => w.Input, w => w.Label);
            _toggleButtons = buttons.Where(w => w.Kind == TouchWidgetKind.Toggle).Select(w => w.Input).ToHashSet();
            _toggledOn.IntersectWith(_toggleButtons);
            foreach (var gone in _holds.Keys.Where(b => !buttons.Any(w => w.Input == b)).ToList()) _holds.Remove(gone);

            _presentAxes = sliders.Select(w => (AxisType)w.Input).Order().ToList();
            _axisNames = sliders.Where(w => w.Label.Length > 0).ToDictionary(w => (AxisType)w.Input, w => w.Label);
            foreach (var gone in _axes.Keys.Except(_presentAxes).ToList()) _axes.Remove(gone);
            foreach (var slider in sliders)
            {
                var axis = (AxisType)slider.Input;
                if (!_axes.ContainsKey(axis)) _axes[axis] = RestValue(slider.Return);
            }
        }
        StateChanged?.Invoke();
    }

    /// <summary>Where a slider sits when nothing holds it: -1 (start) or 0 (middle).</summary>
    public static double RestValue(SliderReturn sliderReturn) => sliderReturn == SliderReturn.Center ? 0 : -1;

    /// <summary>A view starts holding a button (a finger on it). Holds add up: the button is down
    /// until every hold is let go.</summary>
    public void Press(int button)
    {
        lock (_lock) _holds[button] = _holds.GetValueOrDefault(button) + 1;
        StateChanged?.Invoke();
    }

    public void Release(int button)
    {
        lock (_lock)
        {
            var holds = _holds.GetValueOrDefault(button) - 1;
            if (holds > 0) _holds[button] = holds;
            else _holds.Remove(button);
        }
        StateChanged?.Invoke();
    }

    /// <summary>Flips a toggle: on if it was off, off if it was on.</summary>
    public void Toggle(int button)
    {
        lock (_lock)
        {
            if (!_toggleButtons.Contains(button)) return;
            if (!_toggledOn.Remove(button)) _toggledOn.Add(button);
        }
        StateChanged?.Invoke();
    }

    /// <summary>True while the button is held, or the toggle is on.</summary>
    public bool IsPressed(int button)
    {
        lock (_lock) return _holds.ContainsKey(button) || _toggledOn.Contains(button);
    }

    /// <summary>True if the toggle is on (not just being touched).</summary>
    public bool IsToggledOn(int button)
    {
        lock (_lock) return _toggledOn.Contains(button);
    }

    /// <summary>Moves a slider: -1 at its start, 1 at its end.</summary>
    public void SetAxis(AxisType axis, double value)
    {
        value = double.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;
        lock (_lock)
        {
            if (!_axes.ContainsKey(axis) || _axes[axis] == value) return;
            _axes[axis] = value;
        }
        StateChanged?.Invoke();
    }

    public double GetAxis(AxisType axis)
    {
        lock (_lock) return _axes.GetValueOrDefault(axis, -1);
    }

    /// <summary>Lets go of everything: every hold, toggle and slider back to rest - e.g. when the
    /// panel's window closes, so nothing stays pressed in the game.</summary>
    public void ReleaseAll(TouchPanelLayout layout)
    {
        lock (_lock)
        {
            _holds.Clear();
            _toggledOn.Clear();
            foreach (var slider in layout.Widgets.Where(w => w.InputKind == ControlKind.Axis))
            {
                var axis = (AxisType)slider.Input;
                if (_axes.ContainsKey(axis)) _axes[axis] = RestValue(slider.Return);
            }
        }
        StateChanged?.Invoke();
    }

    public JoystickSnapshot Poll()
    {
        lock (_lock)
        {
            var buttons = new bool[_buttonCount];
            for (var i = 0; i < buttons.Length; i++) buttons[i] = _holds.ContainsKey(i) || _toggledOn.Contains(i);
            var axes = _axes.ToDictionary(p => p.Key, p => (int)Math.Round(p.Value * PhysicalAxisRange.Max));
            return new JoystickSnapshot { Axes = axes, Buttons = buttons, PointOfViews = [] };
        }
    }

    public void Dispose() { }
}
