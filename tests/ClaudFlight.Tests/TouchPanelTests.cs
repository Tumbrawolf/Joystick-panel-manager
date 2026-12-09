using System.Text.Json;
using ClaudFlight.Core.Mapping;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.Profiles;
using ClaudFlight.Core.TouchPanels;

namespace ClaudFlight.Tests;

public class TouchPanelLayoutTests
{
    private static TouchWidget Button(int input, int column = 0, int row = 0, TouchWidgetKind kind = TouchWidgetKind.Button) =>
        new() { Kind = kind, Input = input, Column = column, Row = row };

    private static TouchWidget Slider(AxisType axis, int column = 0, int row = 0) =>
        new() { Kind = TouchWidgetKind.Slider, Input = (int)axis, Column = column, Row = row, RowSpan = 2 };

    [Fact]
    public void Next_free_button_fills_gaps_first()
    {
        var layout = new TouchPanelLayout { Widgets = [Button(0), Button(2, column: 1)] };
        Assert.Equal(1, layout.NextFreeButton());
    }

    [Fact]
    public void Sliders_take_each_axis_once_and_run_out_after_eight()
    {
        var layout = new TouchPanelLayout { Columns = 8 };
        foreach (var axis in Enum.GetValues<AxisType>())
        {
            Assert.Equal(axis, layout.NextFreeAxis());
            layout.Widgets.Add(Slider(axis, column: (int)axis));
        }
        Assert.Null(layout.NextFreeAxis());
    }

    [Fact]
    public void Cells_covered_by_a_widget_or_off_the_grid_are_not_free()
    {
        var layout = new TouchPanelLayout { Columns = 4, Rows = 3, Widgets = [Slider(AxisType.X, column: 1, row: 0)] };

        Assert.False(layout.IsFree(1, 1, 1, 1)); // the slider's second cell
        Assert.False(layout.IsFree(0, 0, 2, 1)); // overlaps its first
        Assert.False(layout.IsFree(3, 0, 2, 1)); // runs off the right edge
        Assert.True(layout.IsFree(1, 2, 1, 1));
        Assert.True(layout.IsFree(1, 0, 1, 2, ignore: layout.Widgets[0])); // where it already is
    }

    [Fact]
    public void Find_space_goes_in_reading_order()
    {
        var layout = new TouchPanelLayout { Columns = 2, Rows = 2, Widgets = [Button(0)] };
        Assert.Equal((1, 0), layout.FindSpace(1, 1));
        Assert.Equal((0, 1), layout.FindSpace(2, 1));
        Assert.Null(layout.FindSpace(2, 2));
    }

    [Fact]
    public void Repair_fixes_a_damaged_layout()
    {
        var layout = new TouchPanelLayout
        {
            Columns = 500,
            Rows = 0,
            Background = "not a colour",
            Gap = double.NaN,
            Widgets =
            [
                Button(3),
                Button(3, column: 1),                                      // same button number again
                new TouchWidget { Kind = TouchWidgetKind.Button, Input = -5, Column = 2 }, // impossible number
                Button(4, column: 0),                                      // on top of the first
                new TouchWidget { Kind = (TouchWidgetKind)99 },             // unknown kind
                new TouchWidget { Kind = TouchWidgetKind.Label, Color = "#12", TextScale = 50, Column = 900 },
            ],
        };

        layout.Repair();

        Assert.Equal(TouchPanelLayout.MaxCells, layout.Columns);
        Assert.Equal(1, layout.Rows);
        Assert.Equal("#1E1E1E", layout.Background);
        Assert.Equal(8, layout.Gap);
        Assert.Equal(5, layout.Widgets.Count);
        var buttons = layout.Widgets.Where(w => w.InputKind == ControlKind.Button).Select(w => w.Input).ToList();
        Assert.Equal(buttons.Count, buttons.Distinct().Count());
        Assert.All(buttons, b => Assert.InRange(b, 0, TouchPanelLayout.MaxButtons - 1));
        foreach (var w in layout.Widgets) Assert.True(layout.IsFree(w.Column, w.Row, w.ColumnSpan, w.RowSpan, ignore: w));
        var label = layout.Widgets.Single(w => w.Kind == TouchWidgetKind.Label);
        Assert.Equal(TouchColors.Default, label.Color);
        Assert.Equal(2, label.TextScale);
    }

