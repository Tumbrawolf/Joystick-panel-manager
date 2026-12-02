using ClaudFlight.Core.XKeys;

namespace ClaudFlight.Tests;

public class XKeysTests
{
    private static byte[] Bytes(string hex) => hex.Split(' ').Select(h => Convert.ToByte(h, 16)).ToArray();

    [Fact]
    public void Labels_follow_rows_and_columns()
    {
        Assert.Equal("A1", XKeysLayout.Label(0x00));
        Assert.Equal("E1", XKeysLayout.Label(0x04));
        Assert.Equal("A2", XKeysLayout.Label(0x08));
        Assert.Equal("E4", XKeysLayout.Label(0x1C));
        Assert.Equal(20, XKeysLayout.KeyIds.Select(XKeysLayout.Label).Distinct().Count());
    }

    [Fact]
    public void Original_layout_encodes_to_what_the_pad_came_with()
    {
        // Read off a real pad: key A1 types "a" then "1".
        var a1 = XKeysLayout.Original()[0];
        Assert.Equal(Bytes("00 00 00 06 00 04 FE 04 1E FE 1E"), XKeysLayout.Encode(a1, out var error));
        Assert.Null(error);
        var c4 = XKeysLayout.Original().Single(k => k.Id == 0x1A && k.Layer == 1);
        Assert.Equal(Bytes("1A 00 00 06 00 06 FE 06 21 FE 21"), XKeysLayout.Encode(c4, out _));
    }

    [Fact]
    public void Hold_presses_on_the_way_down_and_lets_go_on_the_way_up()
    {
        // Matches the held "a" that was written to and verified on a real pad.
        var key = new XKeysKeySetting { Id = 0x00, Action = XKeysAction.Hold, Text = "A" };
        Assert.Equal(Bytes("00 00 00 01 02 04 FE 04"), XKeysLayout.Encode(key, out _));

        var combo = new XKeysKeySetting { Id = 0x09, Action = XKeysAction.Hold, Text = "Ctrl+Shift+F" };
        Assert.Equal(Bytes("09 00 00 03 06 F0 F1 09 FE 09 FE F1 FE F0"), XKeysLayout.Encode(combo, out _));
    }

    [Fact]
    public void Type_sequences_include_delays_in_hundredths()
    {
        var key = new XKeysKeySetting { Id = 0x01, Action = XKeysAction.Type, Text = "Ctrl+L, wait 3000, Enter" };
        var data = XKeysLayout.Encode(key, out var error);
        Assert.Null(error);
        // Ctrl down, L down, L up, Ctrl up, 2.55 s + 0.45 s, Enter down, Enter up.
        Assert.Equal(Bytes("01 00 00 0D 00 F0 0F FE 0F FE F0 FD FF FD 2D 28 FE 28"), data);
    }

    [Theory]
    [InlineData(XKeysAction.Hold, "F")]
    [InlineData(XKeysAction.Hold, "Ctrl+Alt+Delete")]
    [InlineData(XKeysAction.Hold, "Right Ctrl+Pause")]
    [InlineData(XKeysAction.Type, "G, wait 200, Ctrl+L, Enter")]
    [InlineData(XKeysAction.Type, "A, 1")]
    [InlineData(XKeysAction.Hold, "Scroll Lock")]
    public void Settings_survive_a_round_trip_through_the_pad(XKeysAction action, string text)
    {
        var key = new XKeysKeySetting { Id = 0x12, Action = action, Text = text };
        var data = XKeysLayout.Encode(key, out var error);
        Assert.Null(error);

        var back = XKeysLayout.Decode(0x12, data!);
        Assert.Equal(action, back.Action);
        Assert.Equal(XKeysLayout.Encode(back, out _), data);
    }

