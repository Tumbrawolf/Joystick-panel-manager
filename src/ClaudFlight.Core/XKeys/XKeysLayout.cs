using System.Globalization;
using System.Text;
using ClaudFlight.Core.Keyboard;
using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.XKeys;

public enum XKeysAction
{
    /// <summary>The key sends nothing.</summary>
    Nothing,

    /// <summary>Presses a key (or combination) when the X-key goes down and lets go when it comes up.</summary>
    Hold,

    /// <summary>Types a sequence of keys when the X-key goes down.</summary>
    Type,

    /// <summary>Something ClaudFlight can't show as keys (e.g. set up in P.I.'s own software): kept as is.</summary>
    Raw,
}

/// <summary>What one X-key is set to send. Text is in KeySequenceText's form ("Ctrl+F",
/// "G, wait 200, Enter"); Raw keys keep their stored bytes in RawHex instead.</summary>
public sealed class XKeysKeySetting
{
    public int Id { get; set; }
    public XKeysAction Action { get; set; }
    public string Text { get; set; } = "";

    /// <summary>Raw only: the bytes stored after the key's id (flags, counts, codes), as hex.</summary>
    public string? RawHex { get; set; }

    public XKeysKeySetting Copy() => new() { Id = Id, Action = Action, Text = Text, RawHex = RawHex };
}

/// <summary>The 20-key X-keys' keys and how each one's setting is stored on the pad: a key's data
/// is [id, flags, press-length (2 bytes, high first), release-length, codes...], where the codes
/// are sent in order when the key goes down (press part) and when it comes up (release part).</summary>
public static class XKeysLayout
{
    /// <summary>Key ids in label order A1, B1 ... E1, A2 ... E4: each column of five is 8 ids apart.</summary>
    public static readonly IReadOnlyList<int> KeyIds = [0x00, 0x01, 0x02, 0x03, 0x04, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x10, 0x11, 0x12, 0x13, 0x14, 0x18, 0x19, 0x1A, 0x1B, 0x1C];

    /// <summary>Most codes ClaudFlight puts on one key (P.I.'s own limit is per key, and not documented).</summary>
    public const int MaxCodesPerKey = 200;

    /// <summary>"A1".."E4": row letter, then column number, as P.I.'s layout labels them.</summary>
    public static string Label(int id) => $"{(char)('A' + (id & 7))}{(id >> 3) + 1}";

    public static int Row(int id) => id & 7;

    public static int Column(int id) => id >> 3;

    public static List<XKeysKeySetting> Empty() => KeyIds.Select(id => new XKeysKeySetting { Id = id }).ToList();

    /// <summary>What the pad came with: each key types its own label, e.g. "a1".</summary>
    public static List<XKeysKeySetting> Original() => KeyIds.Select(id => new XKeysKeySetting
    {
        Id = id,
        Action = XKeysAction.Type,
        Text = $"{(char)('A' + Row(id))}, {Column(id) + 1}",
    }).ToList();

