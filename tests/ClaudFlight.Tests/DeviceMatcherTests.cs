using ClaudFlight.Core.Devices;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.Profiles;

namespace ClaudFlight.Tests;

public class DeviceMatcherTests
{
    private const string Stick = "DirectInput|VID_044F&PID_B10A";
    private const string Keypad = "Keyboard|VID_1189&PID_8890&MI_00";

    private static readonly Guid Slot0 = Guid.NewGuid();
    private static readonly Guid Slot1 = Guid.NewGuid();

    private static DeviceIdentity Saved(Guid guid, string model, string path) => new() { DeviceGuid = guid, Model = model, Path = path };

    [Fact]
    public void Reads_the_model_from_a_device_path()
    {
        var device = AttachedDevice.Create("Keyboard", Slot0, @"\\?\HID#VID_1189&PID_8890&MI_00#8&abc&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}");
        Assert.Equal(Keypad, device.Model);
    }

    [Fact]
    public void Swaps_settings_back_when_identical_sticks_swap_ids()
    {
        // Right (with a serial) was slot 0, Left was slot 1; Windows now numbers them the other way.
        var known = new[] { Saved(Slot0, Stick, "right"), Saved(Slot1, Stick, "left-port1") };
        var attached = new[] { new AttachedDevice(Slot1, Stick, "right"), new AttachedDevice(Slot0, Stick, "left-port1") };

        var match = DeviceMatcher.Match(attached, known);

        Assert.Equal(Slot1, match.Moves[Slot0]);
        Assert.Equal(Slot0, match.Moves[Slot1]);
    }

    [Fact]
    public void Works_out_the_other_stick_when_one_moved_port()
    {
        // The stick without a serial is on a new port, so only the other one is known by path.
        var known = new[] { Saved(Slot0, Stick, "right"), Saved(Slot1, Stick, "left-port1") };
        var attached = new[] { new AttachedDevice(Slot1, Stick, "right"), new AttachedDevice(Slot0, Stick, "left-port2") };

        var match = DeviceMatcher.Match(attached, known);

        Assert.Equal(2, match.Moves.Count);
        Assert.Equal(Slot1, match.Moves[Slot0]);
        Assert.Equal(Slot0, match.Moves[Slot1]);
    }

    [Fact]
    public void Leaves_a_single_stick_alone_on_a_new_port()
    {
        var match = DeviceMatcher.Match([new AttachedDevice(Slot0, Stick, "port2")], [Saved(Slot0, Stick, "port1")]);
        Assert.Empty(match.Moves);
        Assert.Empty(match.Recognised);
    }

    [Fact]
    public void Gives_a_moved_keypad_its_settings_and_keeps_the_new_ids_old_ones()
    {
        var oldId = Guid.NewGuid();
        var newId = Guid.NewGuid();

        var match = DeviceMatcher.Match([new AttachedDevice(newId, Keypad, "port-b")], [Saved(oldId, Keypad, "port-a")]);

        Assert.Equal(newId, match.Moves[oldId]);
        Assert.Equal(oldId, match.Moves[newId]); // whatever was under the new ID isn't overwritten
        Assert.Equal([newId], match.Recognised);
    }

    [Fact]
    public void Gives_the_remaining_stick_its_settings_when_its_twin_is_unplugged()
    {
        // Left alone gets slot 0, which was Right's.
        var known = new[] { Saved(Slot0, Stick, "right"), Saved(Slot1, Stick, "left") };

        var match = DeviceMatcher.Match([new AttachedDevice(Slot0, Stick, "left")], known);

        Assert.Equal(Slot0, match.Moves[Slot1]);
        Assert.Equal(Slot1, match.Moves[Slot0]); // Right's settings wait under slot 1
    }

    [Fact]
    public void Does_not_guess_between_several_possible_devices()
    {
        var known = new[] { Saved(Guid.NewGuid(), Keypad, "a"), Saved(Guid.NewGuid(), Keypad, "b") };
        var attached = new[] { new AttachedDevice(Guid.NewGuid(), Keypad, "c"), new AttachedDevice(Guid.NewGuid(), Keypad, "d") };

        Assert.Empty(DeviceMatcher.Match(attached, known).Moves);
    }

