using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClaudFlight.App.ViewModels;
using ClaudFlight.Core.Keyboard;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.XKeys;
using Microsoft.Win32;

namespace ClaudFlight.App;

// The X-keys tab: set what each key of an original P.I. Engineering X-keys sends and write it to
// the pad (P.I.'s own software for it only runs on Windows XP). Edits are kept in the app settings
// until they're written; every write first saves what the pad had to a backup file. While the
// tab is open, keys pressed on the pad (switch down) are named in a readout.
public partial class MainWindow
{
    private static readonly string XKeysBackupDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudFlight", "X-keys backups");

    /// <summary>Every key on both layers (XKeysLayout.Index order); XKeysKeys shows one layer of them.</summary>
    private readonly List<XKeysKeyViewModel> _xkeysAll = [];

    /// <summary>The pad's keys held down right now, for the key readout.</summary>
    private readonly List<int> _xkeysHeld = [];

    private DispatcherTimer? _xkeysTimer;
    private XKeysKeyViewModel? _xkeysSelected;
    private int _xkeysLayer = 1;
    private bool _xkeysLoaded;
    private bool _xkeysBusy;
    private bool _xkeysUpdatingEditor;

    public ObservableCollection<XKeysKeyViewModel> XKeysKeys { get; } = [];

    private IReadOnlyList<XKeysKeySetting> XKeysSettings => _xkeysAll.Select(k => k.Setting).ToList();

    /// <summary>Starts the X-keys tab's key readout listening to keyboards.</summary>
    private void HookXKeysReadout() => _rawInputManager.KeyboardKey += XKeysKeyboardKey;

