using ClaudFlight.Core.Keyboard;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.Profiles;
using ClaudFlight.Core.XKeys;
using Xunit;

namespace ClaudFlight.Tests;

/// <summary>The fixes from the whole-app bug and security review.</summary>
public sealed class SafetyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ClaudFlightTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Deleting_a_profile_called_dot_dot_leaves_the_others_alone()
    {
        var store = new ProfileStore(_dir);
        store.Save(new Profile { Name = "Keep me" });
        store.BackUpIfDue("Keep me", TimeSpan.Zero);
        store.Save(new Profile { Name = ".." });
        store.BackUpIfDue("..", TimeSpan.Zero);
        store.Save(new Profile { Name = "." });
        store.BackUpIfDue(".", TimeSpan.Zero);

        store.Delete("..");
        store.Delete(".");

        Assert.True(store.Exists("Keep me"));
        Assert.Single(store.ListBackups("Keep me"));
        Assert.False(store.Exists(".."));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("Hornet.")]
    [InlineData(" spaced")]
    [InlineData("CON")]
    [InlineData("com1")]
    [InlineData("")]
    public void Names_Windows_cant_store_safely_are_refused(string name) => Assert.NotNull(ProfileStore.NameProblem(name));

    [Theory]
    [InlineData("Hornet")]
    [InlineData("F/A-18 v2.1")]
    [InlineData("Console")]
    public void Ordinary_names_are_fine(string name) => Assert.Null(ProfileStore.NameProblem(name));

    [Fact]
    public void A_damaged_profile_file_is_repaired_instead_of_crashing_the_engine()
    {
        const string json = """
            { "Name": "Broken", "Bindings": [ null, { "Source": null, "Target": null } ], "KeyBindings": null,
              "AxisCalibrations": [ { "DeviceGuid": "00000000-0000-0000-0000-000000000001", "Axis": 0,
                                      "Calibration": { "DeadZone": 1, "Curve": 0 } } ],
              "DeviceLabels": null, "Modes": [ null, { "Name": null } ], "LayoutPages": [ { "Markers": null, "Texts": [ { "Text": null } ] } ] }
            """;
        var profile = new ProfileStore(_dir).Deserialize(json);

        Assert.Empty(profile.Bindings);
        Assert.Empty(profile.KeyBindings);
        Assert.Empty(profile.Modes);
        Assert.NotNull(profile.DeviceLabels);
        Assert.Equal("", profile.LayoutPages[0].Texts[0].Text);
        var calibration = profile.AxisCalibrations[0].Calibration;
        Assert.True(calibration.DeadZone < 1);
        Assert.True(double.IsFinite(calibration.Normalize(500)));

        var rig = new Rig();
        rig.Engine.LoadProfile(profile);
        rig.Tick();
    }

    [Fact]
    public void Only_small_JPEG_key_pictures_survive_loading()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
        var profile = new Profile
        {
            Name = "Pictures",
            ButtonImages =
            [
                new ButtonImageEntry { DeviceGuid = Guid.NewGuid(), ButtonIndex = 0, Jpeg = jpeg, PressedJpeg = [1, 2, 3, 4, 5] },
                new ButtonImageEntry { DeviceGuid = Guid.NewGuid(), ButtonIndex = 1, Jpeg = [0x4D, 0x5A, 0x90, 0x00] },
                new ButtonImageEntry { DeviceGuid = Guid.NewGuid(), ButtonIndex = 2, Jpeg = [0xFF, 0xD8, 0xFF, .. new byte[ProfileStore.MaxKeyPictureBytes]] },
            ],
        };

        ProfileStore.Repair(profile);

        var kept = Assert.Single(profile.ButtonImages);
        Assert.Equal(jpeg, kept.Jpeg);
        Assert.Null(kept.PressedJpeg);
    }

    [Fact]
    public void A_profile_file_too_big_to_be_real_is_refused_without_reading_it()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "huge.json");
        using (var file = File.Create(path)) file.SetLength(ProfileStore.MaxProfileFileBytes + 1);

        Assert.Throws<InvalidDataException>(() => new ProfileStore(_dir).LoadFromFile(path));
    }

    [Fact]
    public void A_damaged_settings_file_is_kept_and_reported()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{ \"LastProfileName\": \"Hor");
        var store = new AppSettingsStore(_dir);

        var settings = store.Load();

        Assert.Null(settings.LastProfileName);
        Assert.NotNull(store.LoadProblem);
        Assert.True(File.Exists(Path.Combine(_dir, "settings.json.damaged")));
    }

    [Fact]
    public void Saves_leave_no_temporary_file_behind()
    {
        var store = new ProfileStore(_dir);
        store.Save(new Profile { Name = "A" });
        store.Save(new Profile { Name = "A", DeviceOrder = [Guid.NewGuid()] });

        Assert.Single(store.Load("A").DeviceOrder);
        Assert.Equal(["A.json"], Directory.GetFiles(_dir).Select(Path.GetFileName).ToList());
    }

    [Fact]
    public void Ctrl_Escape_is_never_pressed_even_from_two_mappings()
    {
        var rig = new Rig { Engine = { KeyboardInjectionEnabled = true } };
        // One mapping holds Ctrl while the button is down, another taps Escape on the same button.
        rig.Profile.KeyBindings.Add(new KeyBinding { Source = rig.Button(0), VirtualKeyCode = 0xA2, HoldWhilePressed = true });
        rig.Profile.KeyBindings.Add(new KeyBinding { Source = rig.Button(0), VirtualKeyCode = 0x1B, HoldWhilePressed = false });
        rig.Load();
        rig.Tick();

        rig.Device.Buttons[0] = true;
        rig.Tick();
        rig.Device.Buttons[0] = false;
        rig.Tick();

        Assert.Contains("+162", rig.Keys.Events);
        Assert.DoesNotContain("+27", rig.Keys.Events);
        Assert.DoesNotContain("-27", rig.Keys.Events);
    }

    [Fact]
    public void A_sequence_with_Ctrl_Escape_is_refused_when_typed() =>
        Assert.Null(KeySequenceText.Parse("Ctrl+Esc, C, M, D, Enter", out _));

    [Fact]
    public void Escape_on_its_own_still_works()
    {
        var rig = new Rig { Engine = { KeyboardInjectionEnabled = true } };
        rig.Profile.KeyBindings.Add(new KeyBinding { Source = rig.Button(0), VirtualKeyCode = 0x1B, HoldWhilePressed = false });
        rig.Load();
        rig.Tick();
        rig.Device.Buttons[0] = true;
        rig.Tick();

        Assert.Equal(["+27", "-27"], rig.Keys.Events);
    }

    [Fact]
    public void A_raw_X_keys_key_doesnt_keep_the_pads_own_layer_2_flag()
    {
        // Flag 0x41 (repeat + light) plus the pad's own 0x08: kept as Raw, without the 0x08.
        var setting = XKeysLayout.Decode(0x00, [0x00, 0x49, 0x00, 0x01, 0x00, 0x04], 1);

        Assert.Equal(XKeysAction.Raw, setting.Action);
        Assert.StartsWith("41 ", setting.RawHex);
    }
}
