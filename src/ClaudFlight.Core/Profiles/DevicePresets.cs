using System.Text.Json;
using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.Profiles;

/// <summary>What loading device settings into a profile did, with anything it couldn't carry over.</summary>
public sealed record DeviceSettingsResult(Profile Profile, IReadOnlyList<string> Notes);

/// <summary>One device's part of a profile, lifted out on its own (for a preset or an export) and
/// put into a profile on any device.</summary>
public static class DeviceSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new();

    /// <summary>Everything the profile holds for one device, as a profile of its own (a copy): its
    /// name, control names, calibration, hidden controls, mappings, keypad numbering, axis modes,
    /// key pictures and panel options - plus the shift control and the modes its mappings use, so
    /// shifted and per-mode mappings still work where it's loaded. Layout pages are left out: a
    /// page shows several devices.</summary>
    public static Profile Extract(Profile profile, Guid device)
    {
        var bindings = profile.Bindings.Where(b => b.Source.DeviceGuid == device).ToList();
        var keyBindings = profile.KeyBindings.Where(k => k.Source.DeviceGuid == device).ToList();
        var modesUsed = bindings.Select(b => b.ModeName).Concat(keyBindings.Select(k => k.ModeName))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        ShiftControl? Own(ShiftControl? control) => control?.DeviceGuid == device ? control : null;

        return Copy(new Profile
        {
            Name = profile.DeviceLabels.GetValueOrDefault(device, ""),
            DeviceLabels = profile.DeviceLabels.Where(p => p.Key == device).ToDictionary(),
            Bindings = bindings,
            KeyBindings = keyBindings,
            AxisCalibrations = profile.AxisCalibrations.Where(c => c.DeviceGuid == device).ToList(),
            InputLabels = profile.InputLabels.Where(l => l.DeviceGuid == device).ToList(),
            ExcludedControls = profile.ExcludedControls.Where(c => c.DeviceGuid == device).ToList(),
            RawInputLearnedKeys = profile.RawInputLearnedKeys.Where(k => k.DeviceGuid == device).ToList(),
            AxisModes = profile.AxisModes.Where(m => m.DeviceGuid == device).ToList(),
            ButtonImages = profile.ButtonImages.Where(i => i.DeviceGuid == device).ToList(),
            KeyScreenSettings = profile.KeyScreenSettings.Where(k => k.DeviceGuid == device).ToList(),
            ShiftControl = Own(profile.ShiftControl),
            Modes = profile.Modes
                .Where(m => modesUsed.Contains(m.Name) || Own(m.SelectedBy) is not null)
                .Select(m => new ModeDefinition { Name = m.Name, SelectedBy = Own(m.SelectedBy) })
                .ToList(),
        });
    }

    /// <summary>A copy of profile with target's settings replaced by settings (as Extract made
    /// them, for the device source). What settings doesn't cover is left as it was: the device's
    /// name and keypad numbering if settings has none, its layout markers, and whether it's hidden.
    /// Modes settings uses are added if the profile doesn't have them; its shift control is used
    /// unless the profile's shift is on another device.</summary>
    public static DeviceSettingsResult Apply(Profile profile, Profile settings, Guid source, Guid target)
    {
        var incoming = source == target
            ? Copy(settings)
            : ProfileStore.WithDevicesMoved(settings, new Dictionary<Guid, Guid> { [source] = target, [target] = source });
        var result = Copy(profile);
        var notes = new List<string>();

        result.Bindings.RemoveAll(b => b.Source.DeviceGuid == target);
        result.Bindings.AddRange(incoming.Bindings.Where(b => b.Source.DeviceGuid == target));
        result.KeyBindings.RemoveAll(k => k.Source.DeviceGuid == target);
        result.KeyBindings.AddRange(incoming.KeyBindings.Where(k => k.Source.DeviceGuid == target));
        Replace(result.AxisCalibrations, incoming.AxisCalibrations, c => c.DeviceGuid == target);
        Replace(result.InputLabels, incoming.InputLabels, l => l.DeviceGuid == target);
        Replace(result.ExcludedControls, incoming.ExcludedControls, c => c.DeviceGuid == target);
        Replace(result.AxisModes, incoming.AxisModes, m => m.DeviceGuid == target);
        Replace(result.ButtonImages, incoming.ButtonImages, i => i.DeviceGuid == target);
        Replace(result.KeyScreenSettings, incoming.KeyScreenSettings, k => k.DeviceGuid == target);
        // A keypad's button numbers come from the order its keys were learned: the mappings above
        // only mean the same keys with the numbering they were made with.
        if (incoming.RawInputLearnedKeys.Any(k => k.DeviceGuid == target))
            Replace(result.RawInputLearnedKeys, incoming.RawInputLearnedKeys, k => k.DeviceGuid == target);
        if (incoming.DeviceLabels.TryGetValue(target, out var label)) result.DeviceLabels[target] = label;

        if (incoming.ShiftControl is { } shift && shift.DeviceGuid == target)
        {
            if (result.ShiftControl is null || result.ShiftControl.DeviceGuid == target) result.ShiftControl = shift;
            else notes.Add("This profile's shift control is on another device, so it was kept. Mappings set for the shift layer use that one.");
        }

        foreach (var mode in incoming.Modes)
        {
            var existing = result.Modes.FirstOrDefault(m => string.Equals(m.Name, mode.Name, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                result.Modes.Add(new ModeDefinition { Name = mode.Name, SelectedBy = mode.SelectedBy });
                if (mode.SelectedBy is null) notes.Add($"Mode '{mode.Name}' was added. Pick the switch that selects it in Modes.");
            }
            else if (mode.SelectedBy is not null && (existing.SelectedBy is null || existing.SelectedBy.DeviceGuid == target))
            {
                existing.SelectedBy = mode.SelectedBy;
            }
            // Mappings name their mode as the profile spells it, or they'd never be in it.
            if (existing is not null && existing.Name != mode.Name) RenameMode(result, target, mode.Name, existing.Name);
        }

        ProfileStore.Repair(result);
        return new DeviceSettingsResult(result, notes);
    }

    /// <summary>How many mappings (vJoy and keyboard) settings holds.</summary>
    public static int MappingCount(Profile settings) => settings.Bindings.Count + settings.KeyBindings.Count;

    private static void Replace<T>(List<T> into, List<T> from, Predicate<T> isTarget)
    {
        into.RemoveAll(isTarget);
        into.AddRange(from.Where(item => isTarget(item)));
    }

    private static void RenameMode(Profile profile, Guid device, string from, string to)
    {
        for (var i = 0; i < profile.Bindings.Count; i++)
        {
            var b = profile.Bindings[i];
            if (b.Source.DeviceGuid == device && b.ModeName == from) profile.Bindings[i] = ModelCopy.WithModeName(b, to);
        }
        for (var i = 0; i < profile.KeyBindings.Count; i++)
        {
            var k = profile.KeyBindings[i];
            if (k.Source.DeviceGuid == device && k.ModeName == from) profile.KeyBindings[i] = ModelCopy.WithModeName(k, to);
        }
    }

    private static Profile Copy(Profile profile) =>
        JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(profile, JsonOptions), JsonOptions)
        ?? throw new InvalidDataException("The profile could not be copied.");
}

