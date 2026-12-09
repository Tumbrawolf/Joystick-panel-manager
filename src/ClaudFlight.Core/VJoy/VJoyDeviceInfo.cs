namespace ClaudFlight.Core.VJoy;

/// <summary>What one of the 16 vJoy devices is like right now: whether it's set up (in Configure
/// vJoy), what it has, and how many of the profile's mappings write to it.</summary>
public sealed record VJoyDeviceInfo(uint Id, VJoyDeviceStatus Status, int Buttons, int Axes, int Hats, int Mappings)
{
    public const uint MaxDevices = 16;

    /// <summary>True if vJoy has this device set up (it can be written to, or another program has it).</summary>
    public bool IsSetUp => Status is VJoyDeviceStatus.Free or VJoyDeviceStatus.Owned or VJoyDeviceStatus.Busy;

    /// <summary>How it's listed in a vJoy device dropdown, e.g. "vJoy 2 - 32 buttons, 8 axes, 1 hat (used by 5 mappings)".
    /// With vjoyInstalled false nothing can be known about the device, so only its number (and use) is shown.</summary>
    public string Describe(bool vjoyInstalled)
    {
        var used = Mappings > 0 ? $" (used by {Mappings} mapping{(Mappings == 1 ? "" : "s")})" : "";
        if (!vjoyInstalled) return $"vJoy {Id}{used}";
        var what = Status switch
        {
            VJoyDeviceStatus.Busy => "taken by another program",
            VJoyDeviceStatus.Free or VJoyDeviceStatus.Owned => Contents(),
            _ => "not set up - enable it in Configure vJoy",
        };
        return $"vJoy {Id} - {what}{used}";
    }

    private string Contents()
    {
        var parts = new List<string>();
        if (Buttons > 0) parts.Add(Count(Buttons, "button"));
        if (Axes > 0) parts.Add(Count(Axes, "axis", "axes"));
        if (Hats > 0) parts.Add(Count(Hats, "hat"));
        return parts.Count > 0 ? string.Join(", ", parts) : "no buttons, axes or hats";
    }

    private static string Count(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";
}
