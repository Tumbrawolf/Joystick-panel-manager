using ClaudFlight.Core.Models;
using ClaudFlight.Core.Profiles;

namespace ClaudFlight.Tests;

public class DevicePresetTests
{
    private static readonly Guid Keypad = Guid.NewGuid();
    private static readonly Guid Stick = Guid.NewGuid();

    private static Binding Button(Guid device, int index, int output, string? mode = null, bool shifted = false) => new()
    {
        Source = new InputRef(device, ControlKind.Button, index),
        Target = new OutputRef(1, ControlKind.Button, output),
        ModeName = mode,
        Shifted = shifted,
    };

    private static Profile TwoDevices() => new()
    {
        DeviceLabels = { [Keypad] = "Small Keypad", [Stick] = "Stick" },
        Bindings = { Button(Keypad, 0, 1, "Nav"), Button(Stick, 0, 2) },
        KeyBindings = { new KeyBinding { Source = new InputRef(Keypad, ControlKind.Button, 1), VirtualKeyCode = 0x41 } },
        InputLabels = { new InputLabelEntry { DeviceGuid = Keypad, Kind = ControlKind.Button, Index = 0, Label = "Gear" } },
        RawInputLearnedKeys = { new RawInputLearnedKey { DeviceGuid = Keypad, VKey = 0x70 }, new RawInputLearnedKey { DeviceGuid = Keypad, VKey = 0x71 } },
        AxisCalibrations = { new AxisCalibrationEntry { DeviceGuid = Stick, Axis = AxisType.X, Calibration = new AxisCalibration { DeadZone = 0.1 } } },
        ShiftControl = new ShiftControl(Keypad, ControlKind.Button, 5, InputPart.Whole),
        Modes =
        {
            new ModeDefinition { Name = "Nav", SelectedBy = new ShiftControl(Stick, ControlKind.Button, 3, InputPart.Whole) },
            new ModeDefinition { Name = "Combat", SelectedBy = new ShiftControl(Keypad, ControlKind.Button, 4, InputPart.Whole) },
            new ModeDefinition { Name = "Unused" },
        },
    };

    [Fact]
    public void Extract_takes_only_that_devices_settings()
    {
        var slice = DeviceSettings.Extract(TwoDevices(), Keypad);

        Assert.Equal("Small Keypad", slice.DeviceLabels[Keypad]);
        Assert.DoesNotContain(Stick, slice.DeviceLabels.Keys);
        Assert.Equal(Keypad, Assert.Single(slice.Bindings).Source.DeviceGuid);
        Assert.Single(slice.KeyBindings);
        Assert.Equal([0x70, 0x71], slice.RawInputLearnedKeys.Select(k => k.VKey));
        Assert.Empty(slice.AxisCalibrations);
        Assert.Equal(Keypad, slice.ShiftControl!.DeviceGuid);
        // Nav is used by its mappings (but picked on the stick, so no switch comes with it);
        // Combat is picked on the keypad; Unused isn't its at all.
        Assert.Equal(["Nav", "Combat"], slice.Modes.Select(m => m.Name));
        Assert.Null(slice.Modes[0].SelectedBy);
        Assert.Equal(Keypad, slice.Modes[1].SelectedBy!.DeviceGuid);
    }