    [Fact]
    public void Unsupported_keys_are_refused_with_a_reason()
    {
        var key = new XKeysKeySetting { Id = 0, Action = XKeysAction.Hold, Text = "F13" };
        Assert.Null(XKeysLayout.Encode(key, out var error));
        Assert.Contains("F12", error);

        key = new XKeysKeySetting { Id = 0, Action = XKeysAction.Hold, Text = "A, B" };
        Assert.Null(XKeysLayout.Encode(key, out error));
        Assert.Contains("Type", error);

        key = new XKeysKeySetting { Id = 0, Action = XKeysAction.Type, Text = string.Join(", ", Enumerable.Repeat("Ctrl+Shift+A", 30)) };
        Assert.Null(XKeysLayout.Encode(key, out error));
        Assert.Contains("too long", error);
    }

    [Fact]
    public void Nothing_and_blank_keys()
    {
        Assert.Empty(XKeysLayout.Encode(new XKeysKeySetting { Id = 3 }, out _)!);
        Assert.Equal(XKeysAction.Nothing, XKeysLayout.Decode(3, []).Action);
    }

    [Fact]
    public void Codes_it_cannot_show_are_kept_byte_for_byte()
    {
        // A layer-shift flag, and a numpad Enter (no key of its own in ClaudFlight).
        foreach (var data in new[] { Bytes("02 02 00 01 02 04 FE 04"), Bytes("02 00 00 01 02 58 FE 58") })
        {
            var key = XKeysLayout.Decode(2, data);
            Assert.Equal(XKeysAction.Raw, key.Action);
            Assert.Equal(data, XKeysLayout.Encode(key, out _));
        }
    }

    [Fact]
    public void Backups_read_back_into_the_same_settings()
    {
        var keys = XKeysLayout.Original();
        keys[0] = new XKeysKeySetting { Id = 0, Action = XKeysAction.Hold, Text = "A" };
        keys[5] = new XKeysKeySetting { Id = 0x08 };
        keys[XKeysLayout.Index(0x1C, 1)] = new XKeysKeySetting { Id = 0x1C, Action = XKeysAction.ShiftLayer };
        keys[XKeysLayout.Index(0x09, 2)] = new XKeysKeySetting { Id = 0x09, Layer = 2, Action = XKeysAction.Hold, Text = "Ctrl+F" };
        Dictionary<int, byte[]> Stored(int layer) => keys.Where(k => k.Layer == layer).ToDictionary(k => k.Id, k => XKeysLayout.Encode(k, out _)!);

        var text = XKeysLayout.FormatBackup(Bytes("00 08 12 01 04 10 00"), Stored(1), Stored(2));
        var back = XKeysLayout.ParseBackup(text);

        Assert.NotNull(back);
        // Same keys, stored the same way ("Ctrl" reads back under its full name, "Left Ctrl").
        Assert.Equal(keys.Select(k => (k.Id, k.Layer, k.Action)), back.Select(k => (k.Id, k.Layer, k.Action)));
        Assert.Equal(keys.Select(k => XKeysLayout.Encode(k, out _)), back.Select(k => XKeysLayout.Encode(k, out _)));
        Assert.Null(XKeysLayout.ParseBackup("not a backup"));
    }

    [Fact]
    public void Reads_the_backup_taken_from_the_real_pad()
    {
        const string text = "G {00 08 12 01 04 10 00}\nL1\n00 {00 00 06 00 04 FE 04 1E FE 1E}\n1C {00 00 06 00 08 FE 08 21 FE 21}\nL2\n00 (empty, 0 bytes)\n";
        var keys = XKeysLayout.ParseBackup(text)!;
        Assert.Equal("Type A, 1", XKeysLayout.Describe(keys[0]));
        Assert.Equal("Type E, 4", XKeysLayout.Describe(keys[XKeysLayout.Index(0x1C, 1)]));
        Assert.Equal(XKeysAction.Nothing, keys[^1].Action);
        Assert.Equal(XKeysAction.Nothing, keys[1].Action);
    }

