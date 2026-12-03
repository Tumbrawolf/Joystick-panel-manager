using ClaudFlight.Core.StreamDock;

namespace ClaudFlight.Core.Devices;

/// <summary>Tells whether the set of plugged-in input devices has changed, without opening any of
/// them. Joysticks, button boxes, Stream Dock panels, keyboards and mice are all HID devices.</summary>
public static class AttachedDevices
{
    /// <summary>A text that changes whenever a HID device is plugged in or unplugged.</summary>
    public static string Fingerprint() =>
        string.Join("\n", HidNative.EnumerateHidPaths().Select(p => p.ToLowerInvariant()).Order(StringComparer.Ordinal));
}
