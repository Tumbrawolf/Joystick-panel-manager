using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.Devices;

/// <summary>A device plugged in now: the ID ClaudFlight sees it under, its kind and model, and its
/// Windows device path.</summary>
public sealed record AttachedDevice(Guid DeviceGuid, string Model, string Path)
{
    /// <summary>kind is "DirectInput", "Keyboard" or "Mouse". The model is the part of the path
    /// naming the product and its interface (e.g. "VID_044F&amp;PID_B10A" or
    /// "VID_1189&amp;PID_8890&amp;MI_00"), so different interfaces of one device never match each other.</summary>
    public static AttachedDevice Create(string kind, Guid deviceGuid, string path)
    {
        var parts = path.Split('#');
        var model = parts.Length >= 3 ? parts[1] : path;
        return new AttachedDevice(deviceGuid, $"{kind}|{model.ToUpperInvariant()}", path);
    }
}

/// <summary>A device's settings change hands: those saved under From move to To.</summary>
public sealed record DeviceMatch(IReadOnlyDictionary<Guid, Guid> Moves, IReadOnlyList<Guid> Recognised);

/// <summary>Keeps each device's settings with the device itself. ClaudFlight saves settings under
/// the ID it sees a device by, and that ID can change:
/// - Windows hands out joystick IDs by "slot", in the order it finds devices, so two identical
///   sticks can swap IDs (and with them their mappings).
/// - Keyboard-type devices are known by their device path, which for a device without a serial
///   number includes the USB port, so moving it gives it a new ID.
/// The profile remembers each device's path (DeviceIdentity); this works out whose settings each
/// device plugged in now should have.</summary>
public static class DeviceMatcher
{
    /// <summary>The settings to move so each attached device has its own: Moves always takes as many
    /// IDs as it gives (a swap or a cycle), so no settings are overwritten. Recognised lists the
    /// attached devices that get another ID's settings.
    /// - A device at a path the profile remembers gets the settings saved for that path.
    /// - If exactly one device of a model is at a new path and exactly one saved device of that
    ///   model is missing from its path, it's taken to be that device. More than one is left alone,
    ///   rather than guessed.</summary>
    public static DeviceMatch Match(IReadOnlyList<AttachedDevice> attached, IReadOnlyList<DeviceIdentity> known)
    {
        var moves = new Dictionary<Guid, Guid>();
        var recognised = new List<Guid>();

        foreach (var model in attached.GroupBy(a => a.Model, StringComparer.OrdinalIgnoreCase))
        {
            var devices = model.ToList();
            var saved = known.Where(k => string.Equals(k.Model, model.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            var paths = devices.Select(d => d.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var atNewPath = new List<AttachedDevice>();
            foreach (var device in devices)
            {
                var match = saved.FirstOrDefault(k => string.Equals(k.Path, device.Path, StringComparison.OrdinalIgnoreCase));
                if (match is null) atNewPath.Add(device);
                else if (match.DeviceGuid != device.DeviceGuid) Add(match.DeviceGuid, device.DeviceGuid);
            }

            var missing = saved.Where(k => !paths.Contains(k.Path)).ToList();
            if (atNewPath.Count == 1 && missing.Count == 1 && missing[0].DeviceGuid != atNewPath[0].DeviceGuid)
                Add(missing[0].DeviceGuid, atNewPath[0].DeviceGuid);
        }

        // Whatever was saved under an ID that now gets another device's settings moves to the ID
        // those settings came from, so it's kept (for when its own device comes back).
        var gives = moves.Keys.Where(from => !moves.ContainsValue(from)).ToList();
        var takes = moves.Values.Where(to => !moves.ContainsKey(to)).ToList();
        for (var i = 0; i < takes.Count; i++) moves[takes[i]] = gives[i];

        return new DeviceMatch(moves, recognised);

        void Add(Guid from, Guid to)
        {
            // An ID can only give its settings once, and a device can only take one set.
            if (moves.ContainsKey(from) || moves.ContainsValue(to)) return;
            moves[from] = to;
            recognised.Add(to);
        }
    }

    /// <summary>Notes where each attached device is now, replacing what was remembered for its ID
    /// or its path.</summary>
    public static void Remember(List<DeviceIdentity> known, IReadOnlyList<AttachedDevice> attached)
    {
        foreach (var device in attached)
        {
            known.RemoveAll(k => k.DeviceGuid == device.DeviceGuid || string.Equals(k.Path, device.Path, StringComparison.OrdinalIgnoreCase));
            known.Add(new DeviceIdentity { DeviceGuid = device.DeviceGuid, Model = device.Model, Path = device.Path });
        }
    }

    /// <summary>Every device ID the profile has settings for (a name, calibration, renames,
    /// mappings, pictures or layout markers), with how many mappings each has.</summary>
    public static Dictionary<Guid, int> DevicesWithSettings(Profile profile)
    {
        var result = new Dictionary<Guid, int>();
        void Note(Guid guid, int mappings = 0) => result[guid] = result.GetValueOrDefault(guid) + mappings;

        foreach (var guid in profile.DeviceLabels.Keys) Note(guid);
        foreach (var entry in profile.AxisCalibrations) Note(entry.DeviceGuid);
        foreach (var entry in profile.InputLabels) Note(entry.DeviceGuid);
        foreach (var entry in profile.ButtonImages) Note(entry.DeviceGuid);
        foreach (var marker in profile.LayoutPages.SelectMany(p => p.Markers)) Note(marker.DeviceGuid);
        foreach (var binding in profile.Bindings) Note(binding.Source.DeviceGuid, 1);
        foreach (var keyBinding in profile.KeyBindings) Note(keyBinding.Source.DeviceGuid, 1);
        return result;
    }
}
