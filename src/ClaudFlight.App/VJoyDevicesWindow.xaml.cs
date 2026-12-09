using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.VJoy;

namespace ClaudFlight.App;

/// <summary>Switches vJoy devices on and off and sets what each has, through vJoy's own
/// command-line setup tool run as administrator.</summary>
public partial class VJoyDevicesWindow : Window
{
    private static readonly VJoyAxis[] Axes = Enum.GetValues<VJoyAxis>();
    private static readonly string[] AxisHeaders = ["X", "Y", "Z", "Rx", "Ry", "Rz", "Sl0", "Sl1"];
    private static readonly Brush Changed = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xCC));
    private static readonly Brush Warning = new SolidColorBrush(Color.FromRgb(0xB2, 0x6A, 0x00));
    private static readonly Brush Fine = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));

    private sealed class Row
    {
        public required VJoyDeviceSetup Current { get; set; }
        public required VJoyNeeds Needs { get; set; }
        public VJoyDeviceStatus Status { get; set; }
        public required CheckBox On { get; init; }
        public required TextBox Buttons { get; init; }
        public required CheckBox[] Axes { get; init; }
        public required ComboBox Hats { get; init; }
        public required TextBlock StatusText { get; init; }
        public required TextBlock NeedsText { get; init; }
        public required Border Background { get; init; }
    }

    private readonly MainWindow _host;
    private readonly List<Row> _rows = [];
    private readonly string? _tool = VJoyManager.ToolPath("vJoyConfig.exe");
    private bool _filling;
    private bool _applying;

    internal VJoyDevicesWindow(MainWindow host, Window? owner = null)
    {
        InitializeComponent();
        Owner = owner ?? host;
        _host = host;
        BuildGrid();
        Reload();
        // Back from Configure vJoy (or anywhere else): show vJoy as it is now, unless there are
        // changes here not applied yet.
        Activated += (_, _) => { if (!_applying && !HasChanges()) Reload(); };
    }

    // ---- The grid ----

    private void BuildGrid()
    {
        var headers = new List<string> { "Device", "On", "Buttons" };
        headers.AddRange(AxisHeaders);
        headers.AddRange(["Hats", "Now", "This profile's mappings"]);
        foreach (var _ in headers) DeviceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        DeviceGrid.ColumnDefinitions[^1].Width = new GridLength(1, GridUnitType.Star);
        DeviceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < headers.Count; c++)
        {
            Place(new TextBlock { Text = headers[c], FontWeight = FontWeights.Bold, Margin = new Thickness(4, 2, 6, 4), HorizontalAlignment = HorizontalAlignment.Center }, 0, c);
        }

        for (uint id = 1; id <= VJoyDeviceInfo.MaxDevices; id++)
        {
            var r = (int)id;
            DeviceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var background = new Border();
            Grid.SetColumnSpan(background, headers.Count);
            Place(background, r, 0);
            Place(new TextBlock { Text = $"vJoy {id}", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 8, 2) }, r, 0);

            var row = new Row
            {
                Current = VJoyDeviceSetup.Off(id),
                Needs = new VJoyNeeds(id, 0, 0, [], 0),
                On = new CheckBox { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 2, 4, 2) },
                Buttons = new TextBox { Width = 44, Margin = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = $"0 to {VJoyDeviceSetup.MaxButtons}" },
                Axes = Axes.Select(a => new CheckBox { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 2, 4, 2), ToolTip = a.ToString() }).ToArray(),
                Hats = new ComboBox { ItemsSource = Enumerable.Range(0, VJoyDeviceSetup.MaxHats + 1).ToList(), Width = 44, Margin = new Thickness(4, 2, 4, 2), ToolTip = "4-way hats (POVs)" },
                StatusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2, 8, 2), Foreground = Brushes.Gray },
                NeedsText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 4, 2), TextWrapping = TextWrapping.Wrap, MaxWidth = 320 },
                Background = background,
            };
            AutomationName(row.On, $"vJoy {id} on");
            AutomationName(row.Buttons, $"vJoy {id} buttons");
            AutomationName(row.Hats, $"vJoy {id} hats");
            for (var a = 0; a < Axes.Length; a++) AutomationName(row.Axes[a], $"vJoy {id} axis {AxisHeaders[a]}");

            row.On.Click += (_, _) => TurnedOnOrOff(row);
            row.Buttons.TextChanged += (_, _) => Edited();
            foreach (var box in row.Axes) box.Click += (_, _) => Edited();
            row.Hats.SelectionChanged += (_, _) => Edited();

            var c = 1;
            Place(row.On, r, c++);
            Place(row.Buttons, r, c++);
            foreach (var box in row.Axes) Place(box, r, c++);
            Place(row.Hats, r, c++);
            Place(row.StatusText, r, c++);
            Place(row.NeedsText, r, c);
            _rows.Add(row);
        }
    }

    private void Place(UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        DeviceGrid.Children.Add(element);
    }

    private static void AutomationName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);

    // ---- Reading vJoy and the profile ----

    /// <summary>Shows vJoy as it's set up now (dropping any changes here).</summary>
    private void Reload()
    {
        var installed = _host.IsVJoyInstalled;
        foreach (var row in _rows)
        {
            var id = row.Current.Id;
            row.Current = installed ? _host.ReadVJoySetup(id) : VJoyDeviceSetup.Off(id);
            row.Status = installed ? _host.VJoyStatus(id) : VJoyDeviceStatus.Unknown;
            row.Needs = _host.VJoyNeedsFor(id);
        }
        Fill(_rows.Select(r => r.Current).ToList());
    }

    /// <summary>Puts these setups in the grid.</summary>
    private void Fill(IReadOnlyList<VJoyDeviceSetup> setups)
    {
        _filling = true;
        foreach (var (row, setup) in _rows.Zip(setups))
        {
            row.On.IsChecked = setup.Enabled;
            row.Buttons.Text = setup.Enabled ? setup.Buttons.ToString() : "";
            for (var a = 0; a < Axes.Length; a++) row.Axes[a].IsChecked = setup.Enabled && setup.Axes.Contains(Axes[a]);
            row.Hats.SelectedItem = setup.Enabled ? Math.Min(setup.Hats, VJoyDeviceSetup.MaxHats) : 0;
        }
        _filling = false;
        Edited();
    }

    /// <summary>What a row asks for.</summary>
    private static VJoyDeviceSetup Wanted(Row row)
    {
        if (row.On.IsChecked != true) return VJoyDeviceSetup.Off(row.Current.Id);
        var buttons = int.TryParse(row.Buttons.Text.Trim(), out var n) ? n : -1;
        var axes = Axes.Where((_, a) => row.Axes[a].IsChecked == true).ToList();
        var hats = row.Hats.SelectedItem as int? ?? 0;
        return new VJoyDeviceSetup(row.Current.Id, true, buttons, axes, hats,
            hats == 0 ? row.Current.ContinuousHats : 0, row.Current.ForceFeedback);
    }

    private bool HasChanges() => _rows.Any(r => !Wanted(r).SameAs(r.Current));

    // ---- Editing ----

    private void TurnedOnOrOff(Row row)
    {
        if (row.On.IsChecked == true && string.IsNullOrWhiteSpace(row.Buttons.Text) && row.Axes.All(a => a.IsChecked != true))
        {
            // A device being switched on starts with a sensible setup rather than nothing.
            _filling = true;
            row.Buttons.Text = "32";
            foreach (var box in row.Axes) box.IsChecked = true;
            row.Hats.SelectedItem = 0;
            _filling = false;
        }
        Edited();
    }

    private void Edited()
    {
        if (_filling) return;
        var installed = _host.IsVJoyInstalled;
        var problems = new List<string>();
        var changes = 0;
        foreach (var row in _rows)
        {
            var wanted = Wanted(row);
            var on = row.On.IsChecked == true;
            row.Buttons.IsEnabled = on && installed;
            foreach (var box in row.Axes) box.IsEnabled = on && installed;
            row.Hats.IsEnabled = on && installed;
            row.On.IsEnabled = installed;

            var changed = !wanted.SameAs(row.Current);
            if (changed) changes++;
            row.Background.Background = changed ? Changed : null;
            if (wanted.Problem() is { } problem) problems.Add(problem);

            row.StatusText.Text = row.Status switch
            {
                VJoyDeviceStatus.Owned => "in use by ClaudFlight",
                VJoyDeviceStatus.Free => "on, free",
                VJoyDeviceStatus.Busy => "taken by another program",
                VJoyDeviceStatus.Missing => "off",
                _ => installed ? "unknown" : "",
            };
            row.StatusText.Foreground = row.Status == VJoyDeviceStatus.Busy ? Warning : Brushes.Gray;

            if (row.Needs.Mappings == 0)
            {
                row.NeedsText.Text = "";
                continue;
            }
            var missing = row.Needs.MissingFrom(wanted);
            var used = $"{row.Needs.Mappings} mapping{(row.Needs.Mappings == 1 ? "" : "s")}";
            row.NeedsText.Text = missing.Count == 0 ? $"{used} - all there" : $"{used} - missing {string.Join(", ", missing)}";
            row.NeedsText.Foreground = missing.Count == 0 ? Fine : Warning;
        }

        ResetButton.IsEnabled = changes > 0 && !_applying;
        CoverButton.IsEnabled = installed && !_applying;
        ApplyButton.IsEnabled = installed && _tool is not null && changes > 0 && problems.Count == 0 && !_applying;
        if (_applying) return;
        if (!installed) Status("vJoy isn't installed (or is switched off), so there's nothing to set up here. Install vJoy, then restart ClaudFlight.", Warning);
        else if (_tool is null) Status("vJoy's setup tool (vJoyConfig.exe) wasn't found in vJoy's folder, so changes can't be made from here - use Configure vJoy instead.", Warning);
        else if (problems.Count > 0) Status(string.Join(" ", problems), Warning);
        else if (changes > 0) Status($"{changes} device{(changes == 1 ? "" : "s")} to change (highlighted). Press Apply to make the changes.", null);
        else Status("This is how vJoy is set up now.", null);
    }

    private void Status(string text, Brush? brush)
    {
        StatusText.Text = text;
        StatusText.Foreground = brush ?? Brushes.Black;
    }

    private void Cover_Click(object sender, RoutedEventArgs e) =>
        Fill(_rows.Select(r => VJoySetupPlan.Cover(Wanted(r) is { } w && w.Problem() is null ? w : r.Current, r.Needs)).ToList());

    private void Reset_Click(object sender, RoutedEventArgs e) => Fill(_rows.Select(r => r.Current).ToList());

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OpenConfigure_Click(object sender, RoutedEventArgs e)
    {
        if (VJoyManager.ToolPath("vJoyConf.exe") is not { } path)
        {
            MessageBox.Show(this, "Configure vJoy (vJoyConf.exe) wasn't found in vJoy's folder.", "vJoy devices", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            if (ex.NativeErrorCode != 1223) MessageBox.Show(this, $"Couldn't open Configure vJoy: {ex.Message}", "vJoy devices", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---- Applying ----

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_tool is null) return;
        var current = _rows.Select(r => r.Current).ToList();
        var wanted = _rows.Select(Wanted).ToList();
        var commands = VJoySetupPlan.Commands(current, wanted);
        if (commands.Count == 0) return;

        var changed = _rows.Zip(wanted).Where(p => !p.Second.SameAs(p.First.Current)).ToList();
        var lines = changed.Select(p => $"• vJoy {p.First.Current.Id}: {p.First.Current.Summary()} → {p.Second.Summary()}").ToList();
        var warnings = new List<string>();
        foreach (var (row, setup) in changed)
        {
            var missing = row.Needs.MissingFrom(setup);
            if (missing.Count > 0) warnings.Add($"• vJoy {row.Current.Id} will be missing {string.Join(", ", missing)}, which {row.Needs.Mappings} of this profile's mappings use - those mappings will do nothing.");
            if (row.Status == VJoyDeviceStatus.Busy) warnings.Add($"• vJoy {row.Current.Id} is being used by another program, which will lose it.");
        }
        var message = $"Change vJoy like this?\n\n{string.Join("\n", lines)}"
            + (warnings.Count > 0 ? $"\n\n{string.Join("\n", warnings)}" : "")
            + "\n\nWindows will ask for administrator permission. Every vJoy device restarts for a moment, so a game or program using vJoy right now may stop seeing it until restarted.";
        if (MessageBox.Show(this, message, "vJoy devices", MessageBoxButton.OKCancel,
                warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }

        _applying = true;
        Edited();
        Status("Changing vJoy...", null);
        VJoyConfigResult result;
        // vJoy can't change a device while ClaudFlight holds it, so let go of them all first.
        _host.ReleaseVJoy();
        try
        {
            result = await VJoyConfigRunner.RunElevatedAsync(_tool, commands);
            if (!result.Cancelled) await WaitForVJoy(wanted);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException)
        {
            result = new VJoyConfigResult(false, -1, ex.Message);
        }
        finally
        {
            _host.ReacquireVJoy();
            _applying = false;
        }

        Reload();
        _host.VJoyDevicesChanged();
        if (result.Cancelled)
        {
            Status("Nothing was changed: Windows' administrator permission wasn't given.", Warning);
            return;
        }
        var notDone = _rows.Zip(wanted).Where(p => !p.Second.SameAs(p.First.Current)).Select(p => $"vJoy {p.First.Current.Id}").ToList();
        if (notDone.Count == 0)
        {
            Status("Done - vJoy is set up as shown.", Fine);
            return;
        }
        Status($"{string.Join(", ", notDone)} didn't change as asked - see the details.", Warning);
        MessageBox.Show(this,
            $"vJoy didn't end up as asked for {string.Join(", ", notDone)}. If vJoy was just restarted, wait a few seconds and reopen this window; restarting ClaudFlight or Windows can also help.\n\nWhat vJoy's setup tool said:\n{(string.IsNullOrWhiteSpace(result.Log) ? "(nothing)" : Trim(result.Log))}",
            "vJoy devices", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>vJoy takes a moment to come back after a change: wait (up to 15 s) until it shows
    /// what was asked for.</summary>
    private async Task WaitForVJoy(IReadOnlyList<VJoyDeviceSetup> wanted)
    {
        for (var tries = 0; tries < 30; tries++)
        {
            await Task.Delay(500);
            if (wanted.All(w => _host.ReadVJoySetup(w.Id).SameAs(w))) return;
        }
    }

    private static string Trim(string log) => log.Length <= 1500 ? log : "..." + log[^1500..];
}