    [Fact]
    public void Never_matches_a_different_model()
    {
        var match = DeviceMatcher.Match([new AttachedDevice(Guid.NewGuid(), Stick, "b")], [Saved(Guid.NewGuid(), Keypad, "a")]);
        Assert.Empty(match.Moves);
    }

    [Fact]
    public void Remembers_one_place_per_device()
    {
        var known = new List<DeviceIdentity> { Saved(Slot0, Stick, "old"), Saved(Slot1, Stick, "new") };

        DeviceMatcher.Remember(known, [new AttachedDevice(Slot0, Stick, "new")]);

        var only = Assert.Single(known);
        Assert.Equal((Slot0, "new"), (only.DeviceGuid, only.Path));
    }

    [Fact]
    public void Moving_settings_carries_everything_that_names_the_device()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var profile = new Profile
        {
            DeviceLabels = { [a] = "Left", [b] = "Right" },
            Bindings = { new Binding { Source = new InputRef(a, ControlKind.Button, 3), Target = new OutputRef(1, ControlKind.Button, 0) } },
            AxisCalibrations = { new AxisCalibrationEntry { DeviceGuid = a, Axis = AxisType.X, Calibration = new AxisCalibration { DeadZone = 0.2 } } },
            DeviceOrder = { b, a },
            ShiftControl = new ShiftControl(a, ControlKind.Button, 1, InputPart.Whole),
            Modes = { new ModeDefinition { Name = "Nav", SelectedBy = new ShiftControl(b, ControlKind.Button, 2, InputPart.Whole) } },
            LayoutPages = { new LayoutPage { Markers = { new LayoutMarker { DeviceGuid = a, Kind = ControlKind.Axis, Index = 0 } } } },
        };

        var moved = ProfileStore.WithDevicesMoved(profile, new Dictionary<Guid, Guid> { [a] = b, [b] = a });

        Assert.Equal("Left", moved.DeviceLabels[b]);
        Assert.Equal("Right", moved.DeviceLabels[a]);
        Assert.Equal(b, moved.Bindings[0].Source.DeviceGuid);
        Assert.Equal((b, 0.2), (moved.AxisCalibrations[0].DeviceGuid, moved.AxisCalibrations[0].Calibration.DeadZone));
        Assert.Equal([a, b], moved.DeviceOrder);
        Assert.Equal(b, moved.ShiftControl!.DeviceGuid);
        Assert.Equal(a, moved.Modes[0].SelectedBy!.DeviceGuid);
        Assert.Equal(b, moved.LayoutPages[0].Markers[0].DeviceGuid);
        Assert.Equal("Left", profile.DeviceLabels[a]); // the original is untouched
    }

    [Fact]
    public void Refuses_moves_that_would_merge_two_devices()
    {
        var moves = new Dictionary<Guid, Guid> { [Guid.NewGuid()] = Slot0 };
        Assert.Throws<ArgumentException>(() => ProfileStore.WithDevicesMoved(new Profile(), moves));
    }

    [Fact]
    public void A_keypad_keeps_its_settings_through_two_port_changes()
    {
        var portA = Guid.NewGuid();
        var portB = Guid.NewGuid();
        var profile = new Profile { DeviceLabels = { [portA] = "Small Keypad" } };
        DeviceMatcher.Remember(profile.DeviceIdentities, [new AttachedDevice(portA, Keypad, "a")]);

        foreach (var (id, path) in new[] { (portB, "b"), (portA, "a") })
        {
            var attached = new[] { new AttachedDevice(id, Keypad, path) };
            var match = DeviceMatcher.Match(attached, profile.DeviceIdentities);
            if (match.Moves.Count > 0) profile = ProfileStore.WithDevicesMoved(profile, match.Moves);
            DeviceMatcher.Remember(profile.DeviceIdentities, attached);

            Assert.Equal("Small Keypad", profile.DeviceLabels.GetValueOrDefault(id));
        }
    }
}
