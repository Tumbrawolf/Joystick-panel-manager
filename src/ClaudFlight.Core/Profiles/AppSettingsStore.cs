using System.Text.Json;

namespace ClaudFlight.Core.Profiles;

public sealed class AppSettings
{
    public string? LastProfileName { get; set; }

    /// <summary>Profiles to switch to automatically while a given game is running.</summary>
    public List<GameProfileEntry> GameProfiles { get; set; } = [];

    /// <summary>What each key of a P.I. Engineering X-keys is set to send (the X-keys tab), so
    /// edits survive until they're written to the pad.</summary>
    public List<ClaudFlight.Core.XKeys.XKeysKeySetting> XKeysKeys { get; set; } = [];
}

/// <summary>"While ProcessName (e.g. DCS.exe -&gt; "DCS") is running, use ProfileName."</summary>
public sealed class GameProfileEntry
{
    public required string ProcessName { get; set; }
    public required string ProfileName { get; set; }

    /// <summary>Turn keyboard keys on while the game runs (and off again when it closes).</summary>
    public bool KeyboardKeysOn { get; set; }
}

/// <summary>Tiny persisted app-level settings (distinct from a Profile): which profile to
/// auto-load next time the app starts, and which profile goes with which game.</summary>
public sealed class AppSettingsStore
{
    private readonly string _path;

    public AppSettingsStore(string? directory = null)
    {
        var dir = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudFlight");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "settings.json");
    }

    public AppSettings Load()
    {
        if (!File.Exists(_path)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        File.WriteAllText(_path, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }
}