    [Fact]
    public void A_profile_keeps_its_touch_panels_through_save_and_load()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ClaudFlightTests", Guid.NewGuid().ToString());
        try
        {
            var store = new ProfileStore(dir);
            var layout = new TouchPanelLayout { Name = "Engine", Widgets = [Button(0), Slider(AxisType.Z, column: 1)] };
            layout.Widgets[1].Return = SliderReturn.Center;
            store.Save(new Profile { Name = "P", TouchPanels = [layout] });

            var loaded = store.Load("P").TouchPanels.Single();

            Assert.Equal(layout.Id, loaded.Id);
            Assert.Equal("Engine", loaded.Name);
            Assert.Equal(SliderReturn.Center, loaded.Widgets[1].Return);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void An_old_profile_without_touch_panels_loads_with_none()
    {
        var profile = JsonSerializer.Deserialize<Profile>("""{"Name":"Old","TouchPanels":null}""")!;
        ProfileStore.Repair(profile);
        Assert.Empty(profile.TouchPanels);
    }
}

public class TouchPanelDeviceTests
{
    private static TouchPanelLayout Layout() => new()
    {
        Widgets =
        [
            new TouchWidget { Kind = TouchWidgetKind.Button, Input = 0, Label = "Gear" },
            new TouchWidget { Kind = TouchWidgetKind.Toggle, Input = 2, Column = 1, Label = "Lights" },
            new TouchWidget { Kind = TouchWidgetKind.Slider, Input = (int)AxisType.Z, Column = 2, Label = "Throttle" },
            new TouchWidget { Kind = TouchWidgetKind.Slider, Input = (int)AxisType.RotationZ, Column = 3, Return = SliderReturn.Center },
            new TouchWidget { Kind = TouchWidgetKind.Label, Column = 4, Label = "ENGINE" },
        ],
    };

    [Fact]
    public void Shows_its_widgets_as_buttons_and_axes()
    {
        var layout = Layout();
        var device = new TouchPanelDevice(layout);

        Assert.Equal(layout.Id, device.InstanceGuid);
        Assert.Equal("Touch panel: Touch panel", device.Name);
        Assert.Equal(3, device.ButtonCount); // buttons 1-3, though only 1 and 3 are on the panel
        Assert.Equal([AxisType.Z, AxisType.RotationZ], device.PresentAxes);
        Assert.Equal("Gear", device.ButtonDeviceNames[0]);
        Assert.Equal("Throttle", device.AxisDeviceNames[AxisType.Z]);
        Assert.False(device.AxisDeviceNames.ContainsKey(AxisType.RotationZ)); // unnamed: keeps the axis's own name
    }

    [Fact]
    public void A_button_is_down_while_any_view_holds_it()
    {
        var device = new TouchPanelDevice(Layout());
        device.Press(0);
        device.Press(0); // the same button held in the preview and on the panel
        device.Release(0);
        Assert.True(device.Poll().Buttons[0]);
        device.Release(0);
        Assert.False(device.Poll().Buttons[0]);
    }

    [Fact]
    public void A_toggle_stays_on_until_tapped_again()
    {
        var device = new TouchPanelDevice(Layout());
        device.Toggle(2);
        Assert.True(device.Poll().Buttons[2]);
        Assert.True(device.IsToggledOn(2));
        device.Toggle(2);
        Assert.False(device.Poll().Buttons[2]);
    }

    [Fact]
    public void A_momentary_button_does_not_toggle()
    {
        var device = new TouchPanelDevice(Layout());
        device.Toggle(0);
        Assert.False(device.Poll().Buttons[0]);
    }

    [Fact]
    public void Sliders_start_at_rest_and_read_as_raw_axis_values()
    {
        var device = new TouchPanelDevice(Layout());
        Assert.Equal(PhysicalAxisRange.Min, device.Poll().Axes[AxisType.Z]);       // a throttle starts at the bottom
        Assert.Equal(0, device.Poll().Axes[AxisType.RotationZ]);                    // a centring one in the middle

        device.SetAxis(AxisType.Z, 0.5);
        Assert.Equal(500, device.Poll().Axes[AxisType.Z]);
        device.SetAxis(AxisType.Z, 7);
        Assert.Equal(PhysicalAxisRange.Max, device.Poll().Axes[AxisType.Z]);
    }

    [Fact]
    public void An_edit_keeps_the_state_of_inputs_still_on_the_panel()
    {
        var layout = Layout();
        var device = new TouchPanelDevice(layout);
        device.Toggle(2);
        device.SetAxis(AxisType.Z, 0.25);
        device.Press(0);

        layout.Widgets.RemoveAt(0); // the Gear button goes
        layout.Widgets[0].Kind = TouchWidgetKind.Button; // and Lights becomes a momentary button
        device.Update(layout);

        Assert.Equal(3, device.ButtonCount);
        Assert.False(device.IsPressed(0));
        Assert.False(device.IsToggledOn(2)); // no longer a toggle
        Assert.Equal(0.25, device.GetAxis(AxisType.Z));
    }

    [Fact]
    public void Release_all_lets_go_of_everything()
    {
        var layout = Layout();
        var device = new TouchPanelDevice(layout);
        device.Press(0);
        device.Toggle(2);
        device.SetAxis(AxisType.RotationZ, 1);

        device.ReleaseAll(layout);

        Assert.All(device.Poll().Buttons, Assert.False);
        Assert.Equal(0, device.GetAxis(AxisType.RotationZ));
    }

