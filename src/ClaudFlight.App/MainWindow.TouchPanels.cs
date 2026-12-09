using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClaudFlight.App.ViewModels;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.Profiles;
using ClaudFlight.Core.TouchPanels;

namespace ClaudFlight.App;

// The Touch Panels tab: layouts of buttons, toggles and sliders for a touch screen. Each layout is
// a virtual input device (TouchPanelDevice) alongside the real ones, so its inputs are mapped to
// vJoy - or keys, modes, the shift layer - with the same remap editor as a stick's. The panel itself
// opens in its own window (TouchPanelWindow) on the chosen screen.
public partial class MainWindow
{
    private readonly TouchPanelManager _touchPanels = new();
    private readonly Dictionary<Guid, TouchPanelWindow> _touchWindows = [];
    private TouchPanelView? _touchPreview;

    /// <summary>True while the tab's controls are being filled from code, so their change events don't edit anything.</summary>
    private bool _touchLoading;

    /// <summary>True while panels close because ClaudFlight is exiting or another profile came in:
    /// they stay marked open, to open again next time.</summary>
    private bool _touchClosingQuietly;

    private sealed record Choice<T>(string Display, T Value)
    {
        public override string ToString() => Display;
    }

    private TouchPanelLayout? SelectedTouchPanel => TouchPanelCombo.SelectedItem as TouchPanelLayout;

    private TouchWidget? SelectedTouchWidget => _touchPreview?.Selected;

    private TouchPanelLayout? TouchLayoutFor(Guid deviceGuid) => _currentProfile.TouchPanels.FirstOrDefault(l => l.Id == deviceGuid);

    // ---- Keeping devices, windows and the tab in step with the profile ----

    /// <summary>Called by RefreshDevices (so after every profile change, Undo, switch...) once the
    /// devices are synced: shows the profile's panels in their windows and on the tab, closes
    /// windows of panels the profile doesn't have, and opens panels that were left open.</summary>
    private void AfterTouchPanelsSynced()
    {
        foreach (var (id, window) in _touchWindows.ToList())
        {
            if (TouchLayoutFor(id) is { } layout && _touchPanels.Get(id) is { } device) window.ShowLayout(layout, device);
            else CloseTouchWindow(id, quietly: true);
        }
        if (IsLoaded)
        {
            foreach (var layout in _currentProfile.TouchPanels)
            {
                if (!_touchWindows.ContainsKey(layout.Id) && _settings.TouchPanels.Any(p => p.LayoutId == layout.Id && p.Open)) OpenTouchWindow(layout);
            }
        }
        RebuildTouchTab();
    }

    /// <summary>After an edit on the tab: brings the panel's device, preview and window up to date.
    /// Adding or removing inputs rebuilds the device views; a rename just relabels them.</summary>
    private void TouchLayoutEdited(bool refreshDevices = false)
    {
        if (SelectedTouchPanel is { } layout) SetTouchCardLabels(layout);
        if (_touchPanels.Sync(_currentProfile.TouchPanels) || refreshDevices)
        {
            RefreshDevices(); // and through it AfterTouchPanelsSynced
            return;
        }
        if (SelectedTouchPanel is { } panel && _touchPanels.Get(panel.Id) is { } device)
        {
            _touchPreview?.Show(panel, device);
            if (_touchWindows.TryGetValue(panel.Id, out var window)) window.ShowLayout(panel, device);
        }
        ShowTouchWidgetProps();
    }

    /// <summary>Puts the panel's names on its Live Monitor card, so the card (which saves its
    /// names back into the panel, see HarvestTouchLabels) agrees with the tab.</summary>
    private void SetTouchCardLabels(TouchPanelLayout layout)
    {
        if (Devices.FirstOrDefault(d => d.DeviceGuid == layout.Id) is not { } card) return;
        card.Label = TouchPanelDevice.DeviceName(layout);
        foreach (var button in card.Buttons)
        {
            var widget = layout.Widgets.FirstOrDefault(w => w.InputKind == ControlKind.Button && w.Input == button.Index);
            button.Label = widget is { Label.Length: > 0 } ? widget.Label : $"{button.Index + 1}";
        }
        foreach (var axis in card.Axes)
        {
            var widget = layout.Widgets.FirstOrDefault(w => w.InputKind == ControlKind.Axis && w.Input == (int)axis.Axis);
            axis.Label = widget is { Label.Length: > 0 } ? widget.Label : axis.Axis.ToString();
        }
    }

