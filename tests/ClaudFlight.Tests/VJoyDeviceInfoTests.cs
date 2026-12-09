using ClaudFlight.Core.VJoy;

namespace ClaudFlight.Tests;

public class VJoyDeviceInfoTests
{
    [Fact]
    public void A_set_up_device_lists_what_it_has_and_its_mappings()
    {
        var info = new VJoyDeviceInfo(1, VJoyDeviceStatus.Owned, 32, 8, 1, 5);
        Assert.Equal("vJoy 1 - 32 buttons, 8 axes, 1 hat (used by 5 mappings)", info.Describe(vjoyInstalled: true));
        Assert.True(info.IsSetUp);
    }

    [Fact]
    public void Counts_of_one_are_singular_and_empty_parts_are_left_out()
    {
        Assert.Equal("vJoy 3 - 1 button, 1 axis (used by 1 mapping)", new VJoyDeviceInfo(3, VJoyDeviceStatus.Free, 1, 1, 0, 1).Describe(true));
        Assert.Equal("vJoy 3 - no buttons, axes or hats", new VJoyDeviceInfo(3, VJoyDeviceStatus.Free, 0, 0, 0, 0).Describe(true));
    }

    [Fact]
    public void A_device_that_is_not_set_up_says_so_but_still_shows_its_mappings()
    {
        var info = new VJoyDeviceInfo(2, VJoyDeviceStatus.Missing, 0, 0, 0, 22);
        Assert.Equal("vJoy 2 - not set up - enable it in Configure vJoy (used by 22 mappings)", info.Describe(true));
        Assert.False(info.IsSetUp);
    }

    [Fact]
    public void Taken_by_another_program_and_vJoy_not_installed()
    {
        Assert.Equal("vJoy 4 - taken by another program", new VJoyDeviceInfo(4, VJoyDeviceStatus.Busy, 8, 2, 0, 0).Describe(true));
        Assert.Equal("vJoy 5", new VJoyDeviceInfo(5, VJoyDeviceStatus.Unknown, 0, 0, 0, 0).Describe(vjoyInstalled: false));
    }
}