    /// <summary>The bytes to store for a key ([id, ...]), an empty array for a key that sends
    /// nothing, or null with error saying what's wrong.</summary>
    public static byte[]? Encode(XKeysKeySetting key, out string? error)
    {
        error = null;
        switch (key.Action)
        {
            case XKeysAction.Nothing:
                return [];

            case XKeysAction.Raw:
                var raw = ParseHex(key.RawHex ?? "");
                if (raw is null || raw.Length < 4) { error = "The stored codes for this key are damaged."; return null; }
                var payload = new[] { (byte)key.Id }.Concat(raw).ToArray();
                if (CheckLengths(payload) is { } bad) { error = bad; return null; }
                return payload;
        }

        var steps = KeySequenceText.Parse(key.Text, out error);
        if (steps is null) return null;

        var press = new List<byte>();
        var release = new List<byte>();
        if (key.Action == XKeysAction.Hold)
        {
            if (steps.Count != 1 || steps[0].Keys.Count == 0)
            {
                error = "Hold takes one key or combination, like F or Ctrl+F. Use Type for a sequence.";
                return null;
            }
            var codes = Codes(steps[0].Keys, out error);
            if (codes is null) return null;
            press.AddRange(codes);
            for (var i = codes.Count - 1; i >= 0; i--) release.AddRange([XKeysCodes.Release, codes[i]]);
        }
        else
        {
            foreach (var step in steps)
            {
                if (step.Keys.Count == 0)
                {
                    // Delays are in hundredths of a second, at most 255 at a time.
                    var hundredths = (step.WaitMs + 9) / 10;
                    while (hundredths > 0)
                    {
                        var part = Math.Min(hundredths, 255);
                        press.AddRange([XKeysCodes.Delay, (byte)part]);
                        hundredths -= part;
                    }
                    continue;
                }
                var codes = Codes(step.Keys, out error);
                if (codes is null) return null;
                press.AddRange(codes);
                for (var i = codes.Count - 1; i >= 0; i--) press.AddRange([XKeysCodes.Release, codes[i]]);
            }
        }

        if (press.Count + release.Count > MaxCodesPerKey)
        {
            error = $"That's too long for one X-key: it needs {press.Count + release.Count} codes and a key holds at most {MaxCodesPerKey}.";
            return null;
        }
        return [(byte)key.Id, 0, (byte)(press.Count >> 8), (byte)press.Count, (byte)release.Count, .. press, .. release];
    }

    /// <summary>Reads a key's stored bytes ([id, ...], or empty for a key with nothing on it) back
    /// into a setting: Hold or Type when the codes are plain keys, Raw (kept byte for byte) otherwise.</summary>
    public static XKeysKeySetting Decode(int id, byte[] payload)
    {
        if (payload.Length == 0) return new XKeysKeySetting { Id = id };
        var raw = new XKeysKeySetting { Id = id, Action = XKeysAction.Raw, RawHex = Hex(payload.AsSpan(1)) };
        if (payload.Length < 5 || CheckLengths(payload) is not null) return raw;

        var pressLength = (payload[2] << 8) | payload[3];
        var press = payload.AsSpan(5, pressLength).ToArray();
        var release = payload.AsSpan(5 + pressLength).ToArray();
        if (press.Length == 0 && release.Length == 0) return new XKeysKeySetting { Id = id };
        if (payload[1] != 0) return raw; // flags (repeat, layer shift, light) - leave them be

        if (TryDecodeHold(press, release) is { } held)
            return new XKeysKeySetting { Id = id, Action = XKeysAction.Hold, Text = KeySequenceText.Format([held]) };
        if (release.Length == 0 && TryDecodeSequence(press) is { } steps)
            return new XKeysKeySetting { Id = id, Action = XKeysAction.Type, Text = KeySequenceText.Format(steps) };
        return raw;
    }

    /// <summary>Short text for a key's button, e.g. "Hold Ctrl+F".</summary>
    public static string Describe(XKeysKeySetting key) => key.Action switch
    {
        XKeysAction.Hold => $"Hold {key.Text}",
        XKeysAction.Type => $"Type {key.Text}",
        XKeysAction.Raw => "Other (kept as is)",
        _ => "Nothing",
    };

    /// <summary>A pad's contents as text, one key per line, for backups.</summary>
    public static string FormatBackup(byte[] general, IReadOnlyDictionary<int, byte[]> keys)
    {
        var text = new StringBuilder();
        text.AppendLine("X-keys backup (ClaudFlight)");
        text.AppendLine($"G {{{Hex(general)}}}");
        text.AppendLine("L1");
        foreach (var id in KeyIds)
            text.AppendLine(keys.TryGetValue(id, out var data) && data.Length > 0 ? $"{id:X2} {{{Hex(data.AsSpan(1))}}}" : $"{id:X2} {{}}");
        return text.ToString();
    }