/// <summary>A device's setup saved under a name, to load onto that device (or another of the same
/// model) in any profile. Settings is the device's part of a profile (see DeviceSettings.Extract),
/// saved under DeviceGuid.</summary>
public sealed class DevicePreset
{
    public string Name { get; set; } = "";
    public Guid DeviceGuid { get; set; }

    /// <summary>The kind and model of device it was made on (see AttachedDevice.Model), or null if
    /// that wasn't known.</summary>
    public string? Model { get; set; }

    public DateTime Saved { get; set; }
    public Profile Settings { get; set; } = new();
}

/// <summary>Device presets, one JSON file each, kept apart from profiles so every profile can use them.</summary>
public sealed class DevicePresetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string PresetsDirectory { get; }

    public DevicePresetStore(string? presetsDirectory = null)
    {
        PresetsDirectory = presetsDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudFlight", "device presets");
        Directory.CreateDirectory(PresetsDirectory);
    }

    /// <summary>Every preset that can be read, by name. A damaged file is skipped, not fatal.</summary>
    public IReadOnlyList<DevicePreset> LoadAll()
    {
        var presets = new List<DevicePreset>();
        foreach (var file in Directory.EnumerateFiles(PresetsDirectory, "*.json"))
        {
            try
            {
                if (new FileInfo(file).Length > ProfileStore.MaxProfileFileBytes) continue;
                var preset = JsonSerializer.Deserialize<DevicePreset>(File.ReadAllText(file), JsonOptions);
                if (preset?.Settings is null) continue;
                // Listed and saved under its file's name, like profiles.
                preset.Name = Path.GetFileNameWithoutExtension(file);
                ProfileStore.Repair(preset.Settings);
                presets.Add(preset);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public bool Exists(string name) => File.Exists(PathFor(name));

    public void Save(DevicePreset preset) => SafeFile.WriteAllText(PathFor(preset.Name), JsonSerializer.Serialize(preset, JsonOptions));

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    private string PathFor(string name) => Path.Combine(PresetsDirectory, $"{ProfileStore.SanitizeFileName(name)}.json");
}
