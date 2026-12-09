using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.Profiles;

/// <summary>One saved copy of a profile as it was at Time.</summary>
public sealed record ProfileBackup(string Path, DateTime Time, long Bytes)
{
    public override string ToString() => $"{Time:ddd d MMM yyyy, HH:mm}  ({Math.Max(1, Bytes / 1024)} KB)";
}

public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public string ProfilesDirectory { get; }

    public ProfileStore(string? profilesDirectory = null)
    {
        ProfilesDirectory = profilesDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudFlight", "profiles");
        Directory.CreateDirectory(ProfilesDirectory);
    }

    public IEnumerable<string> ListProfileNames() =>
        Directory.EnumerateFiles(ProfilesDirectory, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!);

    /// <summary>Loads a saved profile. Its name is the one it's listed and saved under, whatever
    /// the file itself says (a file copied or renamed in Explorer keeps its old name inside), so
    /// autosave writes back to the same file.</summary>
    public Profile Load(string name)
    {
        var json = File.ReadAllText(PathFor(name));
        var profile = Parse(json, $"Profile '{name}' could not be parsed.");
        if (!IsSameProfile(profile.Name ?? "", name)) profile.Name = name;
        return profile;
    }

    public void Save(Profile profile) => SaveSerialized(profile.Name, Serialize(profile));

    /// <summary>The exact JSON Save would write - lets autosave compare against what's on disk
    /// and skip writing when nothing changed.</summary>
    public string Serialize(Profile profile) => JsonSerializer.Serialize(profile, JsonOptions);

    /// <summary>A profile from JSON Serialize wrote (e.g. an earlier version kept for undo).</summary>
    public Profile Deserialize(string json) =>
        Parse(json, "The profile could not be parsed.");

    public void SaveSerialized(string name, string json) => SafeFile.WriteAllText(PathFor(name), json);

    public bool Exists(string name) => File.Exists(PathFor(name));

    /// <summary>"name", or "name 2", "name 3"... - the first that isn't already a saved profile.</summary>
    public string UniqueName(string name)
    {
        if (!Exists(name)) return name;
        var number = 2;
        while (Exists($"{name} {number}")) number++;
        return $"{name} {number}";
    }

    /// <summary>Renames a saved profile (its file and the name stored inside it). A change of
    /// capitals only is fine too - on Windows that's the same file, so it's rewritten in place
    /// rather than deleted afterward.</summary>
    public void Rename(string oldName, string newName)
    {
        var profile = Load(oldName);
        profile.Name = newName;
        var samePath = string.Equals(PathFor(oldName), PathFor(newName), StringComparison.OrdinalIgnoreCase);
        if (samePath)
        {
            // Rename the file in place to the new spelling, then update the name inside it - the
            // profile is never missing from disk, even if the write fails.
            var json = Serialize(profile);
            File.Move(PathFor(oldName), PathFor(newName));
            SaveSerialized(newName, json);
            return;
        }
        Save(profile);
        File.Delete(PathFor(oldName)); // just the file - Delete would take the backups with it

        // Its backups go with it (merged in, should the new name have a folder already).
        var oldBackups = BackupFolderFor(oldName);
        var newBackups = BackupFolderFor(newName);
        if (!Directory.Exists(oldBackups) || string.Equals(oldBackups, newBackups, StringComparison.OrdinalIgnoreCase)) return;
        if (!Directory.Exists(newBackups))
        {
            Directory.Move(oldBackups, newBackups);
            return;
        }
        foreach (var file in Directory.EnumerateFiles(oldBackups, "*.json"))
        {
            var target = Path.Combine(newBackups, Path.GetFileName(file));
            if (!File.Exists(target)) File.Move(file, target);
        }
        Directory.Delete(oldBackups, recursive: true);
    }

    // ---- Backups: earlier versions of each profile, kept in Backups\<name>\ ----

    private const string BackupTimeFormat = "yyyy-MM-dd HH-mm-ss";

    public string BackupsDirectory => Path.Combine(ProfilesDirectory, "Backups");

    /// <summary>Copies the profile's file as it is now into its backups, unless the newest backup is
    /// less than minimumGap old (so steady autosaving doesn't fill the folder with near-copies), then
    /// drops the oldest beyond keep. Returns true if it made one.</summary>
    public bool BackUpIfDue(string name, TimeSpan minimumGap, int keep = 30, DateTime? now = null)
    {
        var source = PathFor(name);
        if (!File.Exists(source)) return false;
        var time = now ?? DateTime.Now;
        var existing = ListBackups(name);
        // A newest backup "in the future" means the clock went back (e.g. daylight saving ended):
        // don't wait for real time to catch up with it.
        if (existing.Count > 0 && time >= existing[0].Time && time - existing[0].Time < minimumGap) return false;

        var folder = BackupFolderFor(name);
        Directory.CreateDirectory(folder);
        File.Copy(source, Path.Combine(folder, time.ToString(BackupTimeFormat, CultureInfo.InvariantCulture) + ".json"), overwrite: true);
        foreach (var old in ListBackups(name).Skip(keep)) File.Delete(old.Path);
        return true;
    }

    /// <summary>A profile's backups, newest first.</summary>
    public IReadOnlyList<ProfileBackup> ListBackups(string name)
    {
        var folder = BackupFolderFor(name);
        if (!Directory.Exists(folder)) return [];
        var backups = new List<ProfileBackup>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), BackupTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                backups.Add(new ProfileBackup(file, time, new FileInfo(file).Length));
            }
        }
        return backups.OrderByDescending(b => b.Time).ToList();
    }

    /// <summary>Puts a backup back as the named profile's saved file - after backing up what's
    /// there now, so restoring can itself be undone from the list.</summary>
    public Profile RestoreBackup(string name, ProfileBackup backup)
    {
        var profile = LoadFromFile(backup.Path);
        profile.Name = name;
        BackUpIfDue(name, TimeSpan.Zero);
        Save(profile);
        return profile;
    }

    private string BackupFolderFor(string name)
    {
        var folder = Path.GetFullPath(Path.Combine(BackupsDirectory, SanitizeFolderName(name)));
        // Belt and braces: never hand out a folder that isn't strictly inside Backups.
        var root = Path.GetFullPath(BackupsDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!folder.StartsWith(root, StringComparison.OrdinalIgnoreCase) || folder.Length <= root.Length)
            throw new InvalidOperationException($"'{name}' can't be used as a profile name.");
        return folder;
    }

    /// <summary>True if both names map to the same profile file (e.g. they differ only in capitals).</summary>
    public bool IsSameProfile(string a, string b) => string.Equals(PathFor(a), PathFor(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Deletes the profile and its backups, so a new profile given the same name later
    /// doesn't inherit them.</summary>
    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
        var backups = BackupFolderFor(name);
        if (Directory.Exists(backups)) Directory.Delete(backups, recursive: true);
    }

    /// <summary>Loads a profile from an arbitrary file path (as opposed to Load(name), which only
    /// looks inside ProfilesDirectory) - for importing a profile someone shared, or restoring a
    /// backup from anywhere on disk.</summary>
    public Profile LoadFromFile(string path)
    {
        if (new FileInfo(path).Length > MaxProfileFileBytes)
            throw new InvalidDataException($"'{path}' is too big to be a profile (over {MaxProfileFileBytes / (1024 * 1024)} MB).");
        var json = File.ReadAllText(path);
        return Parse(json, $"'{path}' could not be parsed as a profile.");
    }

    /// <summary>Reads a profile's JSON, then repairs what a damaged or hand-edited file can leave
    /// behind (see Repair). Throws JsonException or InvalidDataException if it isn't a profile.</summary>
    private static Profile Parse(string json, string error)
    {
        var profile = JsonSerializer.Deserialize<Profile>(json, JsonOptions) ?? throw new InvalidDataException(error);
        Repair(profile);
        return profile;
    }

    /// <summary>Makes a profile read from a file safe to use: missing lists become empty, empty
    /// entries and mappings with no input or output are dropped, and calibration numbers are kept
    /// in range (a dead zone of 1 or a curve of 0 would turn an axis into nonsense).</summary>
    public static void Repair(Profile profile)
    {
        profile.Name ??= "";
        profile.Bindings = Clean(profile.Bindings).Where(b => b.Source is not null && b.Target is not null).ToList();
        profile.KeyBindings = Clean(profile.KeyBindings).Where(k => k.Source is not null).ToList();
        foreach (var keyBinding in profile.KeyBindings)
            keyBinding.Sequence?.RemoveAll(step => step is null || step.Keys is null);
        profile.AxisCalibrations = Clean(profile.AxisCalibrations).Where(c => c.Calibration is not null).ToList();
        foreach (var entry in profile.AxisCalibrations)
        {
            var c = entry.Calibration;
            c.DeadZone = double.IsFinite(c.DeadZone) ? Math.Clamp(c.DeadZone, 0, 0.95) : 0;
            c.Curve = double.IsFinite(c.Curve) ? Math.Clamp(c.Curve, 0.1, 10) : 1;
        }
        profile.InputLabels = Clean(profile.InputLabels).Where(l => l.Label is not null).ToList();
        profile.DeviceLabels ??= [];
        foreach (var key in profile.DeviceLabels.Where(p => p.Value is null).Select(p => p.Key).ToList()) profile.DeviceLabels.Remove(key);
        profile.ExcludedDeviceGuids ??= [];
        profile.DeviceOrder ??= [];
        profile.ExcludedControls = Clean(profile.ExcludedControls);
        profile.KnownRawInputDeviceGuids ??= [];
        profile.DeviceIdentities = Clean(profile.DeviceIdentities)
            .Where(d => !string.IsNullOrEmpty(d.Model) && !string.IsNullOrEmpty(d.Path)).ToList();
        profile.RawInputLearnedKeys = Clean(profile.RawInputLearnedKeys);
        profile.AxisModes = Clean(profile.AxisModes);
        // Key pictures go to the panel byte for byte, so only keep ones that are small JPEGs like
        // the ones ClaudFlight makes - not whatever a shared file happens to hold.
        profile.ButtonImages = Clean(profile.ButtonImages);
        foreach (var image in profile.ButtonImages)
        {
            if (!IsKeyPicture(image.Jpeg)) image.Jpeg = null;
            if (!IsKeyPicture(image.PressedJpeg)) image.PressedJpeg = null;
        }
        profile.ButtonImages.RemoveAll(i => i.Jpeg is null && i.PressedJpeg is null);
        profile.LayoutPages = Clean(profile.LayoutPages);
        foreach (var page in profile.LayoutPages)
        {
            page.Name ??= "Layout";
            page.Markers = Clean(page.Markers);
            page.Texts = Clean(page.Texts);
            foreach (var text in page.Texts) text.Text ??= "";
        }
        profile.KeyScreenSettings = Clean(profile.KeyScreenSettings);
        profile.Modes = Clean(profile.Modes).Where(m => !string.IsNullOrWhiteSpace(m.Name)).ToList();
        profile.TouchPanels = Clean(profile.TouchPanels);
        foreach (var panel in profile.TouchPanels) panel.Repair();
        profile.TouchPanels = profile.TouchPanels.DistinctBy(p => p.Id).ToList();
    }

    /// <summary>A copy of the profile with every device's settings moved to another device ID, for
    /// each From -> To in moves: names, calibration, renames, mappings, modes, layout markers,
    /// pictures - everything that names a device, including anything added to profiles later.
    /// moves must take as many IDs as it gives (a swap or a cycle, as DeviceMatcher makes), so
    /// no device's settings land on top of another's.</summary>
    public static Profile WithDevicesMoved(Profile profile, IReadOnlyDictionary<Guid, Guid> moves)
    {
        if (!moves.Keys.ToHashSet().SetEquals(moves.Values) || moves.Values.Distinct().Count() != moves.Count)
            throw new ArgumentException("Device moves must swap IDs, not merge them.", nameof(moves));

        var moved = MoveIds(JsonSerializer.SerializeToNode(profile, JsonOptions), moves);
        var result = moved.Deserialize<Profile>(JsonOptions) ?? throw new InvalidDataException("The profile could not be copied.");
        Repair(result);
        return result;
    }

    /// <summary>Copies a JSON tree, replacing each device ID in moves wherever it appears as a value
    /// or as a key (DeviceLabels is keyed by device).</summary>
    private static JsonNode? MoveIds(JsonNode? node, IReadOnlyDictionary<Guid, Guid> moves)
    {
        string Move(string text) =>
            Guid.TryParseExact(text, "D", out var id) && moves.TryGetValue(id, out var to) ? to.ToString("D") : text;

        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (key, value) in obj) copy[Move(key)] = MoveIds(value, moves);
                return copy;
            case JsonArray array:
                var items = new JsonArray();
                foreach (var item in array) items.Add(MoveIds(item, moves));
                return items;
            case JsonValue value when value.TryGetValue<string>(out var text):
                return JsonValue.Create(Move(text));
            default:
                return node?.DeepClone();
        }
    }

    private static List<T> Clean<T>(List<T>? list) where T : class => list is null ? [] : list.Where(item => item is not null).ToList();

    /// <summary>The most a key picture may take. ClaudFlight's own are a few kilobytes.</summary>
    public const int MaxKeyPictureBytes = 128 * 1024;

    /// <summary>The most a profile file may take before it's refused rather than read.</summary>
    public const long MaxProfileFileBytes = 64L * 1024 * 1024;

    private static bool IsKeyPicture(byte[]? jpeg) =>
        jpeg is { Length: > 3 and <= MaxKeyPictureBytes } && jpeg[0] == 0xFF && jpeg[1] == 0xD8 && jpeg[2] == 0xFF;

    /// <summary>Saves a profile to an arbitrary file path (as opposed to Save(profile), which only
    /// writes inside ProfilesDirectory) - for exporting a profile to share or back up.</summary>
    public void SaveToFile(Profile profile, string path)
    {
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        SafeFile.WriteAllText(path, json);
    }

    private string PathFor(string name) => Path.Combine(ProfilesDirectory, $"{SanitizeFileName(name)}.json");

    /// <summary>Why a profile (or, with what = "preset", a device preset) can't be called this,
    /// or null if it can.</summary>
    public static string? NameProblem(string name, string what = "profile")
    {
        if (string.IsNullOrWhiteSpace(name)) return $"Type a name for the {what}.";
        if (name != name.Trim()) return $"A {what} name can't start or end with a space.";
        if (name.EndsWith('.')) return $"A {what} name can't end with a dot.";
        if (name.Length > 100) return "That name is too long - keep it under 100 characters.";
        if (IsReservedDeviceName(name)) return $"Windows keeps the name '{name}' for itself - pick another.";
        return null;
    }

    internal static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return IsReservedDeviceName(safe) ? "_" + safe : safe;
    }

    /// <summary>The name of a profile's backups folder. Windows drops dots and spaces from the end
    /// of a folder name, and "." and ".." mean "this folder" and "the folder above", so those are
    /// swapped for underscores - otherwise a profile called ".." would have the whole profiles
    /// folder as its backups folder, and deleting it would delete every profile.</summary>
    private static string SanitizeFolderName(string name)
    {
        var safe = SanitizeFileName(name);
        var trimmed = safe.TrimEnd('.', ' ');
        return trimmed + new string('_', safe.Length - trimmed.Length);
    }

    /// <summary>CON, PRN, AUX, NUL, COM1-9 and LPT1-9 (with or without an extension) are device
    /// names on Windows, not files.</summary>
    private static bool IsReservedDeviceName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '1' and <= '9';
    }
}
