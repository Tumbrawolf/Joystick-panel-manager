using ClaudFlight.Core.Devices;
using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.TouchPanels;

/// <summary>Keeps one TouchPanelDevice per touch panel layout in the current profile.</summary>
public sealed class TouchPanelManager
{
    private readonly List<TouchPanelDevice> _devices = [];
    private string _shape = "";

    public IReadOnlyList<IPhysicalDevice> Devices => _devices;

    public TouchPanelDevice? Get(Guid layoutId) => _devices.FirstOrDefault(d => d.InstanceGuid == layoutId);

    /// <summary>Brings the devices in line with the layouts: one each, in the same order, with
    /// their current widgets. Returns true if what the rest of the app sees changed (devices
    /// added or removed, or buttons or axes added or removed) - then the device views need rebuilding.</summary>
    public bool Sync(IReadOnlyList<TouchPanelLayout> layouts)
    {
        var kept = new List<TouchPanelDevice>();
        foreach (var layout in layouts)
        {
            var device = Get(layout.Id);
            if (device is null) device = new TouchPanelDevice(layout);
            else device.Update(layout);
            kept.Add(device);
        }
        _devices.Clear();
        _devices.AddRange(kept);

        var shape = Shape(layouts);
        if (shape == _shape) return false;
        _shape = shape;
        return true;
    }

    /// <summary>A text that changes whenever the panels' devices or their inputs do (not their
    /// names: a rename only changes labels, which the views take on without a rebuild).</summary>
    private static string Shape(IReadOnlyList<TouchPanelLayout> layouts) =>
        string.Join("\n", layouts.Select(l => string.Join("|",
            l.Id,
            string.Join(",", l.Widgets.Where(w => w.InputKind is not null)
                .OrderBy(w => w.InputKind).ThenBy(w => w.Input)
                .Select(w => $"{w.InputKind}{w.Input}")))));
}

/// <summary>Maps a panel's unmapped buttons, toggles and sliders to free vJoy outputs in one go.</summary>
public static class TouchPanelAutoMap
{
    /// <summary>New mappings for each of the layout's buttons/toggles/sliders that has none yet
    /// (no vJoy mapping and no key): buttons to the lowest vJoy buttons no mapping in the profile
    /// uses, sliders to the free vJoy axes, in reading order. Stops quietly when vJoy runs out.</summary>
    /// <param name="buttonCount">How many buttons the vJoy device has.</param>
    /// <param name="hasAxis">Which axes the vJoy device has.</param>
    public static List<Binding> Plan(Profile profile, TouchPanelLayout layout, uint vjoyDevice, int buttonCount, Func<VJoyAxis, bool> hasAxis)
    {
        var usedButtons = profile.Bindings
            .Where(b => b.Target.VJoyDeviceId == vjoyDevice && b.Target.Kind == ControlKind.Button)
            .Select(b => b.Target.Index).ToHashSet();
        var usedAxes = profile.Bindings
            .Where(b => b.Target.VJoyDeviceId == vjoyDevice && b.Target.Kind == ControlKind.Axis)
            .Select(b => b.Target.Index).ToHashSet();

        bool IsMapped(TouchWidget w) =>
            profile.Bindings.Any(b => b.Source.DeviceGuid == layout.Id && b.Source.Kind == w.InputKind && b.Source.Index == w.Input)
            || profile.KeyBindings.Any(k => k.Source.DeviceGuid == layout.Id && k.Source.Kind == w.InputKind && k.Source.Index == w.Input);

        var plan = new List<Binding>();
        foreach (var widget in layout.Widgets.Where(w => w.InputKind is not null).OrderBy(w => w.Row).ThenBy(w => w.Column))
        {
            if (IsMapped(widget)) continue;
            var source = new InputRef(layout.Id, widget.InputKind!.Value, widget.Input);
            if (widget.InputKind == ControlKind.Button)
            {
                var free = Enumerable.Range(0, buttonCount).Where(i => !usedButtons.Contains(i)).Cast<int?>().FirstOrDefault();
                if (free is not { } button) continue;
                usedButtons.Add(button);
                plan.Add(new Binding { Source = source, Target = new OutputRef(vjoyDevice, ControlKind.Button, button) });
            }
            else
            {
                var free = Enum.GetValues<VJoyAxis>().Where(a => hasAxis(a) && !usedAxes.Contains((int)a)).Cast<VJoyAxis?>().FirstOrDefault();
                if (free is not { } axis) continue;
                usedAxes.Add((int)axis);
                plan.Add(new Binding { Source = source, Target = new OutputRef(vjoyDevice, ControlKind.Axis, (int)axis) });
            }
        }
        return plan;
    }
}