    /// <summary>Renames made on a panel's Live Monitor card go into the panel itself - its widgets
    /// are where a touch panel's names live.</summary>
    private static void HarvestTouchLabels(DeviceMonitorViewModel card, TouchPanelLayout layout)
    {
        const string prefix = "Touch panel: ";
        var name = card.Label.StartsWith(prefix, StringComparison.Ordinal) ? card.Label[prefix.Length..] : card.Label;
        if (name.Trim().Length > 0) layout.Name = name.Trim();

        foreach (var button in card.Buttons)
        {
            var widget = layout.Widgets.FirstOrDefault(w => w.InputKind == ControlKind.Button && w.Input == button.Index);
            if (widget is not null && button.Label != $"{button.Index + 1}") widget.Label = button.Label;
        }
        foreach (var axis in card.Axes)
        {
            var widget = layout.Widgets.FirstOrDefault(w => w.InputKind == ControlKind.Axis && w.Input == (int)axis.Axis);
            if (widget is not null && axis.Label != axis.Axis.ToString()) widget.Label = axis.Label;
        }
    }

    // ---- Panel windows ----

    private void OpenTouchWindow(TouchPanelLayout layout)
    {
        if (_touchWindows.ContainsKey(layout.Id) || _touchPanels.Get(layout.Id) is not { } device) return;
        var placement = _settings.PlacementFor(layout.Id);
        placement.Open = true;
        var window = new TouchPanelWindow(layout, device, placement);
        window.Closed += (_, _) =>
        {
            _touchWindows.Remove(layout.Id);
            if (!_touchClosingQuietly)
            {
                placement.Open = false;
                SaveTouchSettings();
            }
            UpdateTouchOpenButton();
        };
        _touchWindows[layout.Id] = window;
        window.Show();
        SaveTouchSettings();
        UpdateTouchOpenButton();
    }

    private void CloseTouchWindow(Guid id, bool quietly)
    {
        if (!_touchWindows.TryGetValue(id, out var window)) return;
        _touchClosingQuietly = quietly;
        try { window.Close(); }
        finally { _touchClosingQuietly = false; }
    }

    /// <summary>On exit: closes every panel, leaving them marked open so they come back next start.</summary>
    private void CloseAllTouchWindows()
    {
        foreach (var id in _touchWindows.Keys.ToList()) CloseTouchWindow(id, quietly: true);
    }

