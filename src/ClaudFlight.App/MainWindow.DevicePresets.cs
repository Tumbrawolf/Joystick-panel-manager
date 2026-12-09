using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClaudFlight.App.ViewModels;
using ClaudFlight.Core.Profiles;

namespace ClaudFlight.App;

/// <summary>Device presets: one device's setup saved under a name, to load onto it (or another of
/// the same model) in any profile - so a keypad set up once can be used in every profile.</summary>
public partial class MainWindow
{
    private DevicePresetStore? _presetStore;

    private DevicePresetStore PresetStore => _presetStore ??= new DevicePresetStore();

    private string? ModelOf(Guid deviceGuid) => _attachedHardware.FirstOrDefault(a => a.DeviceGuid == deviceGuid)?.Model;

    private void DevicePresets_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DeviceMonitorViewModel device } button) return;

        IReadOnlyList<DevicePreset> presets;
        try { presets = PresetStore.LoadAll(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't read the device presets:\n{ex.Message}", "Device presets", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var model = ModelOf(device.DeviceGuid);
        bool OtherModel(DevicePreset p) => model is not null && p.Model is not null && !string.Equals(p.Model, model, StringComparison.OrdinalIgnoreCase);

        var menu = new ContextMenu { PlacementTarget = button };
        var save = new MenuItem { Header = "Save as preset..." };
        save.Click += (_, _) => SaveDevicePreset(device);
        menu.Items.Add(save);

        if (presets.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Load into this device:", IsEnabled = false });
            // Presets made on this model first: those are the ones that fit.
            foreach (var preset in presets.OrderBy(OtherModel))
            {
                var mappings = DeviceSettings.MappingCount(preset.Settings);
                var header = $"{preset.Name} ({mappings} mapping{(mappings == 1 ? "" : "s")}{(OtherModel(preset) ? ", made on another model" : "")})";
                var load = new MenuItem { Header = header };
                load.Click += (_, _) => LoadDevicePreset(device, preset, OtherModel(preset));
                menu.Items.Add(load);
            }

            menu.Items.Add(new Separator());
            var delete = new MenuItem { Header = "Delete a preset" };
            foreach (var preset in presets)
            {
                var item = new MenuItem { Header = preset.Name };
                item.Click += (_, _) => DeleteDevicePreset(preset);
                delete.Items.Add(item);
            }
            menu.Items.Add(delete);
        }
        menu.IsOpen = true;
    }

    private void SaveDevicePreset(DeviceMonitorViewModel device)
    {
        var name = AskForText("Save device preset", $"Save '{device.Label}' as a preset, to load onto it in any profile.\n\nPreset name:", device.Label);
        if (name is null) return;
        name = name.Trim();
        if (ProfileStore.NameProblem(name, "preset") is { } problem)
        {
            MessageBox.Show(this, problem, "Save device preset", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (PresetStore.Exists(name) && MessageBox.Show(this, $"There's already a preset called '{name}'. Replace it?",
                "Save device preset", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }

        HarvestInputLabels();
        var preset = new DevicePreset
        {
            Name = name,
            DeviceGuid = device.DeviceGuid,
            Model = ModelOf(device.DeviceGuid),
            Saved = DateTime.Now,
            Settings = DeviceSettings.Extract(_currentProfile, device.DeviceGuid),
        };
        try
        {
            PresetStore.Save(preset);
            Notify($"Saved '{device.Label}' as preset '{name}'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't save the preset:\n{ex.Message}", "Save device preset", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LoadDevicePreset(DeviceMonitorViewModel device, DevicePreset preset, bool otherModel)
    {
        var warning = otherModel
            ? "\n\nIt was made on a different model of device, so its buttons and axes may not line up with this one's."
            : "";
        if (MessageBox.Show(this,
                $"Replace '{device.Label}''s names, calibration and mappings in profile '{_currentProfile.Name}' with preset '{preset.Name}'?{warning}\n\n"
                + "Other devices aren't touched, and Undo (Ctrl+Z) takes it back.",
                "Load device preset", MessageBoxButton.OKCancel, otherModel ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }

        // No keyboard-key warning, unlike importing a file: presets are the user's own, kept with
        // their profiles.
        HarvestInputLabels();
        var result = DeviceSettings.Apply(_currentProfile, preset.Settings, preset.DeviceGuid, device.DeviceGuid);
        ReplaceCurrentProfile(result.Profile);
        RefreshDevices();
        RestoreLayoutPageAfterMove();

        var notes = result.Notes.Count > 0 ? "\n\n" + string.Join("\n", result.Notes) : "";
        MessageBox.Show(this, $"Loaded preset '{preset.Name}' into '{DeviceName(device.DeviceGuid)}'.{notes}",
            "Load device preset", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void DeleteDevicePreset(DevicePreset preset)
    {
        if (MessageBox.Show(this, $"Delete preset '{preset.Name}'? Profiles it was loaded into keep their copy.",
                "Delete device preset", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }
        try { PresetStore.Delete(preset.Name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't delete the preset:\n{ex.Message}", "Delete device preset", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>A one-line text prompt; null if cancelled.</summary>
    private string? AskForText(string title, string prompt, string initial)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 12), MinWidth = 320 };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };
        var window = new Window
        {
            Title = title,
            Owner = this,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = new StackPanel { Margin = new Thickness(16), Children = { new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 }, box, buttons } },
        };
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? box.Text : null;
    }
}
