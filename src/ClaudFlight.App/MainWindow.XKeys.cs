using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClaudFlight.App.ViewModels;
using ClaudFlight.Core.XKeys;
using Microsoft.Win32;

namespace ClaudFlight.App;

// The X-keys tab: set what each key of an original P.I. Engineering X-keys sends and write it to
// the pad (P.I.'s own software for it only runs on Windows XP). Edits are kept in the app settings
// until they're written; every write first saves what the pad had to a backup file.
public partial class MainWindow
{
    private static readonly string XKeysBackupDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudFlight", "X-keys backups");

    private DispatcherTimer? _xkeysTimer;
    private XKeysKeyViewModel? _xkeysSelected;
    private bool _xkeysLoaded;
    private bool _xkeysBusy;
    private bool _xkeysUpdatingEditor;

    public ObservableCollection<XKeysKeyViewModel> XKeysKeys { get; } = [];

    private void ShowXKeysTab()
    {
        if (!_xkeysLoaded)
        {
            _xkeysLoaded = true;
            var saved = _settings.XKeysKeys;
            var valid = saved.Count == XKeysLayout.KeyIds.Count && XKeysLayout.KeyIds.All(id => saved.Any(k => k.Id == id));
            LoadXKeys(valid ? saved.Select(k => k.Copy()).ToList() : XKeysLayout.Empty(), save: false);
            if (!valid) XKeysProgressText.Text = "Flip the switch on the pad up and click Read from pad to see what's on it.";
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
    }

    /// <summary>Shows these settings in the grid (rows A-E, columns 1-4), keeping the selected key.</summary>
    private void LoadXKeys(List<XKeysKeySetting> settings, bool save = true)
    {
        var selectedId = _xkeysSelected?.Setting.Id ?? XKeysLayout.KeyIds[0];
        XKeysKeys.Clear();
        foreach (var setting in settings.OrderBy(k => XKeysLayout.Row(k.Id)).ThenBy(k => XKeysLayout.Column(k.Id)))
        {
            var vm = new XKeysKeyViewModel(setting);
            vm.Refresh();
            XKeysKeys.Add(vm);
        }
        SelectXKey(XKeysKeys.First(k => k.Setting.Id == selectedId));
        if (save) SaveXKeys();
    }

    private void SaveXKeys()
    {
        _settings.XKeysKeys = XKeysKeys.Select(k => k.Setting).OrderBy(k => k.Id).ToList();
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
        XKeysEditorTitle.Text = $"Key {vm.Label}";
        XKeysNothingRadio.IsChecked = setting.Action == XKeysAction.Nothing;
        XKeysHoldRadio.IsChecked = setting.Action == XKeysAction.Hold;
        XKeysTypeRadio.IsChecked = setting.Action == XKeysAction.Type;
        if (setting.Action == XKeysAction.Raw) XKeysNothingRadio.IsChecked = XKeysHoldRadio.IsChecked = XKeysTypeRadio.IsChecked = false;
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
            : XKeysAction.Nothing;
        setting.RawHex = null;
        if (setting.Action != XKeysAction.Nothing && string.IsNullOrWhiteSpace(XKeysTextBox.Text)) XKeysTextBox.Focus();
        setting.Text = XKeysTextBox.Text.Trim();
        vm.Refresh();
        UpdateXKeysEditor();
        SaveXKeys();
    }

    private void XKeysText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_xkeysUpdatingEditor || _xkeysSelected is not { } vm || vm.Setting.Action is not (XKeysAction.Hold or XKeysAction.Type)) return;
        vm.Setting.Text = XKeysTextBox.Text.Trim();
        vm.Refresh();
        UpdateXKeysEditor();
        SaveXKeys();
    }

    private bool XKeysHaveAnySettings => XKeysKeys.Any(k => k.Setting.Action != XKeysAction.Nothing);

    private void XKeysOriginal_Click(object sender, RoutedEventArgs e)
    {
        if (XKeysHaveAnySettings && MessageBox.Show(this, "Replace the keys here with the ones the pad came with (each key types its label)? Nothing changes on the pad until you click Write to pad.",
                "Original keys", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        LoadXKeys(XKeysLayout.Original());
        XKeysProgressText.Text = "Original keys set here. Click Write to pad to put them on the pad.";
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
        XKeysProgressText.Text = $"Keys loaded from {Path.GetFileName(dialog.FileName)}. Click Write to pad to put them on the pad.";
    }

    private async void XKeysRead_Click(object sender, RoutedEventArgs e)
    {
        if (XKeysHaveAnySettings && MessageBox.Show(this, "Replace the keys here with what's stored on the pad?",
                "Read from pad", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        SetXKeysBusy(true, "Reading the pad...");
        try
        {
            var (_, keys) = await Task.Run(XKeysProgrammer.Read);
            LoadXKeys(XKeysLayout.KeyIds.Select(id => XKeysLayout.Decode(id, keys.GetValueOrDefault(id, []))).ToList());
            XKeysProgressText.Text = "Read the keys from the pad.";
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
        var bad = XKeysKeys.Where(k => k.HasError).ToList();
        if (bad.Count > 0)
        {
            MessageBox.Show(this, "Fix these keys first:\n\n" + string.Join("\n", bad.Select(k => $"{k.Label}: {k.Error}")),
                "Write to pad", MessageBoxButton.OK, MessageBoxImage.Warning);
            SelectXKey(bad[0]);
            return;
        }
        if (MessageBox.Show(this, "Replace all 20 keys on the X-keys with these? What's on it now is saved to a backup first.",
                "Write to pad", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var payloads = XKeysKeys.Select(k => XKeysLayout.Encode(k.Setting, out _)!).ToList();
        SetXKeysBusy(true, "Writing...");
        try
        {
            var backup = await Task.Run(() => XKeysProgrammer.Write(payloads, XKeysBackupDirectory,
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
        UpdateXKeysStatus();
        if (busy) XKeysReadButton.IsEnabled = XKeysWriteButton.IsEnabled = false;
    }
}
