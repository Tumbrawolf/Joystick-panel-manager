using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.VJoy;

/// <summary>How one vJoy device is (or should be) set up in the vJoy driver: on or off, and the
/// buttons, axes and hats it has. Hats are the 4-direction (discrete) kind ClaudFlight drives;
/// ContinuousHats and ForceFeedback are only carried over from a device set up elsewhere, so
/// changing its buttons doesn't quietly take them away.</summary>
public sealed record VJoyDeviceSetup(uint Id, bool Enabled, int Buttons, IReadOnlyList<VJoyAxis> Axes, int Hats,
    int ContinuousHats = 0, bool ForceFeedback = false)
{
    public const int MaxButtons = 128;
    public const int MaxHats = 4;

    public static VJoyDeviceSetup Off(uint id) => new(id, false, 0, [], 0);

    /// <summary>True if the two would set vJoy up the same way (a device that's off is off, whatever else it says).</summary>
    public bool SameAs(VJoyDeviceSetup other) =>
        Id == other.Id && Enabled == other.Enabled
        && (!Enabled || (Buttons == other.Buttons && Hats == other.Hats && ContinuousHats == other.ContinuousHats
            && ForceFeedback == other.ForceFeedback && Axes.Order().SequenceEqual(other.Axes.Order())));

    /// <summary>Why vJoy can't be set up like this, or null if it can.</summary>
    public string? Problem()
    {
        if (!Enabled) return null;
        if (Buttons is < 0 or > MaxButtons) return $"vJoy {Id}: buttons have to be 0 to {MaxButtons}.";
        if (Hats is < 0 or > MaxHats) return $"vJoy {Id}: hats have to be 0 to {MaxHats}.";
        if (Axes.Count == 0) return $"vJoy {Id}: tick at least one axis (vJoy needs one; unused axes do nothing).";
        return null;
    }

    /// <summary>"64 buttons, 8 axes, 1 hat", or "off".</summary>
    public string Summary()
    {
        if (!Enabled) return "off";
        var parts = new List<string> { Count(Buttons, "button"), Count(Axes.Count, "axis", "axes") };
        if (Hats > 0) parts.Add(Count(Hats, "hat"));
        if (Hats == 0 && ContinuousHats > 0) parts.Add(Count(ContinuousHats, "continuous hat"));
        if (ForceFeedback) parts.Add("force feedback");
        return string.Join(", ", parts);
    }

    private static string Count(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";
}

/// <summary>What the profile's mappings need from one vJoy device.</summary>
public sealed record VJoyNeeds(uint Id, int Mappings, int Buttons, IReadOnlyList<VJoyAxis> Axes, int Hats)
{
    /// <summary>What each vJoy device's mappings write to: the highest button and hat, and which axes.</summary>
    public static VJoyNeeds For(Profile profile, uint id)
    {
        var targets = profile.Bindings.Where(b => b.Target.VJoyDeviceId == id).Select(b => b.Target).ToList();
        return new VJoyNeeds(id, targets.Count,
            targets.Where(t => t.Kind == ControlKind.Button).Select(t => t.Index + 1).DefaultIfEmpty(0).Max(),
            targets.Where(t => t.Kind == ControlKind.Axis).Select(t => (VJoyAxis)t.Index).Where(Enum.IsDefined).Distinct().Order().ToList(),
            targets.Where(t => t.Kind == ControlKind.Pov).Select(t => t.Index + 1).DefaultIfEmpty(0).Max());
    }

    /// <summary>What a setup leaves out that the mappings use, e.g. "buttons up to 40, axis RotationZ"; empty if nothing.</summary>
    public IReadOnlyList<string> MissingFrom(VJoyDeviceSetup setup)
    {
        if (Mappings == 0) return [];
        if (!setup.Enabled) return ["the device itself (it's off)"];
        var missing = new List<string>();
        if (Buttons > setup.Buttons) missing.Add($"buttons up to {Buttons}");
        var axes = Axes.Except(setup.Axes).ToList();
        if (axes.Count > 0) missing.Add($"ax{(axes.Count == 1 ? "is" : "es")} {string.Join(", ", axes)}");
        if (Hats > setup.Hats) missing.Add($"hats up to {Hats}");
        return missing;
    }
}

/// <summary>Turns wanted vJoy setups into vJoyConfig.exe command lines.</summary>
public static class VJoySetupPlan
{
    /// <summary>A setup that covers what the mappings need, keeping everything the device already
    /// has. A device being switched on gets room to grow: 32 buttons (or more, in eights) and all 8 axes.</summary>
    public static VJoyDeviceSetup Cover(VJoyDeviceSetup current, VJoyNeeds needs)
    {
        if (needs.Mappings == 0) return current;
        var buttons = Math.Max(current.Enabled ? current.Buttons : 32, (needs.Buttons + 7) / 8 * 8);
        var axes = current.Enabled ? current.Axes.Union(needs.Axes).Order().ToList() : Enum.GetValues<VJoyAxis>().ToList();
        return current with
        {
            Enabled = true,
            Buttons = Math.Min(buttons, VJoyDeviceSetup.MaxButtons),
            Axes = axes,
            Hats = Math.Min(Math.Max(current.Enabled ? current.Hats : 0, needs.Hats), VJoyDeviceSetup.MaxHats),
        };
    }

    /// <summary>The vJoyConfig.exe arguments that take vJoy from current to wanted: devices
    /// switched off first, then each changed device made afresh. Unchanged devices are left alone.</summary>
    public static IReadOnlyList<string> Commands(IReadOnlyList<VJoyDeviceSetup> current, IReadOnlyList<VJoyDeviceSetup> wanted)
    {
        var changed = wanted.Where(w => current.FirstOrDefault(c => c.Id == w.Id) is not { } c || !c.SameAs(w)).ToList();
        var commands = new List<string>();
        var off = changed.Where(w => !w.Enabled).Select(w => w.Id).ToList();
        if (off.Count > 0) commands.Add("-d " + string.Join(" ", off));
        foreach (var w in changed.Where(w => w.Enabled)) commands.Add(Create(w));
        return commands;
    }

    /// <summary>"2 -f -a x y z rx ry rz sl0 sl1 -b 64 -s 1": make device 2 (replacing it if it's there).</summary>
    public static string Create(VJoyDeviceSetup setup)
    {
        var args = $"{setup.Id} -f -a {string.Join(" ", setup.Axes.Order().Select(AxisName))} -b {setup.Buttons}";
        if (setup.Hats > 0) args += $" -s {setup.Hats}";
        else if (setup.ContinuousHats > 0) args += $" -p {setup.ContinuousHats}";
        if (setup.ForceFeedback) args += " -e all";
        return args;
    }

    /// <summary>vJoyConfig's name for an axis.</summary>
    public static string AxisName(VJoyAxis axis) => axis switch
    {
        VJoyAxis.X => "x",
        VJoyAxis.Y => "y",
        VJoyAxis.Z => "z",
        VJoyAxis.RotationX => "rx",
        VJoyAxis.RotationY => "ry",
        VJoyAxis.RotationZ => "rz",
        VJoyAxis.Slider0 => "sl0",
        VJoyAxis.Slider1 => "sl1",
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };
}