    private void SaveTouchSettings()
    {
        try { _settingsStore.Save(_settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best-effort; saved again on exit */ }
    }

    private void TouchOpen_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTouchPanel is not { } layout) return;
        if (_touchWindows.ContainsKey(layout.Id)) CloseTouchWindow(layout.Id, quietly: false);
        else OpenTouchWindow(layout);
    }

    private void UpdateTouchOpenButton()
    {
        var isOpen = SelectedTouchPanel is { } layout && _touchWindows.ContainsKey(layout.Id);
        TouchOpenButton.Content = isOpen ? "Close panel" : "Open panel";
    }

    private void TouchPlacement_Changed(object sender, RoutedEventArgs e)
    {
        if (_touchLoading || SelectedTouchPanel is not { } layout) return;
        var placement = _settings.PlacementFor(layout.Id);
        placement.Screen = (TouchScreenCombo.SelectedItem as Choice<string?>)?.Value;
        placement.FullScreen = TouchFullScreenCheck.IsChecked == true;
        placement.AlwaysOnTop = TouchTopmostCheck.IsChecked == true;
        if (_touchWindows.TryGetValue(layout.Id, out var window)) window.ApplyPlacement(placement);
        SaveTouchSettings();
        SizeTouchPreview(layout);
    }

    // ---- The tab ----

    private void RebuildTouchTab()
    {
        _touchLoading = true;
        try
        {
            if (TouchColumnsCombo.Items.Count == 0) FillTouchChoices();

            var keep = SelectedTouchPanel?.Id;
            TouchPanelCombo.ItemsSource = null;
            TouchPanelCombo.ItemsSource = _currentProfile.TouchPanels;
            TouchPanelCombo.SelectedItem = _currentProfile.TouchPanels.FirstOrDefault(l => l.Id == keep) ?? _currentProfile.TouchPanels.FirstOrDefault();

            var screens = System.Windows.Forms.Screen.AllScreens.Select((s, i) => new Choice<string?>(
                $"Screen {i + 1} ({s.Bounds.Width}×{s.Bounds.Height}){(s.Primary ? " - main" : "")}", s.DeviceName)).ToList();
            TouchScreenCombo.ItemsSource = screens;

            // What each vJoy device has can change in Configure vJoy, so it's listed afresh each time.
            var vjoyPicked = (TouchVJoyCombo.SelectedItem as Choice<uint>)?.Value ?? 1;
            var installed = IsVJoyInstalled;
            var vjoyDevices = GetVJoyDevices().Select(d => new Choice<uint>(d.Describe(installed), d.Id)).ToList();
            TouchVJoyCombo.ItemsSource = vjoyDevices;
            TouchVJoyCombo.SelectedItem = vjoyDevices.First(c => c.Value == vjoyPicked);
        }
        finally
        {
            _touchLoading = false;
        }
        ShowTouchPanel();
    }

    private void FillTouchChoices()
    {
        var cells = Enumerable.Range(1, TouchPanelLayout.MaxCells).ToList();
        TouchColumnsCombo.ItemsSource = cells;
        TouchRowsCombo.ItemsSource = cells;
        TouchBackgroundCombo.ItemsSource = TouchColors.Background.Select(c => new Choice<string>(c.Name, c.Hex)).ToList();
        TouchGapCombo.ItemsSource = new List<double> { 0, 4, 8, 12, 16, 24 };
        TouchColorCombo.ItemsSource = TouchColors.Widget.Select(c => new Choice<string>(c.Name, c.Hex)).ToList();
        TouchKindCombo.ItemsSource = new List<Choice<TouchWidgetKind>> { new("Button (held while touched)", TouchWidgetKind.Button), new("Toggle (tap on, tap off)", TouchWidgetKind.Toggle) };
        TouchReturnCombo.ItemsSource = new List<Choice<SliderReturn>>
        {
            new("Stays where it is (throttle)", SliderReturn.Stay),
            new("Springs to the middle", SliderReturn.Center),
            new("Springs to the start", SliderReturn.Minimum),
        };
    }

    /// <summary>Shows the picked panel: its settings in the bar, and its preview.</summary>
    private void ShowTouchPanel()
    {
        var layout = SelectedTouchPanel;
        var hasPanel = layout is not null;
        TouchHintText.Visibility = hasPanel ? Visibility.Collapsed : Visibility.Visible;
        TouchPreviewBox.Visibility = hasPanel ? Visibility.Visible : Visibility.Collapsed;
        foreach (var control in new Control[] { TouchPanelNameBox, TouchDuplicateButton, TouchDeleteButton, TouchColumnsCombo, TouchRowsCombo, TouchBackgroundCombo,
            TouchGapCombo, TouchScreenCombo, TouchFullScreenCheck, TouchTopmostCheck, TouchOpenButton, TouchEditToggle, TouchAutoMapButton, TouchVJoyCombo,
            TouchAddButtonButton, TouchAddToggleButton, TouchAddSliderButton, TouchAddLabelButton })
        {
            control.IsEnabled = hasPanel;
        }
        UpdateTouchOpenButton();

        if (layout is null)
        {
            if (_touchPreview is not null) _touchPreview.Selected = null;
            ShowTouchWidgetProps();
            return;
        }

        _touchLoading = true;
        try
        {
            TouchPanelNameBox.Text = layout.Name;
            TouchColumnsCombo.SelectedItem = layout.Columns;
            TouchRowsCombo.SelectedItem = layout.Rows;
            TouchBackgroundCombo.SelectedItem = ((IEnumerable<Choice<string>>)TouchBackgroundCombo.ItemsSource).FirstOrDefault(c => c.Value == layout.Background);
            TouchGapCombo.SelectedItem = layout.Gap;
            var placement = _settings.TouchPanels.FirstOrDefault(p => p.LayoutId == layout.Id) ?? new TouchPanelPlacement();
            TouchScreenCombo.SelectedItem = ((IEnumerable<Choice<string?>>)TouchScreenCombo.ItemsSource).FirstOrDefault(c => c.Value == placement.Screen)
                ?? ((IEnumerable<Choice<string?>>)TouchScreenCombo.ItemsSource).FirstOrDefault(c => c.Display.EndsWith("main", StringComparison.Ordinal));
            TouchFullScreenCheck.IsChecked = placement.FullScreen;
            TouchTopmostCheck.IsChecked = placement.AlwaysOnTop;
        }
        finally
        {
            _touchLoading = false;
        }

        if (_touchPreview is null)
        {
            _touchPreview = new TouchPanelView { EditMode = TouchEditToggle.IsChecked == true };
            _touchPreview.SelectionChanged += _ => ShowTouchWidgetProps();
            _touchPreview.LayoutEdited += () => TouchLayoutEdited();
            _touchPreview.EmptyCellDoubleClicked += (column, row) => AddTouchWidget(TouchWidgetKind.Button, (column, row));
            TouchPreviewBox.Child = _touchPreview;
        }
        if (!ReferenceEquals(_touchPreview.Layout, layout)) _touchPreview.Selected = null;
        _touchPreview.Show(layout, _touchPanels.Get(layout.Id));
        SizeTouchPreview(layout);
        ShowTouchWidgetProps();
    }

    /// <summary>Gives the preview the shape of the screen (or window) the panel goes on, so what's
    /// laid out here is what the touch screen shows. Text and widgets size themselves to their
    /// cells, so the preview only needs the same proportions, not the same pixels.</summary>
    private void SizeTouchPreview(TouchPanelLayout layout)
    {
        if (_touchPreview is null) return;
        var placement = _settings.TouchPanels.FirstOrDefault(p => p.LayoutId == layout.Id) ?? new TouchPanelPlacement();
        double aspect;
        if (!placement.FullScreen && placement.Bounds is [_, _, var w, var h]) aspect = w / h;
        else if (!placement.FullScreen) aspect = 800.0 / 480;
        else
        {
            var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == placement.Screen) ?? System.Windows.Forms.Screen.PrimaryScreen;
            aspect = screen is null ? 16.0 / 9 : (double)screen.Bounds.Width / screen.Bounds.Height;
        }
        const double height = 600;
        _touchPreview.Height = height;
        _touchPreview.Width = height * Math.Clamp(aspect, 0.2, 5);
    }

    private void TouchPanelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_touchLoading) return;
        ShowTouchPanel();
    }

    private void TouchNewPanel_Click(object sender, RoutedEventArgs e)
    {
        HarvestInputLabels();
        var number = 1;
        while (_currentProfile.TouchPanels.Any(l => l.Name == $"Panel {number}")) number++;
        var layout = new TouchPanelLayout { Name = $"Panel {number}" };
        _currentProfile.TouchPanels.Add(layout);
        _touchPanels.Sync(_currentProfile.TouchPanels);
        TouchPanelCombo.ItemsSource = null; // so RebuildTouchTab picks the new one
        TouchPanelCombo.ItemsSource = _currentProfile.TouchPanels;
        TouchPanelCombo.SelectedItem = layout;
        RefreshDevices();
    }

    private void TouchDuplicatePanel_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTouchPanel is not { } source) return;
        HarvestInputLabels();
        var json = System.Text.Json.JsonSerializer.Serialize(source);
        var copy = System.Text.Json.JsonSerializer.Deserialize<TouchPanelLayout>(json)!;
        copy.Id = Guid.NewGuid();
        foreach (var widget in copy.Widgets) widget.Id = Guid.NewGuid();
        copy.Name = $"{source.Name} (copy)";
        _currentProfile.TouchPanels.Add(copy);
        _touchPanels.Sync(_currentProfile.TouchPanels);
        TouchPanelCombo.ItemsSource = null;
        TouchPanelCombo.ItemsSource = _currentProfile.TouchPanels;
        TouchPanelCombo.SelectedItem = copy;
        RefreshDevices();
    }

    private void TouchDeletePanel_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTouchPanel is not { } layout) return;
        var mappings = _currentProfile.Bindings.Count(b => b.Source.DeviceGuid == layout.Id)
            + _currentProfile.KeyBindings.Count(k => k.Source.DeviceGuid == layout.Id);
        var answer = MessageBox.Show(this,
            $"Delete the touch panel '{layout.Name}'" + (mappings > 0 ? $" and its {mappings} mapping{(mappings == 1 ? "" : "s")}" : "") + "?\n\nUndo (Ctrl+Z) brings it back.",
            "Delete panel", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        HarvestInputLabels();
        CloseTouchWindow(layout.Id, quietly: false);
        _settings.TouchPanels.RemoveAll(p => p.LayoutId == layout.Id);
        SaveTouchSettings();
        _currentProfile.TouchPanels.Remove(layout);
        ForgetTouchDevice(layout.Id);
        RefreshDevices();
        AfterRemapsChanged();
    }

    /// <summary>Takes everything the profile holds for a deleted panel's device out of it.</summary>
    private void ForgetTouchDevice(Guid id)
    {
        var p = _currentProfile;
        p.Bindings.RemoveAll(b => b.Source.DeviceGuid == id);
        p.KeyBindings.RemoveAll(k => k.Source.DeviceGuid == id);
        p.AxisCalibrations.RemoveAll(c => c.DeviceGuid == id);
        p.InputLabels.RemoveAll(l => l.DeviceGuid == id);
        p.ExcludedControls.RemoveAll(c => c.DeviceGuid == id);
        p.ExcludedDeviceGuids.Remove(id);
        p.DeviceOrder.Remove(id);
        p.DeviceLabels.Remove(id);
        foreach (var page in p.LayoutPages) page.Markers.RemoveAll(m => m.DeviceGuid == id);
        if (p.ShiftControl?.DeviceGuid == id) p.ShiftControl = null;
        foreach (var mode in p.Modes.Where(m => m.SelectedBy?.DeviceGuid == id)) mode.SelectedBy = null;
    }

    /// <summary>Takes a deleted widget's mappings out of the profile.</summary>
    private void ForgetTouchInput(Guid id, ControlKind kind, int index)
    {
        var p = _currentProfile;
        p.Bindings.RemoveAll(b => b.Source.DeviceGuid == id && b.Source.Kind == kind && b.Source.Index == index);
        p.KeyBindings.RemoveAll(k => k.Source.DeviceGuid == id && k.Source.Kind == kind && k.Source.Index == index);
        p.AxisCalibrations.RemoveAll(c => c.DeviceGuid == id && kind == ControlKind.Axis && (int)c.Axis == index);
        p.ExcludedControls.RemoveAll(c => c.DeviceGuid == id && c.Kind == kind && c.Index == index);
        foreach (var page in p.LayoutPages) page.Markers.RemoveAll(m => m.DeviceGuid == id && m.Kind == kind && m.Index == index);
        if (p.ShiftControl is { } shift && shift.DeviceGuid == id && shift.Kind == kind && shift.Index == index) p.ShiftControl = null;
        foreach (var mode in p.Modes.Where(m => m.SelectedBy is { } s && s.DeviceGuid == id && s.Kind == kind && s.Index == index)) mode.SelectedBy = null;
    }

    private void TouchPanelNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_touchLoading || SelectedTouchPanel is not { } layout || TouchPanelNameBox.Text.Trim().Length == 0) return;
        layout.Name = TouchPanelNameBox.Text.Trim();
        TouchPanelCombo.Items.Refresh();
        TouchLayoutEdited();
    }

    private void TouchGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_touchLoading || SelectedTouchPanel is not { } layout) return;
        if (TouchColumnsCombo.SelectedItem is not int columns || TouchRowsCombo.SelectedItem is not int rows) return;

        // Shrinking mustn't cut widgets off: refuse if one would be left outside the grid.
        if (layout.Widgets.FirstOrDefault(w => w.Column + w.ColumnSpan > columns || w.Row + w.RowSpan > rows) is { } outside)
        {
            MessageBox.Show(this, $"'{WidgetName(outside)}' sits outside a {columns} × {rows} grid. Move or shrink it first.",
                "Grid size", MessageBoxButton.OK, MessageBoxImage.Information);
            _touchLoading = true;
            TouchColumnsCombo.SelectedItem = layout.Columns;
            TouchRowsCombo.SelectedItem = layout.Rows;
            _touchLoading = false;
            return;
        }
        layout.Columns = columns;
        layout.Rows = rows;
        TouchLayoutEdited();
    }

    private void TouchBackground_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_touchLoading || SelectedTouchPanel is not { } layout || TouchBackgroundCombo.SelectedItem is not Choice<string> choice) return;
        layout.Background = choice.Value;
        TouchLayoutEdited();
    }

    private void TouchGap_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_touchLoading || SelectedTouchPanel is not { } layout || TouchGapCombo.SelectedItem is not double gap) return;
        layout.Gap = gap;
        TouchLayoutEdited();
    }

    private void TouchEditToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_touchPreview is null) return;
        _touchPreview.EditMode = TouchEditToggle.IsChecked == true;
        ShowTouchWidgetProps();
    }

    // ---- Widgets ----

    private void TouchAddWidget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<TouchWidgetKind>(tag, out var kind)) AddTouchWidget(kind);
    }

    /// <summary>Adds a widget at the given cell, or the first free spot that fits it.</summary>
    private void AddTouchWidget(TouchWidgetKind kind, (int Column, int Row)? at = null)
    {
        if (SelectedTouchPanel is not { } layout) return;
        var widget = new TouchWidget { Kind = kind };
        switch (kind)
        {
            case TouchWidgetKind.Slider:
                if (layout.NextFreeAxis() is not { } axis)
                {
                    MessageBox.Show(this, "This panel already has 8 sliders - the most one device can have. Start another panel for more.",
                        "Add slider", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                widget.Input = (int)axis;
                widget.RowSpan = Math.Min(3, layout.Rows);
                widget.Label = "Slider";
                widget.Color = "#2A9D8F";
                break;
            case TouchWidgetKind.Label:
                widget.Label = "Label";
                widget.ColumnSpan = Math.Min(2, layout.Columns);
                widget.Color = "#E6E6E6";
                break;
            default:
                if (layout.NextFreeButton() is not { } button)
                {
                    MessageBox.Show(this, $"This panel already has {TouchPanelLayout.MaxButtons} buttons. Start another panel for more.",
                        "Add button", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                widget.Input = button;
                widget.Label = kind == TouchWidgetKind.Toggle ? $"Toggle {button + 1}" : $"Button {button + 1}";
                if (kind == TouchWidgetKind.Toggle) widget.Color = "#3F9B3F";
                break;
        }

        (int Column, int Row)? spot = at is { } cell && layout.IsFree(cell.Column, cell.Row, widget.ColumnSpan, widget.RowSpan) ? cell : null;
        spot ??= layout.FindSpace(widget.ColumnSpan, widget.RowSpan);
        if (spot is null && (widget.ColumnSpan > 1 || widget.RowSpan > 1))
        {
            widget.ColumnSpan = widget.RowSpan = 1;
            spot = at is { } one && layout.IsFree(one.Column, one.Row, 1, 1) ? one : layout.FindSpace(1, 1);
        }
        if (spot is not { } place)
        {
            MessageBox.Show(this, "There's no free cell left. Make the grid bigger (Grid, at the top) or delete a widget.",
                "Panel full", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        (widget.Column, widget.Row) = place;

        HarvestInputLabels();
        layout.Widgets.Add(widget);
        TouchEditToggle.IsChecked = true;
        if (_touchPreview is not null) _touchPreview.Selected = widget;
        TouchLayoutEdited();
        TouchLabelBox.Focus();
        TouchLabelBox.SelectAll();
    }

    private void TouchDeleteWidget_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTouchPanel is not { } layout || SelectedTouchWidget is not { } widget) return;
        HarvestInputLabels();
        layout.Widgets.Remove(widget);
        if (widget.InputKind is { } kind) ForgetTouchInput(layout.Id, kind, widget.Input);
        if (_touchPreview is not null) _touchPreview.Selected = null;
        TouchLayoutEdited();
        AfterRemapsChanged();
    }

    private static string WidgetName(TouchWidget widget) => widget.Label.Length > 0 ? widget.Label : widget.Kind.ToString();

    /// <summary>Fills the right-hand side with the picked widget's settings and mappings.</summary>
    private void ShowTouchWidgetProps()
    {
        var widget = TouchEditToggle.IsChecked == true ? SelectedTouchWidget : null;
        TouchWidgetProps.Visibility = widget is null ? Visibility.Collapsed : Visibility.Visible;
        TouchPropsHint.Visibility = widget is null ? Visibility.Visible : Visibility.Collapsed;
        TouchPropsHint.Text = TouchEditToggle.IsChecked == true
            ? "Pick a widget on the panel to change it. Drag it to another cell, or drag its yellow corner to resize it. Double-click an empty cell to add a button there."
            : "Trying the panel: click its buttons and sliders to see them work in Live Monitor and the game. Tick Edit layout to change it.";
        if (widget is null || SelectedTouchPanel is not { } layout) return;

        _touchLoading = true;
        try
        {
            TouchWidgetTitle.Text = widget.Kind switch
            {
                TouchWidgetKind.Button => "Button",
                TouchWidgetKind.Toggle => "Toggle",
                TouchWidgetKind.Slider => "Slider",
                _ => "Label",
            };
            TouchKindRow.Visibility = widget.InputKind == ControlKind.Button ? Visibility.Visible : Visibility.Collapsed;
            TouchKindCombo.SelectedItem = ((IEnumerable<Choice<TouchWidgetKind>>)TouchKindCombo.ItemsSource).FirstOrDefault(c => c.Value == widget.Kind);
            if (TouchLabelBox.Text != widget.Label) TouchLabelBox.Text = widget.Label;
            var colors = ((IEnumerable<Choice<string>>)TouchColorCombo.ItemsSource).ToList();
            TouchColorCombo.SelectedItem = colors.FirstOrDefault(c => c.Value == widget.Color);
            TouchTextScaleSlider.Value = widget.TextScale;

            TouchColumnCombo.ItemsSource = Enumerable.Range(1, layout.Columns).ToList();
            TouchRowCombo.ItemsSource = Enumerable.Range(1, layout.Rows).ToList();
            TouchColumnSpanCombo.ItemsSource = Enumerable.Range(1, layout.Columns).ToList();
            TouchRowSpanCombo.ItemsSource = Enumerable.Range(1, layout.Rows).ToList();
            TouchColumnCombo.SelectedItem = widget.Column + 1;
            TouchRowCombo.SelectedItem = widget.Row + 1;
            TouchColumnSpanCombo.SelectedItem = widget.ColumnSpan;
            TouchRowSpanCombo.SelectedItem = widget.RowSpan;

            TouchSliderProps.Visibility = widget.Kind == TouchWidgetKind.Slider ? Visibility.Visible : Visibility.Collapsed;
            TouchVerticalCheck.IsChecked = widget.Vertical;
            TouchReturnCombo.SelectedItem = ((IEnumerable<Choice<SliderReturn>>)TouchReturnCombo.ItemsSource).FirstOrDefault(c => c.Value == widget.Return);

            TouchInputProps.Visibility = widget.InputKind is null ? Visibility.Collapsed : Visibility.Visible;
            TouchMapZonesButton.Visibility = widget.Kind == TouchWidgetKind.Slider ? Visibility.Visible : Visibility.Collapsed;
            if (widget.InputKind is { } kind)
            {
                TouchInputName.Text = $"{widget.InputName} of the device '{TouchPanelDevice.DeviceName(layout)}' - it shows in Live Monitor, and can be mapped anywhere a stick's can.";
                var does = InputParts.For(kind)
                    .SelectMany(part => GetRemaps(layout.Id, kind, widget.Input, part)
                        .Select(r => (part == InputPart.Whole ? "" : $"{InputParts.Suffix(part).Trim()}: ") + r))
                    .ToList();
                TouchMappingsList.ItemsSource = does.Count > 0 ? does : ["Nothing yet - click Map..."];
            }
        }
        finally
        {
            _touchLoading = false;
        }
    }

    private void TouchWidgetProp_Changed(object sender, RoutedEventArgs e)
    {
        if (_touchLoading || SelectedTouchPanel is not { } layout || SelectedTouchWidget is not { } widget) return;

        if (sender == TouchLabelBox)
        {
            widget.Label = TouchLabelBox.Text;
        }
        else if (sender == TouchKindCombo && TouchKindCombo.SelectedItem is Choice<TouchWidgetKind> kind)
        {
            widget.Kind = kind.Value;
        }
        else if (sender == TouchColorCombo && TouchColorCombo.SelectedItem is Choice<string> color)
        {
            widget.Color = color.Value;
        }
        else if (sender == TouchVerticalCheck)
        {
            widget.Vertical = TouchVerticalCheck.IsChecked == true;
        }
        else if (sender == TouchReturnCombo && TouchReturnCombo.SelectedItem is Choice<SliderReturn> back)
        {
            widget.Return = back.Value;
        }
        else if (sender == TouchColumnCombo || sender == TouchRowCombo || sender == TouchColumnSpanCombo || sender == TouchRowSpanCombo)
        {
            if (TouchColumnCombo.SelectedItem is not int column || TouchRowCombo.SelectedItem is not int row
                || TouchColumnSpanCombo.SelectedItem is not int across || TouchRowSpanCombo.SelectedItem is not int down) return;
            if (!layout.IsFree(column - 1, row - 1, across, down, widget))
            {
                // Doesn't fit there (off the grid, or over another widget): show where it still is.
                ShowTouchWidgetProps();
                return;
            }
            (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan) = (column - 1, row - 1, across, down);
        }
        else return;

        TouchLayoutEdited();
    }

    private void TouchTextScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_touchLoading || SelectedTouchWidget is not { } widget) return;
        widget.TextScale = Math.Round(TouchTextScaleSlider.Value, 2);
        TouchLayoutEdited();
    }

    private void TouchMap_Click(object sender, RoutedEventArgs e) => OpenTouchRemap(InputPart.Whole);

    private void TouchMapZones_Click(object sender, RoutedEventArgs e) => OpenTouchRemap(InputPart.Zone);

    private void OpenTouchRemap(InputPart part)
    {
        if (SelectedTouchPanel is not { } layout || SelectedTouchWidget is not { InputKind: { } kind } widget) return;
        HarvestInputLabels();
        OpenRemap(layout.Id, kind, widget.Input, part);
        ShowTouchWidgetProps();
    }

    private void TouchAutoMap_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTouchPanel is not { } layout || TouchVJoyCombo.SelectedItem is not Choice<uint> vjoy) return;
        var limits = GetVJoyLimits(vjoy.Value);
        if (!limits.SetUp)
        {
            MessageBox.Show(this, $"vJoy {vjoy.Value} isn't set up, so there's nothing on it to map to. Switch it on with the ... button next to the vJoy list, "
                + "or pick a vJoy device that's set up from the list next to this button.", "Map unmapped", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var plan = TouchPanelAutoMap.Plan(_currentProfile, layout, vjoy.Value, limits.Available ? limits.Buttons : 128, a => !limits.Available || limits.HasAxis(a));
        var unmapped = layout.Widgets.Count(w => w.InputKind is not null
            && !_currentProfile.Bindings.Any(b => b.Source.DeviceGuid == layout.Id && b.Source.Kind == w.InputKind && b.Source.Index == w.Input)
            && !_currentProfile.KeyBindings.Any(k => k.Source.DeviceGuid == layout.Id && k.Source.Kind == w.InputKind && k.Source.Index == w.Input));

        if (unmapped == 0)
        {
            MessageBox.Show(this, "Everything on this panel is mapped already.", "Map unmapped", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (plan.Count == 0)
        {
            MessageBox.Show(this, $"vJoy {vjoy.Value} has no free buttons or axes left for this panel's {unmapped} unmapped widget{(unmapped == 1 ? "" : "s")}. "
                + "Add buttons/axes to it with the ... button, or pick another vJoy device.", "Map unmapped", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string Target(Binding b) => b.Target.Kind == ControlKind.Button ? $"button {b.Target.Index + 1}" : $"axis {(VJoyAxis)b.Target.Index}";
        var lines = plan.Take(12).Select(b => $"• {WidgetName(layout.Widgets.First(w => w.InputKind == b.Source.Kind && w.Input == b.Source.Index))} → vJoy {vjoy.Value} {Target(b)}");
        var more = plan.Count > 12 ? $"\n...and {plan.Count - 12} more." : "";
        var left = unmapped > plan.Count
            ? $"\n\n{unmapped - plan.Count} can't be mapped: vJoy {vjoy.Value} has no free buttons or axes left for them (it has {limits.Buttons} button{(limits.Buttons == 1 ? "" : "s")}). "
                + "Give it more with the ... button, or map the rest to another vJoy device."
            : "";
        var answer = MessageBox.Show(this, $"Map {plan.Count} widget{(plan.Count == 1 ? "" : "s")} to vJoy {vjoy.Value}?\n\n{string.Join("\n", lines)}{more}{left}",
            "Map unmapped", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        _currentProfile.Bindings.AddRange(plan);
        AfterRemapsChanged();
        ShowTouchWidgetProps();
    }
}
