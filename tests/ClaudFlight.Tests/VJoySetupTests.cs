using ClaudFlight.Core.Models;
using ClaudFlight.Core.VJoy;

namespace ClaudFlight.Tests;

public class VJoySetupTests
{
    private static readonly VJoyAxis[] AllAxes = Enum.GetValues<VJoyAxis>();

    private static Profile ProfileWith(params OutputRef[] targets) => new()
    {
        Bindings = targets.Select(t => new Binding { Source = new InputRef(Guid.NewGuid(), ControlKind.Button, 0), Target = t }).ToList(),
    };

    [Fact]
    public void Create_command_lists_axes_buttons_and_hats()
    {
        var setup = new VJoyDeviceSetup(2, true, 64, [VJoyAxis.RotationZ, VJoyAxis.X, VJoyAxis.Slider1], 1);
        Assert.Equal("2 -f -a x rz sl1 -b 64 -s 1", VJoySetupPlan.Create(setup));
    }

    [Fact]
    public void Create_keeps_continuous_hats_and_force_feedback_from_elsewhere()
    {
        var setup = new VJoyDeviceSetup(3, true, 8, [VJoyAxis.X], 0, ContinuousHats: 2, ForceFeedback: true);
        Assert.Equal("3 -f -a x -b 8 -p 2 -e all", VJoySetupPlan.Create(setup));
    }

    [Fact]
    public void Commands_touch_only_changed_devices_and_switch_off_first()
    {
        var current = new List<VJoyDeviceSetup>
        {
            new(1, true, 8, AllAxes, 0),
            new(2, true, 32, AllAxes, 0),
            VJoyDeviceSetup.Off(3),
            new(4, true, 16, [VJoyAxis.X], 0),
        };
        var wanted = new List<VJoyDeviceSetup>
        {
            new(1, true, 8, AllAxes.Reverse().ToList(), 0),  // same, axes in another order
            VJoyDeviceSetup.Off(2),
            new(3, true, 32, [VJoyAxis.X, VJoyAxis.Y], 1),
            VJoyDeviceSetup.Off(4),
        };

        Assert.Equal(["-d 2 4", "3 -f -a x y -b 32 -s 1"], VJoySetupPlan.Commands(current, wanted));
    }

    [Fact]
    public void Nothing_to_do_when_nothing_changed()
    {
        var setups = new List<VJoyDeviceSetup> { new(1, true, 8, AllAxes, 0), VJoyDeviceSetup.Off(2) };
        Assert.Empty(VJoySetupPlan.Commands(setups, setups));
    }

    [Fact]
    public void Needs_are_the_highest_button_and_hat_and_the_axes_used()
    {
        var profile = ProfileWith(
            new OutputRef(2, ControlKind.Button, 39),
            new OutputRef(2, ControlKind.Button, 3),
            new OutputRef(2, ControlKind.Axis, (int)VJoyAxis.RotationZ),
            new OutputRef(2, ControlKind.Pov, 1),
            new OutputRef(1, ControlKind.Button, 100));

        var needs = VJoyNeeds.For(profile, 2);

        Assert.Equal(4, needs.Mappings);
        Assert.Equal(40, needs.Buttons);
        Assert.Equal([VJoyAxis.RotationZ], needs.Axes);
        Assert.Equal(2, needs.Hats);
    }

    [Fact]
    public void Missing_lists_what_the_setup_lacks()
    {
        var needs = new VJoyNeeds(2, 5, 40, [VJoyAxis.X, VJoyAxis.RotationZ], 1);

        Assert.Equal(["the device itself (it's off)"], needs.MissingFrom(VJoyDeviceSetup.Off(2)));
        Assert.Equal(["buttons up to 40", "axis RotationZ", "hats up to 1"], needs.MissingFrom(new VJoyDeviceSetup(2, true, 8, [VJoyAxis.X], 0)));
        Assert.Empty(needs.MissingFrom(new VJoyDeviceSetup(2, true, 64, AllAxes, 1)));
        Assert.Empty(new VJoyNeeds(3, 0, 0, [], 0).MissingFrom(VJoyDeviceSetup.Off(3)));
    }

    [Fact]
    public void Cover_switches_a_device_on_with_room_to_grow()
    {
        var setup = VJoySetupPlan.Cover(VJoyDeviceSetup.Off(2), new VJoyNeeds(2, 22, 40, [VJoyAxis.X], 1));

        Assert.True(setup.Enabled);
        Assert.Equal(40, setup.Buttons);       // 40 is already a multiple of 8, and more than 32
        Assert.Equal(AllAxes, setup.Axes);
        Assert.Equal(1, setup.Hats);
        Assert.Equal(32, VJoySetupPlan.Cover(VJoyDeviceSetup.Off(2), new VJoyNeeds(2, 1, 3, [], 0)).Buttons);
    }

    [Fact]
    public void Cover_keeps_what_a_device_already_has_and_adds_what_is_missing()
    {
        var current = new VJoyDeviceSetup(1, true, 8, [VJoyAxis.X, VJoyAxis.Y], 2, ContinuousHats: 0, ForceFeedback: true);
        var setup = VJoySetupPlan.Cover(current, new VJoyNeeds(1, 21, 21, [VJoyAxis.Z], 1));

        Assert.Equal(24, setup.Buttons);
        Assert.Equal([VJoyAxis.X, VJoyAxis.Y, VJoyAxis.Z], setup.Axes);
        Assert.Equal(2, setup.Hats);
        Assert.True(setup.ForceFeedback);
        Assert.Same(current, VJoySetupPlan.Cover(current, new VJoyNeeds(1, 0, 0, [], 0)));
    }

    [Fact]
    public void Problems_with_a_setup()
    {
        Assert.Null(VJoyDeviceSetup.Off(5).Problem());
        Assert.Null(new VJoyDeviceSetup(5, true, 128, [VJoyAxis.X], 4).Problem());
        Assert.NotNull(new VJoyDeviceSetup(5, true, 129, [VJoyAxis.X], 0).Problem());
        Assert.NotNull(new VJoyDeviceSetup(5, true, 8, [VJoyAxis.X], 5).Problem());
        Assert.NotNull(new VJoyDeviceSetup(5, true, 8, [], 0).Problem());
    }

    [Fact]
    public void Summary_reads_naturally()
    {
        Assert.Equal("off", VJoyDeviceSetup.Off(1).Summary());
        Assert.Equal("1 button, 1 axis", new VJoyDeviceSetup(1, true, 1, [VJoyAxis.X], 0).Summary());
        Assert.Equal("64 buttons, 8 axes, 2 hats, force feedback", new VJoyDeviceSetup(1, true, 64, AllAxes, 2, ForceFeedback: true).Summary());
    }
}