    [Fact]
    public void Layer_keys_are_stored_as_a_flag_and_FF()
    {
        // As in P.I.'s XKP file format document: "1C {04 FF}" is a toggle key.
        var shift = new XKeysKeySetting { Id = 0x1C, Action = XKeysAction.ShiftLayer };
        Assert.Equal(Bytes("1C 02 FF"), XKeysLayout.Encode(shift, out _));
        var toggle = new XKeysKeySetting { Id = 0x1C, Action = XKeysAction.ToggleLayer };
        Assert.Equal(Bytes("1C 04 FF"), XKeysLayout.Encode(toggle, out _));

        Assert.Equal(XKeysAction.ShiftLayer, XKeysLayout.Decode(0x1C, Bytes("1C 02 FF")).Action);
        Assert.Equal(XKeysAction.ToggleLayer, XKeysLayout.Decode(0x1C, Bytes("1C 04 FF")).Action);
        // A repeating key keeps its flag, so it's left as it is.
        Assert.Equal(XKeysAction.Raw, XKeysLayout.Decode(0x1C, Bytes("1C 01 00 01 02 04 FE 04")).Action);
    }

    [Fact]
    public void A_layer_key_has_nothing_on_layer_2()
    {
        var keys = XKeysLayout.Empty();
        keys[XKeysLayout.Index(0x00, 1)] = new XKeysKeySetting { Id = 0x00, Action = XKeysAction.ShiftLayer };
        var onLayer2 = new XKeysKeySetting { Id = 0x00, Layer = 2, Action = XKeysAction.Hold, Text = "F" };
        keys[XKeysLayout.Index(0x00, 2)] = onLayer2;
        Assert.Contains("switches layers", XKeysLayout.Problem(onLayer2, keys));

        onLayer2.Action = XKeysAction.Nothing;
        Assert.Null(XKeysLayout.Problem(onLayer2, keys));

        var layerKeyOnLayer2 = new XKeysKeySetting { Id = 0x01, Layer = 2, Action = XKeysAction.ToggleLayer };
        Assert.Null(XKeysLayout.Encode(layerKeyOnLayer2, out var error));
        Assert.Contains("layer-1", error);
    }

    [Fact]
    public void Old_settings_with_layer_1_only_still_load()
    {
        var saved = System.Text.Json.JsonSerializer.Deserialize<XKeysKeySetting>("""{"Id":9,"Action":1,"Text":"Ctrl+Shift+F","RawHex":null}""")!;
        Assert.Equal(1, saved.Layer);
        Assert.Equal(XKeysAction.Hold, saved.Action);
    }

    [Fact]
    public void The_pads_own_layer_2_marker_is_ignored()
    {
        // Read off a real pad after writing a layer-2 key to A1: its layer-1 key gained flag 08.
        var read = Bytes("00 08 00 01 02 04 FE 04");
        Assert.Equal("Hold A", XKeysLayout.Describe(XKeysLayout.Decode(0x00, read, 1)));
        Assert.True(XKeysLayout.ReadsBackAs(Bytes("00 00 00 01 02 04 FE 04"), read));
        Assert.False(XKeysLayout.ReadsBackAs(Bytes("00 00 00 01 02 05 FE 05"), read));

        Assert.True(XKeysLayout.IsLayerKeyData(Bytes("1C 02 FF")));
        Assert.False(XKeysLayout.IsLayerKeyData(Bytes("1C 00 FF")));
    }

    [Fact]
    public void Game_safe_keys_are_all_different_and_fit_on_the_pad()
    {
        var keys = XKeysLayout.GameSafe();
        var layer1 = keys.Where(k => k.Layer == 1).ToList();
        Assert.All(layer1, k => Assert.Null(XKeysLayout.Problem(k, keys)));
        Assert.Equal(20, layer1.Select(k => k.Text).Distinct().Count());
        Assert.All(keys.Where(k => k.Layer == 2), k => Assert.Equal(XKeysAction.Nothing, k.Action));

        Assert.Equal("Ctrl+Alt+Shift+F1", keys[XKeysLayout.Index(0x00, 1)].Text); // A1
        Assert.Equal("Ctrl+Alt+Shift+F2", keys[XKeysLayout.Index(0x08, 1)].Text); // A2
        // Nothing Windows reacts to with Ctrl+Alt (Delete), Alt (F4) or Shift (numpad digits).
        Assert.DoesNotContain(layer1, k => k.Text.EndsWith("+F4") || k.Text.EndsWith("+Delete") || k.Text.Contains("Numpad 1"));
    }
}