    private void ShowXKeysTab()
    {
        if (!_xkeysLoaded)
        {
            _xkeysLoaded = true;
            var keys = XKeysLayout.Empty();
            foreach (var saved in _settings.XKeysKeys.Where(k => XKeysLayout.KeyIds.Contains(k.Id) && k.Layer is 1 or 2))
                keys[XKeysLayout.Index(saved.Id, saved.Layer)] = saved.Copy();
            LoadXKeys(keys, save: false);
            if (_settings.XKeysKeys.Count == 0) XKeysProgressText.Text = "Flip the switch on the pad up and click Read from pad to see what's on it.";
        }

        _xkeysTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => UpdateXKeysStatus(), Dispatcher);
        _xkeysTimer.Start();
        UpdateXKeysStatus();
    }

    private void UpdateXKeysStatus()
    {
        if (!ReferenceEquals(MainTabs.SelectedItem, XKeysTab) || !IsVisible)
        {
            _xkeysTimer?.Stop();
            return;
        }

        var state = XKeysProgrammer.GetState();
        XKeysStatusText.Text = state switch
        {
            XKeysPadState.ProgrammingMode => "X-keys ready to program (switch up)",
            XKeysPadState.KeyboardMode => "X-keys in use as a keyboard - flip its switch up to program it",
            _ => "No X-keys found",
        };
        XKeysStatusText.Foreground = state == XKeysPadState.ProgrammingMode ? System.Windows.Media.Brushes.ForestGreen : System.Windows.Media.Brushes.DimGray;
        XKeysReadButton.IsEnabled = XKeysWriteButton.IsEnabled = !_xkeysBusy && state == XKeysPadState.ProgrammingMode;

        // Nothing can stop Windows from passing an ordinary keyboard's keys to games, so the
        // advice is to give the pad keys that games ignore.
        XKeysDirectText.Text = state == XKeysPadState.KeyboardMode
            ? "The pad is working as a keyboard (switch down), so its keys reach games as well as ClaudFlight. "
              + "To use it only through ClaudFlight, click Game-safe keys and write them to the pad: each key then sends a "
              + "Ctrl+Alt+Shift combination that games ignore, and you map it in ClaudFlight like any other keyboard key."
            : "With the switch down, the pad works as a keyboard and its keys reach games too. Game-safe keys gives every key "
              + "a Ctrl+Alt+Shift combination that games ignore, so you can map them in ClaudFlight instead.";
    }

    /// <summary>Shows these settings (both layers) in the grid, keeping the selected key.</summary>
    private void LoadXKeys(List<XKeysKeySetting> settings, bool save = true)
    {
        var selectedId = _xkeysSelected?.Setting.Id ?? XKeysLayout.KeyIds[0];
        _xkeysSelected = null;
        _xkeysAll.Clear();
        _xkeysAll.AddRange(settings.Select(s => new XKeysKeyViewModel(s)));
        RefreshXKeys();
        ShowXKeysLayer(_xkeysLayer, selectedId);
        if (save) SaveXKeys();
    }

    /// <summary>Re-checks every key: a change on layer 1 can make a layer-2 key unwritable.</summary>
    private void RefreshXKeys()
    {
        var all = XKeysSettings;
        foreach (var vm in _xkeysAll) vm.Refresh(all);
    }

    private void ShowXKeysLayer(int layer, int selectedId)
    {
        _xkeysLayer = layer;
        XKeysKeys.Clear();
        foreach (var vm in _xkeysAll.Where(k => k.Setting.Layer == layer)
                     .OrderBy(k => XKeysLayout.Row(k.Setting.Id)).ThenBy(k => XKeysLayout.Column(k.Setting.Id)))
            XKeysKeys.Add(vm);
        SelectXKey(XKeysKeys.First(k => k.Setting.Id == selectedId));
    }

    private void XKeysLayer_Checked(object sender, RoutedEventArgs e)
    {
        if (!_xkeysLoaded) return;
        ShowXKeysLayer(ReferenceEquals(sender, XKeysLayer2Radio) ? 2 : 1, _xkeysSelected?.Setting.Id ?? XKeysLayout.KeyIds[0]);
    }

    private void SaveXKeys()
    {
        _settings.XKeysKeys = XKeysSettings.Where(k => k.Action != XKeysAction.Nothing).ToList();
        SaveSettingsQuietly();
    }

    private void SaveSettingsQuietly()
    {
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void XKeysKey_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is XKeysKeyViewModel vm) SelectXKey(vm);
    }

    private void SelectXKey(XKeysKeyViewModel vm)
    {
        if (_xkeysSelected is not null) _xkeysSelected.IsSelected = false;
        _xkeysSelected = vm;
        vm.IsSelected = true;

        _xkeysUpdatingEditor = true;
        var setting = vm.Setting;
        XKeysEditorTitle.Text = setting.Layer == 2 ? $"Key {vm.Label}, layer 2" : $"Key {vm.Label}";
        XKeysLayerKeyChoices.Visibility = setting.Layer == 1 ? Visibility.Visible : Visibility.Collapsed;
        XKeysNothingRadio.IsChecked = setting.Action == XKeysAction.Nothing;
        XKeysHoldRadio.IsChecked = setting.Action == XKeysAction.Hold;
        XKeysTypeRadio.IsChecked = setting.Action == XKeysAction.Type;
        XKeysShiftRadio.IsChecked = setting.Action == XKeysAction.ShiftLayer;
        XKeysToggleRadio.IsChecked = setting.Action == XKeysAction.ToggleLayer;
        XKeysTextBox.Text = setting.Text;
        _xkeysUpdatingEditor = false;
        UpdateXKeysEditor();
    }

    private void UpdateXKeysEditor()
    {
        if (_xkeysSelected is not { } vm) return;
        var action = vm.Setting.Action;
        XKeysTextBox.IsEnabled = action is XKeysAction.Hold or XKeysAction.Type;
        XKeysErrorText.Text = vm.Error ?? "";
        XKeysRawText.Visibility = action == XKeysAction.Raw ? Visibility.Visible : Visibility.Collapsed;
        XKeysRawText.Text = action == XKeysAction.Raw
            ? $"This key was set up in other software (codes {vm.Setting.RawHex}). It's kept as it is unless you pick something else for it."
            : "";
    }

    private void XKeysAction_Checked(object sender, RoutedEventArgs e)
    {
        if (_xkeysUpdatingEditor || _xkeysSelected is not { } vm) return;
        var setting = vm.Setting;
        setting.Action = ReferenceEquals(sender, XKeysHoldRadio) ? XKeysAction.Hold
            : ReferenceEquals(sender, XKeysTypeRadio) ? XKeysAction.Type
            : ReferenceEquals(sender, XKeysShiftRadio) ? XKeysAction.ShiftLayer
            : ReferenceEquals(sender, XKeysToggleRadio) ? XKeysAction.ToggleLayer
            : XKeysAction.Nothing;
        setting.RawHex = null;
        if (setting.Action is XKeysAction.Hold or XKeysAction.Type && string.IsNullOrWhiteSpace(XKeysTextBox.Text)) XKeysTextBox.Focus();
        setting.Text = XKeysTextBox.Text.Trim();
        RefreshXKeys();
        UpdateXKeysEditor();
        SaveXKeys();
    }

    private void XKeysText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_xkeysUpdatingEditor || _xkeysSelected is not { } vm || vm.Setting.Action is not (XKeysAction.Hold or XKeysAction.Type)) return;
        vm.Setting.Text = XKeysTextBox.Text.Trim();
        vm.Refresh(XKeysSettings);
        UpdateXKeysEditor();
        SaveXKeys();
    }

    private bool XKeysHaveAnySettings => _xkeysAll.Any(k => k.Setting.Action != XKeysAction.Nothing);

    private void XKeysOriginal_Click(object sender, RoutedEventArgs e)
    {
        if (XKeysHaveAnySettings && MessageBox.Show(this,
                "Replace the keys here with the ones the pad came with (each key types its label, nothing on layer 2)? "
                + "Nothing changes on the pad until you click Write to pad.",
                "Original keys", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        LoadXKeys(XKeysLayout.Original());
        XKeysProgressText.Text = "Original keys set here. Click Write to pad to put them on the pad.";
    }

    private void XKeysGameSafe_Click(object sender, RoutedEventArgs e)
    {
        if (XKeysHaveAnySettings && MessageBox.Show(this,
                "Set every key to its own Ctrl+Alt+Shift combination that games don't use (A1 = Ctrl+Alt+Shift+F1, A2 = F2, ...; "
                + "nothing on layer 2)? The keys then do nothing in games and can be mapped in ClaudFlight. "
                + "Nothing changes on the pad until you click Write to pad.",
                "Game-safe keys", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        LoadXKeys(XKeysLayout.GameSafe());
        XKeysProgressText.Text = "Game-safe keys set here. Click Write to pad to put them on the pad, then map the keys in ClaudFlight. Check your game doesn't use any Ctrl+Alt+Shift combinations.";
    }

    private void XKeysLoadBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "X-keys backup",
            Filter = "X-keys backups (*.txt)|*.txt|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(XKeysBackupDirectory) ? XKeysBackupDirectory : "",
        };
        if (dialog.ShowDialog(this) != true) return;

        List<XKeysKeySetting>? keys;
        try
        {
            keys = XKeysLayout.ParseBackup(File.ReadAllText(dialog.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't read the backup:\n{ex.Message}", "Load backup", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (keys is null)
        {
            MessageBox.Show(this, "That file isn't an X-keys backup.", "Load backup", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        LoadXKeys(keys);
        // Keys kept "as is" can press anything, including the Windows key, and can't be shown here,
        // so say so before they go on the pad.
        var hidden = keys.Count(k => k.Action == XKeysAction.Raw);
        XKeysProgressText.Text = $"Keys loaded from {Path.GetFileName(dialog.FileName)}. Click Write to pad to put them on the pad."
            + (hidden == 0 ? "" : $" {hidden} key(s) are kept as is and can't be shown here - only write a backup you made yourself.");
    }

    private void XKeysOpenBackups_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(XKeysBackupDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{XKeysBackupDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            XKeysProgressText.Text = $"Couldn't open the backup folder ({XKeysBackupDirectory}): {ex.Message}";
        }
    }

    private async void XKeysRead_Click(object sender, RoutedEventArgs e)
    {
        if (XKeysHaveAnySettings && MessageBox.Show(this, "Replace the keys here with what's stored on the pad?",
                "Read from pad", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        SetXKeysBusy(true, "Reading the pad...");
        try
        {
            var (_, layer1, layer2) = await Task.Run(XKeysProgrammer.Read);
            var keys = XKeysLayout.Empty();
            var keptLayerKeys = new List<string>();
            foreach (var id in XKeysLayout.KeyIds)
            {
                var onLayer1 = XKeysLayout.Decode(id, layer1.GetValueOrDefault(id, []), 1);
                // The pad can't report its layer keys (they read back blank), so keep the ones set
                // here rather than losing them.
                if (onLayer1.Action == XKeysAction.Nothing && _xkeysAll.FirstOrDefault(k => k.Setting.Layer == 1 && k.Setting.Id == id) is { } known
                    && XKeysLayout.IsLayerKey(known.Setting))
                {
                    onLayer1 = known.Setting.Copy();
                    keptLayerKeys.Add(XKeysLayout.Label(id));
                }
                keys[XKeysLayout.Index(id, 1)] = onLayer1;
                keys[XKeysLayout.Index(id, 2)] = XKeysLayout.Decode(id, layer2.GetValueOrDefault(id, []), 2);
            }
            LoadXKeys(keys);
            var usesLayer2 = keys.Any(k => k.Layer == 2 && k.Action != XKeysAction.Nothing);
            XKeysProgressText.Text = keptLayerKeys.Count > 0
                ? $"Read the keys from the pad. The pad can't report which keys switch layers, so {string.Join(", ", keptLayerKeys)} kept the layer setting it had here."
                : usesLayer2
                    ? "Read the keys from the pad. It has keys on layer 2, but the pad can't report which key switches layers - set that key again before writing, or it will be lost."
                    : "Read the keys from the pad.";
        }
        catch (Exception ex)
        {
            XKeysProgressText.Text = ex is XKeysException ? ex.Message : $"Couldn't read the pad: {ex.Message}";
        }
        finally
        {
            SetXKeysBusy(false, null);
        }
    }

    private async void XKeysWrite_Click(object sender, RoutedEventArgs e)
    {
        RefreshXKeys();
        var bad = _xkeysAll.Where(k => k.HasError).ToList();
        if (bad.Count > 0)
        {
            MessageBox.Show(this, "Fix these keys first:\n\n" + string.Join("\n", bad.Select(k => $"{k.Label}{(k.Setting.Layer == 2 ? " (layer 2)" : "")}: {k.Error}")),
                "Write to pad", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (bad[0].Setting.Layer != _xkeysLayer) (bad[0].Setting.Layer == 2 ? XKeysLayer2Radio : XKeysLayer1Radio).IsChecked = true;
            SelectXKey(bad[0]);
            return;
        }
        if (MessageBox.Show(this, "Replace all the keys on the X-keys (both layers) with these? What's on it now is saved to a backup first.",
                "Write to pad", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        List<byte[]> Payloads(int layer) => _xkeysAll.Where(k => k.Setting.Layer == layer).Select(k => XKeysLayout.Encode(k.Setting, out _)!).ToList();
        var layer1 = Payloads(1);
        var layer2 = Payloads(2);
        SetXKeysBusy(true, "Writing...");
        try
        {
            var backup = await Task.Run(() => XKeysProgrammer.Write(layer1, layer2, XKeysBackupDirectory,
                message => Dispatcher.BeginInvoke(() => XKeysProgressText.Text = message)));
            // Let queued progress messages land first, then show the result.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            XKeysProgressText.Text = $"Done - every key was written and checked. Flip the switch down to use them. What the pad had before is saved in {backup}";
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            XKeysProgressText.Text = ex is XKeysException ? ex.Message : $"Couldn't write the pad: {ex.Message}";
        }
        finally
        {
            SetXKeysBusy(false, null);
        }
    }

    private void SetXKeysBusy(bool busy, string? message)
    {
        _xkeysBusy = busy;
        if (message is not null) XKeysProgressText.Text = message;
        XKeysEditor.IsEnabled = !busy;
        XKeysLayer1Radio.IsEnabled = XKeysLayer2Radio.IsEnabled = !busy;
        UpdateXKeysStatus();
        if (busy) XKeysReadButton.IsEnabled = XKeysWriteButton.IsEnabled = false;
    }

    // ---------- key readout ----------

    /// <summary>Every keystroke from a real keyboard: shows the X-keys' ones on the tab. Only this
    /// model's keyboard mode (product 0273) counts - P.I. Engineering makes many other X-keys.</summary>
    private void XKeysKeyboardKey(string path, int vkey, bool pressed)
    {
        if (!path.Contains("VID_05F3&PID_0273", StringComparison.OrdinalIgnoreCase)) return;
        if (!pressed)
        {
            _xkeysHeld.Remove(vkey);
            return;
        }
        if (_xkeysHeld.Contains(vkey)) return; // auto-repeat
        _xkeysHeld.Add(vkey);
        if (_xkeysLoaded) XKeysReadoutText.Text = DescribeXKeysPress();
    }

    /// <summary>0 for an ordinary key, else which modifier (either side, or Windows' side-less code).</summary>
    private static int ModifierKind(int vkey) => vkey switch
    {
        0x11 or 0xA2 or 0xA3 => 1,
        0x10 or 0xA0 or 0xA1 => 2,
        0x12 or 0xA4 or 0xA5 => 3,
        _ => 0,
    };

    private static readonly string[] ModifierNames = ["", "Ctrl", "Shift", "Alt"];

    private string DescribeXKeysPress()
    {
        var mods = _xkeysHeld.Select(ModifierKind).Where(m => m > 0).Distinct().Order().ToList();
        var keys = _xkeysHeld.Where(k => ModifierKind(k) == 0).ToList();
        var combo = string.Join("+", mods.Select(m => ModifierNames[m]).Concat(keys.Select(KeySequenceText.Name)));

        bool Matches(KeyStep step) =>
            step.Keys.Count > 0
            && step.Keys.Select(ModifierKind).Where(m => m > 0).Distinct().Order().SequenceEqual(mods)
            && step.Keys.Where(k => ModifierKind(k) == 0).Order().SequenceEqual(keys.Order());

        var matches = new List<string>();
        foreach (var vm in _xkeysAll.Where(k => k.Setting.Action is XKeysAction.Hold or XKeysAction.Type))
        {
            if (KeySequenceText.Parse(vm.Setting.Text, out _) is not { } steps || !steps.Any(Matches)) continue;
            var where = vm.Label + (vm.Setting.Layer == 2 ? " (layer 2)" : "");
            matches.Add(vm.Setting.Action == XKeysAction.Hold ? where : $"part of what {where} types");
        }
        return matches.Count > 0
            ? $"Pad sent {combo} - that's {string.Join(" or ", matches)}."
            : $"Pad sent {combo} - no key here is set to that. The pad may hold something else: Read from pad (switch up) to check.";
    }
}