    /// <summary>Key settings from a backup made by FormatBackup, or null if it isn't one.</summary>
    public static List<XKeysKeySetting>? ParseBackup(string text)
    {
        var result = Empty();
        var found = false;
        var inLayer1 = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line is "L1" or "L2") { inLayer1 = line == "L1"; continue; }
            if (!inLayer1 || line.Length < 4) continue;
            var open = line.IndexOf('{');
            var close = line.IndexOf('}');
            if (open < 0 || close < open) continue;
            if (!int.TryParse(line[..2], NumberStyles.HexNumber, null, out var id) || !KeyIds.Contains(id)) continue;
            var body = ParseHex(line[(open + 1)..close]);
            if (body is null) return null;
            result[KeyIds.ToList().IndexOf(id)] = Decode(id, body.Length == 0 ? [] : [(byte)id, .. body]);
            found = true;
        }
        return found ? result : null;
    }

    public static string Hex(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder();
        foreach (var b in bytes) text.Append(text.Length == 0 ? "" : " ").Append(b.ToString("X2"));
        return text.ToString();
    }

    private static byte[]? ParseHex(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var bytes = new byte[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!byte.TryParse(parts[i], NumberStyles.HexNumber, null, out bytes[i])) return null;
        return bytes;
    }

    /// <summary>Null if the payload's lengths add up, else what's wrong.</summary>
    private static string? CheckLengths(byte[] payload)
    {
        if (payload.Length < 5) return "The stored codes for this key are damaged.";
        var expected = 5 + ((payload[2] << 8) | payload[3]) + payload[4];
        return payload.Length == expected ? null : "The stored codes for this key are damaged.";
    }

    private static List<byte>? Codes(IEnumerable<int> vkeys, out string? error)
    {
        error = null;
        var codes = new List<byte>();
        foreach (var vkey in vkeys)
        {
            if (!XKeysCodes.TryGetCode(vkey, out var code))
            {
                var name = KeySequenceText.Name(vkey);
                error = vkey is >= 0x7C and <= 0x87
                    ? $"The X-keys can't send {name}: its keyboard mode stops at F12."
                    : $"The X-keys can't send {name}.";
                return null;
            }
            codes.Add(code);
        }
        return codes;
    }

    /// <summary>Press = keys going down, release = the same keys coming up in reverse order.</summary>
    private static KeyStep? TryDecodeHold(byte[] press, byte[] release)
    {
        if (press.Length == 0 || release.Length != press.Length * 2) return null;
        var keys = new List<int>();
        foreach (var code in press)
        {
            if (code is XKeysCodes.Release or XKeysCodes.Delay || !XKeysCodes.TryGetVKey(code, out var vkey)) return null;
            keys.Add(vkey);
        }
        for (var i = 0; i < press.Length; i++)
            if (release[2 * i] != XKeysCodes.Release || release[2 * i + 1] != press[press.Length - 1 - i]) return null;
        return new KeyStep { Keys = keys };
    }

    /// <summary>Codes as steps: keys go down together, then all come up before the next step; delays between steps.</summary>
    private static List<KeyStep>? TryDecodeSequence(byte[] codes)
    {
        var steps = new List<KeyStep>();
        var down = new List<int>();
        var held = new List<int>();
        var releasing = false;
        for (var i = 0; i < codes.Length; i++)
        {
            var code = codes[i];
            if (code == XKeysCodes.Delay)
            {
                if (held.Count > 0 || i + 1 >= codes.Length) return null;
                var ms = codes[++i] * 10;
                if (steps.Count > 0 && steps[^1].Keys.Count == 0) steps[^1] = new KeyStep { WaitMs = steps[^1].WaitMs + ms };
                else steps.Add(new KeyStep { WaitMs = ms });
            }
            else if (code == XKeysCodes.Release)
            {
                if (i + 1 >= codes.Length || !XKeysCodes.TryGetVKey(codes[++i], out var vkey) || !held.Remove(vkey)) return null;
                releasing = true;
                if (held.Count == 0)
                {
                    steps.Add(new KeyStep { Keys = down });
                    down = [];
                    releasing = false;
                }
            }
            else
            {
                if (releasing || !XKeysCodes.TryGetVKey(code, out var vkey) || held.Contains(vkey)) return null;
                held.Add(vkey);
                down.Add(vkey);
            }
        }
        if (held.Count > 0 || steps.Count == 0 || steps.All(s => s.Keys.Count == 0)) return null;
        if (steps.Count(s => s.WaitMs > KeySequenceText.MaxWaitMs) > 0 || steps.Count > KeySequenceText.MaxSteps) return null;
        return steps;
    }
}
