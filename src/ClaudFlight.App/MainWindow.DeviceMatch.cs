using System.Windows;
using System.Windows.Controls;
using ClaudFlight.App.ViewModels;
using ClaudFlight.Core.Devices;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.Profiles;

namespace ClaudFlight.App;

/// <summary>Keeps each device's settings with the device when Windows changes the ID ClaudFlight
/// knows it by - after moving to another USB port, or when two identical sticks swap IDs (see
/// DeviceMatcher) - and lets the user hand a device another one's settings by hand.</summary>
public partial class MainWindow
{
    /// <summary>The devices found by the last refresh, with their models and paths.</summary>
    private IReadOnlyList<AttachedDevice> _attachedHardware = [];

    private IReadOnlyList<AttachedDevice> FindAttachedHardware() =>
        _deviceManager.Devices.OfType<PhysicalDevice>()
            .Where(d => !string.IsNullOrEmpty(d.HardwarePath))
            .Select(d => AttachedDevice.Create("DirectInput", d.InstanceGuid, d.HardwarePath!))
            .Concat(_rawInputManager.Interfaces)
            .ToList();

    /// <summary>Run by RefreshDevices once the device lists are fresh, before any view is built.
    /// True if settings moved, so the caller rebuilds the views that hold on to profile parts.</summary>
    private bool MatchMovedDevices()
    {
        _attachedHardware = FindAttachedHardware();
        var match = DeviceMatcher.Match(_attachedHardware, _currentProfile.DeviceIdentities);
        if (match.Moves.Count > 0) MoveDeviceSettings(match.Moves);
        DeviceMatcher.Remember(_currentProfile.DeviceIdentities, _attachedHardware);
        if (match.Recognised.Count == 0) return false;

        var names = string.Join(", ", match.Recognised.Select(g => DeviceName(g)).Distinct());
        _trayIcon?.ShowBalloonTip(8000, "ClaudFlight",
            $"Recognised {names} under a new Windows ID (a different USB port, or identical devices swapped), so its settings moved with it. "
            + "If that's wrong, use \"Settings from...\" on the device in Live Monitor.",
            System.Windows.Forms.ToolTipIcon.Info);
        return true;
    }

    /// <summary>Swaps or cycles device settings between IDs (each From's settings go to To), then
    /// points the engine and raw input at the new profile. The caller refreshes the views.</summary>
    private void MoveDeviceSettings(IReadOnlyDictionary<Guid, Guid> moves) =>
        ReplaceCurrentProfile(ProfileStore.WithDevicesMoved(_currentProfile, moves));

    /// <summary>Puts an edited copy of the current profile in its place (same profile, same undo
    /// history, so Undo takes the edit back) and points the engine and raw input at it. The caller
    /// refreshes the views: RefreshDevices, then RestoreLayoutPageAfterMove.</summary>
    private void ReplaceCurrentProfile(Profile edited)
    {
        var old = _currentProfile;
        var pageIndex = _layoutPage is null ? -1 : old.LayoutPages.IndexOf(_layoutPage);

        _currentProfile = edited;
        if (ReferenceEquals(_historyProfile, old)) _historyProfile = _currentProfile;
        _pendingLayoutPageIndex = pageIndex;

        SyncRawInputWithProfile();
        _engine.LoadProfile(_currentProfile);
    }

    /// <summary>The Layout page to show again once the moved profile's pages are listed.</summary>
    private int _pendingLayoutPageIndex = -1;

    private void RestoreLayoutPageAfterMove()
    {
        RebuildLayoutPages();
        if (_pendingLayoutPageIndex >= 0 && _pendingLayoutPageIndex < LayoutPages.Count) LayoutPageCombo.SelectedIndex = _pendingLayoutPageIndex;
        _pendingLayoutPageIndex = -1;
        UpdateUndoButtons();
    }

    /// <summary>"Settings from...": lists the saved devices this one could take its settings from.
    /// Picking one swaps the two devices' settings, so neither set is lost.</summary>
    private void TakeSettingsFrom_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DeviceMonitorViewModel device } button) return;
        HarvestInputLabels();

        var model = _attachedHardware.FirstOrDefault(a => a.DeviceGuid == device.DeviceGuid)?.Model;
        var connected = AllDevices().Select(d => d.InstanceGuid).ToHashSet();
        var candidates = DeviceMatcher.DevicesWithSettings(_currentProfile)
            .Where(c => c.Key != device.DeviceGuid)
            // Not plugged in, or an identical device that's plugged in (twin sticks that swapped).
            .Where(c => !connected.Contains(c.Key) || model is not null && _attachedHardware.Any(a => a.DeviceGuid == c.Key && a.Model == model))
            .OrderBy(c => connected.Contains(c.Key)).ThenBy(c => DeviceName(c.Key), StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (candidates.Count == 0)
        {
            MessageBox.Show(this, "There are no other saved devices this one could take settings from.",
                "Settings from", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button };
        foreach (var (guid, mappings) in candidates)
        {
            var where = connected.Contains(guid) ? "plugged in" : "not connected";
            var item = new MenuItem { Header = $"{DeviceName(guid, "Unnamed device")} ({where}, {mappings} mapping{(mappings == 1 ? "" : "s")})" };
            item.Click += (_, _) => SwapDeviceSettings(device, guid);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void SwapDeviceSettings(DeviceMonitorViewModel device, Guid other)
    {
        var otherName = DeviceName(other, "that device");
        var answer = MessageBox.Show(this,
            $"Give '{device.Label}' the settings saved for '{otherName}'?\n\n"
            + $"Its own settings go to '{otherName}' in exchange, so nothing is lost. Undo (Ctrl+Z) takes it back.",
            "Settings from", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        MoveDeviceSettings(new Dictionary<Guid, Guid> { [other] = device.DeviceGuid, [device.DeviceGuid] = other });
        // What's remembered about where each device is follows the settings: note where it is now.
        DeviceMatcher.Remember(_currentProfile.DeviceIdentities, _attachedHardware);
        RefreshDevices();
        RestoreLayoutPageAfterMove();
    }
}