    [Fact]
    public void Loading_a_preset_replaces_the_devices_settings_under_its_own_id()
    {
        var slice = DeviceSettings.Extract(TwoDevices(), Keypad);
        var otherKeypad = Guid.NewGuid();
        var profile = new Profile
        {
            DeviceLabels = { [otherKeypad] = "Old name", [Stick] = "Stick" },
            Bindings = { Button(otherKeypad, 7, 9), Button(Stick, 0, 2) },
            RawInputLearnedKeys = { new RawInputLearnedKey { DeviceGuid = otherKeypad, VKey = 0x71 } },
        };

        var result = DeviceSettings.Apply(profile, slice, Keypad, otherKeypad).Profile;

        Assert.Equal("Small Keypad", result.DeviceLabels[otherKeypad]);
        Assert.Equal("Stick", result.DeviceLabels[Stick]);
        Assert.Equal(2, result.Bindings.Count); // the old button-7 mapping is gone, the stick's stays
        Assert.Contains(result.Bindings, b => b.Source == new InputRef(otherKeypad, ControlKind.Button, 0) && b.ModeName == "Nav");
        Assert.Contains(result.Bindings, b => b.Source.DeviceGuid == Stick);
        Assert.Equal(otherKeypad, Assert.Single(result.KeyBindings).Source.DeviceGuid);
        Assert.Equal("Gear", Assert.Single(result.InputLabels).Label);
        Assert.Equal([0x70, 0x71], result.RawInputLearnedKeys.Select(k => k.VKey));
        Assert.Equal(otherKeypad, result.ShiftControl!.DeviceGuid);
        Assert.Equal(otherKeypad, result.Modes.Single(m => m.Name == "Combat").SelectedBy!.DeviceGuid);
        Assert.Null(result.Modes.Single(m => m.Name == "Nav").SelectedBy);
        Assert.Equal("Old name", profile.DeviceLabels[otherKeypad]); // the original is untouched
    }

    [Fact]
    public void Loading_keeps_a_shift_control_on_another_device_and_says_so()
    {
        var slice = DeviceSettings.Extract(TwoDevices(), Keypad);
        var profile = new Profile { ShiftControl = new ShiftControl(Stick, ControlKind.Button, 1, InputPart.Whole) };

        var result = DeviceSettings.Apply(profile, slice, Keypad, Keypad);

        Assert.Equal(Stick, result.Profile.ShiftControl!.DeviceGuid);
        Assert.Contains(result.Notes, n => n.Contains("shift"));
    }

    [Fact]
    public void Loading_uses_the_profiles_spelling_of_a_mode_it_already_has()
    {
        var slice = DeviceSettings.Extract(TwoDevices(), Keypad);
        var profile = new Profile { Modes = { new ModeDefinition { Name = "NAV" } } };

        var result = DeviceSettings.Apply(profile, slice, Keypad, Keypad).Profile;

        Assert.Equal("NAV", Assert.Single(result.Bindings).ModeName);
        Assert.Single(result.Modes, m => string.Equals(m.Name, "nav", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Loading_twice_does_not_double_the_mappings()
    {
        var slice = DeviceSettings.Extract(TwoDevices(), Keypad);
        var once = DeviceSettings.Apply(new Profile(), slice, Keypad, Stick).Profile;
        var twice = DeviceSettings.Apply(once, slice, Keypad, Stick).Profile;

        Assert.Equal(once.Bindings.Count, twice.Bindings.Count);
        Assert.Equal(once.KeyBindings.Count, twice.KeyBindings.Count);
    }

    [Fact]
    public void A_keypad_preset_keeps_the_keypads_numbering_when_it_has_none()
    {
        var slice = DeviceSettings.Extract(TwoDevices(), Stick); // a stick has no learned keys
        var profile = new Profile { RawInputLearnedKeys = { new RawInputLearnedKey { DeviceGuid = Keypad, VKey = 0x41 } } };

        var result = DeviceSettings.Apply(profile, slice, Stick, Keypad).Profile;

        Assert.Equal(0x41, Assert.Single(result.RawInputLearnedKeys).VKey);
    }

    [Fact]
    public void Presets_save_list_and_delete()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ClaudFlightPresetTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DevicePresetStore(folder);
            store.Save(new DevicePreset { Name = "DCS keypad", DeviceGuid = Keypad, Model = "Keyboard|X", Settings = DeviceSettings.Extract(TwoDevices(), Keypad) });
            File.WriteAllText(Path.Combine(folder, "broken.json"), "{ not json");

            var preset = Assert.Single(store.LoadAll());
            Assert.Equal(("DCS keypad", Keypad, "Keyboard|X"), (preset.Name, preset.DeviceGuid, preset.Model));
            Assert.Equal(2, DeviceSettings.MappingCount(preset.Settings));
            Assert.True(store.Exists("dcs KEYPAD"));

            store.Delete("DCS keypad");
            Assert.Empty(store.LoadAll());
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