    [Fact]
    public void Its_presses_reach_vJoy_through_the_mapping_engine()
    {
        var layout = Layout();
        var device = new TouchPanelDevice(layout);
        var vjoy = new FakeVJoy();
        var engine = new MappingEngine(() => [device], vjoy, new FakeKeys(), () => 0);
        var profile = new Profile
        {
            Bindings =
            [
                new Binding { Source = new InputRef(layout.Id, ControlKind.Button, 2), Target = new OutputRef(1, ControlKind.Button, 4) },
                new Binding { Source = new InputRef(layout.Id, ControlKind.Axis, (int)AxisType.Z), Target = new OutputRef(1, ControlKind.Axis, (int)VJoyAxis.Slider0) },
            ],
        };
        profile.AxisCalibrations.Add(new AxisCalibrationEntry { DeviceGuid = layout.Id, Axis = AxisType.Z, Calibration = new AxisCalibration { DeadZone = 0 } });
        engine.LoadProfile(profile);

        device.Toggle(2);
        device.SetAxis(AxisType.Z, 1);
        engine.Tick();

        Assert.True(vjoy.IsPressed(5));
        Assert.Equal(1, vjoy.Axes[(1, VJoyAxis.Slider0)], precision: 3);
    }
}

public class TouchPanelManagerTests
{
    [Fact]
    public void Sync_reports_changes_to_inputs_but_not_to_names()
    {
        var layout = new TouchPanelLayout { Widgets = [new TouchWidget { Kind = TouchWidgetKind.Button, Input = 0 }] };
        var manager = new TouchPanelManager();

        Assert.True(manager.Sync([layout]));
        Assert.False(manager.Sync([layout]));

        layout.Name = "Renamed";
        layout.Widgets[0].Label = "Gear";
        Assert.False(manager.Sync([layout]));
        Assert.Equal("Touch panel: Renamed", manager.Get(layout.Id)!.Name);

        layout.Widgets.Add(new TouchWidget { Kind = TouchWidgetKind.Slider, Input = (int)AxisType.X, Column = 1 });
        Assert.True(manager.Sync([layout]));

        Assert.True(manager.Sync([]));
        Assert.Empty(manager.Devices);
    }

    [Fact]
    public void A_panel_keeps_its_device_and_state_through_a_sync()
    {
        var layout = new TouchPanelLayout { Widgets = [new TouchWidget { Kind = TouchWidgetKind.Toggle, Input = 0 }] };
        var manager = new TouchPanelManager();
        manager.Sync([layout]);
        var device = manager.Get(layout.Id)!;
        device.Toggle(0);

        manager.Sync([layout]);

        Assert.Same(device, manager.Get(layout.Id));
        Assert.True(device.IsToggledOn(0));
    }
}

public class TouchPanelAutoMapTests
{
    [Fact]
    public void Maps_unmapped_widgets_to_free_vJoy_outputs_in_reading_order()
    {
        var layout = new TouchPanelLayout
        {
            Widgets =
            [
                new TouchWidget { Kind = TouchWidgetKind.Button, Input = 0, Column = 1 },        // second in reading order
                new TouchWidget { Kind = TouchWidgetKind.Toggle, Input = 1, Column = 0 },        // first
                new TouchWidget { Kind = TouchWidgetKind.Button, Input = 2, Column = 2 },        // already mapped to a key
                new TouchWidget { Kind = TouchWidgetKind.Slider, Input = (int)AxisType.Y, Column = 3 },
                new TouchWidget { Kind = TouchWidgetKind.Label, Column = 4 },
            ],
        };
        var stick = Guid.NewGuid();
        var profile = new Profile
        {
            Bindings =
            [
                new Binding { Source = new InputRef(stick, ControlKind.Button, 0), Target = new OutputRef(1, ControlKind.Button, 0) },
                new Binding { Source = new InputRef(stick, ControlKind.Axis, 0), Target = new OutputRef(1, ControlKind.Axis, (int)VJoyAxis.X) },
            ],
            KeyBindings = [new KeyBinding { Source = new InputRef(layout.Id, ControlKind.Button, 2), VirtualKeyCode = 0x47 }],
        };

        var plan = TouchPanelAutoMap.Plan(profile, layout, 1, buttonCount: 32, hasAxis: _ => true);

        Assert.Equal(3, plan.Count);
        Assert.Equal((1, 1), (plan[0].Source.Index, plan[0].Target.Index));   // toggle -> vJoy button 2 (1 is taken)
        Assert.Equal((0, 2), (plan[1].Source.Index, plan[1].Target.Index));   // button -> vJoy button 3
        Assert.Equal((int)VJoyAxis.Y, plan[2].Target.Index);                  // slider -> first free axis
    }

    [Fact]
    public void Stops_when_vJoy_runs_out()
    {
        var layout = new TouchPanelLayout
        {
            Widgets =
            [
                new TouchWidget { Kind = TouchWidgetKind.Button, Input = 0 },
                new TouchWidget { Kind = TouchWidgetKind.Button, Input = 1, Column = 1 },
                new TouchWidget { Kind = TouchWidgetKind.Slider, Input = (int)AxisType.X, Column = 2 },
            ],
        };

        var plan = TouchPanelAutoMap.Plan(new Profile(), layout, 2, buttonCount: 1, hasAxis: _ => false);

        Assert.Single(plan);
        Assert.Equal(new OutputRef(2, ControlKind.Button, 0), plan[0].Target);
    }
}
