using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OtomoEQ.Core;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using TextBox = System.Windows.Controls.TextBox;

namespace OtomoEQ;

/// <summary>Edits the profiles in place. Every change is applied and saved by TrayApp; there is no Save button.</summary>
sealed partial class EditorWindow : Window
{
    readonly TrayApp _host;
    Profile _profile;
    bool _inUse; // false while the user is in another program, which should get its own profile
    internal bool AlwaysInUse; // for tests, whose window never has focus
    bool _filling; // true while controls are being set from the profile
    readonly Dictionary<Band, Action> _rowRefresh = [];

    /// <summary>The profile that gets the Active badge.</summary>
    public Profile? ActiveProfile { get => (Profile?)GetValue(ActiveProfileProperty); set => SetValue(ActiveProfileProperty, value); }
    public static readonly DependencyProperty ActiveProfileProperty = DependencyProperty.Register(nameof(ActiveProfile), typeof(Profile), typeof(EditorWindow));

    public EditorWindow(TrayApp host)
    {
        _host = host;
        _profile = host.Profiles.Default;
        InitializeComponent();
        PreviewBox.IsChecked = true;
        Curve.BandsEdited += () => { RefreshRows(); BandsChanged(redraw: false); };
        Curve.BandSelected += HighlightRow;
        Curve.AddRequested += p => { var (f, g) = Curve.ValueAt(p); AddBand(new Band { Freq = f, Gain = g }); };
        Curve.RemoveRequested += RemoveBand;
        host.ProfilesReplaced += OnReplaced;
        host.StateChanged += ShowState;
        host.OtherFocused += Leave;
        Activated += (_, _) => SetInUse(true);
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) SetInUse(false); };
        Closing += (_, _) => CommitFocused();
        Closed += (_, _) => { host.ProfilesReplaced -= OnReplaced; host.StateChanged -= ShowState; host.OtherFocused -= Leave; };
        FillList();
        ShowLabels();
        ShowState();
    }

    void ShowState()
    {
        ActiveProfile = _host.Active;
        StatusText.Text = _host.Status;
        EqOnBox.IsChecked = _host.EqOn;
    }

    void OnReplaced()
    {
        ShowLabels();
        string name = _profile.Name;
        FillList();
        Select(_host.Profiles.Find(name) ?? _host.Profiles.Default);
    }

    // Not Click: screen readers can change a checkbox without one.
    void EqOn_Changed(object sender, RoutedEventArgs e) { if (EqOnBox.IsChecked != _host.EqOn) _host.ToggleBypass(); }

    void FillList()
    {
        // A hand-written file may lack the default profile; editing needs a real one.
        var set = _host.Profiles;
        if (set.Find(set.DefaultProfile) is null) { set.Profiles.Insert(0, set.Default); _host.SetChanged(); }
        _filling = true;
        ProfileList.ItemsSource = set.Profiles.ToList();
        _filling = false;
        HotkeyBox.Text = set.BypassHotkey.Length == 0 ? "Off" : set.BypassHotkey;
    }

    public void Select(Profile profile)
    {
        CommitFocused();
        if (!ProfileList.Items.Contains(profile)) FillList();
        _filling = true;
        ProfileList.SelectedItem = profile;
        ProfileList.ScrollIntoView(profile);
        _filling = false;
        Show(profile);
    }

    void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && ProfileList.SelectedItem is Profile p) Show(p);
    }

    void Show(Profile p)
    {
        _profile = p;
        bool isDefault = p == _host.Profiles.Default;
        NameBox.Text = p.Name;
        DeleteButton.IsEnabled = !isDefault;
        AddAppButton.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
        AppList.ItemsSource = isDefault ? null : p.Apps.ToList();
        AppHint.Text = isDefault ? "Used whenever no other profile applies."
            : p.Apps.Count == 0 ? "None yet, so this profile is only used when you pick it in the tray menu." : "";
        DevicesButton.Content = p.Devices.Count == 0 ? "All outputs" : string.Join(", ", p.Devices);
        LayerButton.Content = p.LayerFile ?? "Choose file";
        LayerClear.Visibility = LayerNote.Visibility = p.LayerFile is null ? Visibility.Collapsed : Visibility.Visible;
        ShowMic();
        FillRows();
        Curve.Show(p.Bands, null);
        ShowBandButtons();
        ShowPreamp();
        UpdatePreview();
    }

    void Leave() => SetInUse(false);

    internal void SetInUse(bool inUse)
    {
        if (_inUse == inUse) return;
        _inUse = inUse;
        UpdatePreview();
    }

    void UpdatePreview() => _host.Preview(PreviewBox.IsChecked == true && (_inUse || AlwaysInUse) ? _profile : null);
    void Preview_Click(object sender, RoutedEventArgs e) => UpdatePreview();

    // ---- Profiles

    void AddProfile_Click(object sender, RoutedEventArgs e)
    {
        var menu = ProgramMenu(exe => Added(_host.AddProfile(exe)));
        menu.Items.Insert(0, Item("Empty profile", () => Added(_host.AddProfile(null))));
        menu.Items.Insert(1, new Separator());
        Open(menu, AddButton);

        void Added(Profile p) { FillList(); Select(p); }
    }

    void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        CommitFocused();
        // The programs stay with the original: each one can only belong to one profile.
        var copy = new Profile
        {
            Name = _host.Profiles.UniqueName(_profile.Name + " copy"),
            Devices = [.. _profile.Devices],
            Bands = [.. _profile.Bands.Select(b => b.Copy())],
            LayerFile = _profile.LayerFile,
            PreampDb = _profile.PreampDb,
            NoiseSuppression = _profile.NoiseSuppression,
        };
        _host.Profiles.Profiles.Add(copy);
        _host.SetChanged();
        FillList();
        Select(copy);
    }

    void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, $"Delete the profile \"{_profile.Name}\"? This can't be undone.", "OtomoEQ",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK)
            DeleteCurrent();
    }

    internal void DeleteCurrent()
    {
        _host.Profiles.Profiles.Remove(_profile);
        _host.SetChanged();
        FillList();
        Select(_host.Profiles.Default);
    }

    void Name_Commit(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (name == _profile.Name) return;
        var taken = _host.Profiles.Find(name);
        if (name.Length == 0 || (taken is not null && taken != _profile)) { NameBox.Text = _profile.Name; return; }
        _host.Rename(_profile, name);
        _filling = true;
        ProfileList.Items.Refresh();
        _filling = false;
    }

    // ---- Games, import and export

    void Scan_Click(object sender, RoutedEventArgs e)
    {
        CommitFocused();
        new GameScanWindow(_host) { Owner = this, ThemeMode = ThemeMode }.ShowDialog();
        string name = _profile.Name;
        FillList();
        Select(_host.Profiles.Find(name) ?? _host.Profiles.Default);
    }

    const string ShareFilter = "OtomoEQ profiles (*" + ProfileShare.Extension + ")|*" + ProfileShare.Extension;

    void Import_Click(object sender, RoutedEventArgs e)
    {
        CommitFocused();
        const string both = "*" + ProfileShare.Extension + ";*" + ProfileShare.OldExtension;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = $"OtomoEQ profiles ({both})|{both}", Multiselect = true };
        if (dialog.ShowDialog(this) == true) MessageBox.Show(this, Import(dialog.FileNames), "OtomoEQ");
    }

    /// <summary>Returns what happened, for the user.</summary>
    internal string Import(IEnumerable<string> files)
    {
        var notes = new List<string>();
        Profile? first = null;
        foreach (string file in files)
        {
            try
            {
                if (new FileInfo(file).Length > 2_000_000) throw new InvalidDataException("This file is too big to be an OtomoEQ profile.");
                var r = ProfileShare.Import(File.ReadAllText(file), _host.Profiles);
                first ??= r.Added[0];
                notes.Add("Added " + string.Join(", ", r.Added.Select(p => p.Name)) + ".");
                if (r.TakenApps.Count > 0) notes.Add("Left out because another profile already uses them: " + string.Join(", ", r.TakenApps) + ".");
                if (r.Louder.Count > 0) notes.Add("Can make some sounds louder than usual, so start with your volume low: " + string.Join(", ", r.Louder) + ".");
            }
            catch (Exception x) when (x is System.Text.Json.JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                notes.Add($"{Path.GetFileName(file)}: {x.Message}");
            }
        }
        if (first is not null) { _host.SetChanged(); FillList(); Select(first); }
        return string.Join("\n\n", notes);
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        CommitFocused();
        var menu = new ContextMenu();
        menu.Items.Add(Item($"This profile ({_profile.Name})...", () => Save(_profile.Name, [_profile])));
        menu.Items.Add(Item("All profiles...", () => Save("OtomoEQ profiles", _host.Profiles.Profiles)));
        Open(menu, ExportButton);

        void Save(string name, List<Profile> profiles)
        {
            name = string.Join("_", name.Split(Path.GetInvalidFileNameChars()));
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = ShareFilter, DefaultExt = ProfileShare.Extension, AddExtension = true, FileName = name };
            if (dialog.ShowDialog(this) != true) return;
            try { Export(dialog.FileName, profiles); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { MessageBox.Show(this, "Couldn't save the file. " + x.Message, "OtomoEQ"); return; }
            if (profiles.Any(p => p.LayerFile is not null))
                MessageBox.Show(this, "Saved. The extra EQ file isn't included, so these profiles may sound different on another PC.", "OtomoEQ");
        }
    }

    internal static void Export(string file, IEnumerable<Profile> profiles) => File.WriteAllText(file, ProfileShare.Export(profiles));

    // ---- Programs and outputs

    void AddApp_Click(object sender, RoutedEventArgs e) => Open(ProgramMenu(AddApp), AddAppButton);

    internal void AddApp(string exe)
    {
        _profile.Apps.Add(Path.GetFileName(exe));
        _host.SetChanged();
        Show(_profile);
    }

    void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        _profile.Apps.Remove((string)((FrameworkElement)sender).DataContext);
        _host.SetChanged();
        Show(_profile);
    }

    ContextMenu ProgramMenu(Action<string> pick)
    {
        void Use(string exe)
        {
            if (_host.Profiles.ForApp(exe) is { } owner)
                MessageBox.Show(this, $"{Path.GetFileName(exe)} already belongs to the profile \"{owner.Name}\".", "OtomoEQ");
            else pick(exe);
        }
        var menu = new ContextMenu();
        foreach (string exe in _host.Recent.Where(r => _host.Profiles.ForApp(r) is null))
            menu.Items.Add(Item(Path.GetFileName(exe), () => Use(exe)));
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item("Browse...", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Programs (*.exe)|*.exe" };
            if (dialog.ShowDialog(this) == true) Use(dialog.FileName);
        }));
        return menu;
    }

    void Devices_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("All outputs", () => { _profile.Devices.Clear(); Done(); }, _profile.Devices.Count == 0));
        menu.Items.Add(new Separator());
        foreach (string d in Endpoints.Outputs().Select(o => o.Name).Union(_profile.Devices))
            menu.Items.Add(Item(d, () => { if (!_profile.Devices.Remove(d)) _profile.Devices.Add(d); Done(); }, _profile.Devices.Contains(d)));
        Open(menu, DevicesButton);

        void Done() { _host.Changed(); Show(_profile); }
    }

    static MenuItem Item(string text, Action click, bool isChecked = false)
    {
        // A TextBlock keeps underscores, which a plain header would treat as shortcuts.
        var item = new MenuItem { Header = new TextBlock { Text = text }, IsChecked = isChecked };
        item.Click += (_, _) => click();
        return item;
    }

    static void Open(ContextMenu menu, UIElement under)
    {
        menu.PlacementTarget = under;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ---- Bands

    void AddBand_Click(object sender, RoutedEventArgs e) => AddBand(new Band());

    internal void AddBand(Band band)
    {
        _profile.Bands.Add(band);
        FillRows();
        Curve.Show(_profile.Bands, band);
        HighlightRow(band);
        BandsChanged(redraw: false);
    }

    (Profile Profile, List<Band> Bands)? _undo;

    void Flatten_Click(object sender, RoutedEventArgs e) =>
        ReplaceBands([.. _profile.Bands.Select(b => { var flat = b.Copy(); flat.Gain = 0; return flat; })], "Undo flatten");
    void Clear_Click(object sender, RoutedEventArgs e) => ReplaceBands([], "Undo clear");
    void Undo_Click(object sender, RoutedEventArgs e) { if (_undo is { } u && u.Profile == _profile) ReplaceBands(u.Bands, null); }

    void Tune_Click(object sender, RoutedEventArgs e)
    {
        CommitFocused();
        var profile = _profile;
        var tune = new TuneWindow(_host) { Owner = this, ThemeMode = ThemeMode };
        tune.ShowDialog();
        if (tune.Accepted is { } bands && _profile == profile) ReplaceBands(bands, "Undo tuning");
    }

    /// <summary>Changes are saved right away, so replacing every band offers a way back until the next edit.</summary>
    void ReplaceBands(List<Band> bands, string? undo)
    {
        CommitFocused();
        var before = _profile.Bands;
        _profile.Bands = bands;
        FillRows();
        Curve.Show(_profile.Bands, null);
        BandsChanged(redraw: false);
        if (undo is null) return;
        _undo = (_profile, before);
        UndoButton.Content = undo;
        UndoButton.Visibility = Visibility.Visible;
    }

    void ShowBandButtons()
    {
        ClearButton.IsEnabled = _profile.Bands.Count > 0;
        FlattenButton.IsEnabled = _profile.Bands.Any(b => b.Gain != 0);
        _undo = null;
        UndoButton.Visibility = Visibility.Collapsed;
    }

    internal void RemoveBand(Band band)
    {
        _profile.Bands.Remove(band);
        FillRows();
        Curve.Show(_profile.Bands, null);
        BandsChanged(redraw: false);
    }

    void ShowLabels()
    {
        Curve.Labels = _host.Profiles.RangeLabels;
        LabelsBox.SelectedIndex = (int)Curve.Labels;
    }

    void Labels_Changed(object sender, SelectionChangedEventArgs e)
    {
        var wanted = (RangeLabels)LabelsBox.SelectedIndex;
        if (wanted == _host.Profiles.RangeLabels) return;
        _host.Profiles.RangeLabels = wanted;
        ShowLabels();
        _host.Changed();
    }

    void BandsChanged(bool redraw = true)
    {
        if (redraw) Curve.Redraw();
        ShowBandButtons();
        ShowPreamp();
        _host.Changed();
    }

    void FillRows()
    {
        BandRows.Children.Clear();
        _rowRefresh.Clear();
        BandHint.Visibility = _profile.Bands.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var band in _profile.Bands) BandRows.Children.Add(Row(band));
    }

    Border Row(Band band)
    {
        var panel = new Grid();
        void Put(FrameworkElement e, double left, bool stretch = false)
        {
            panel.ColumnDefinitions.Add(new() { Width = stretch ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(e, panel.Children.Count);
            e.Margin = new Thickness(left, 0, 0, 0);
            e.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(e);
        }

        var type = new ComboBox { Width = 116, ItemsSource = new[] { "Peak", "Low shelf", "High shelf" }, SelectedIndex = (int)band.Type };
        AutomationProperties.SetName(type, "Type");
        type.SelectionChanged += (_, _) => { band.Type = (BandType)type.SelectedIndex; BandsChanged(); };
        Put(type, 0);
        Action refresh = () => { };

        void Number(string name, string unit, Func<double> get, Action<double> set, double min, double max, Slider? slider = null, Func<double, double>? toSlider = null, Func<double, double>? fromSlider = null)
        {
            Put(new TextBlock { Text = name }, 12);
            var box = new TextBox { Width = 62, Text = Text(get()) };
            Action show = () => box.Text = Text(get());
            if (slider is not null)
            {
                bool showing = false; // moved to match the band, not by the user
                AutomationProperties.SetName(slider, name + " slider");
                slider.IsMoveToPointEnabled = true;
                show += () => { showing = true; slider.Value = toSlider!(get()); showing = false; };
                slider.ValueChanged += (_, e) =>
                {
                    if (showing || fromSlider!(e.NewValue) is var v && v == get()) return;
                    set(v);
                    box.Text = Text(v);
                    BandsChanged();
                };
                Put(slider, 6, stretch: true);
            }
            AutomationProperties.SetName(box, name);
            box.KeyDown += Box_KeyDown;
            box.LostKeyboardFocus += (_, _) =>
            {
                if (box.Text != Text(get()) && Parse(box.Text, min, max) is { } v) { set(v); BandsChanged(); }
                show();
            };
            Put(box, 6);
            if (unit.Length > 0) Put(new TextBlock { Text = unit }, 4);
            show();
            refresh += show;
        }
        Number("Freq", "Hz", () => band.Freq, v => band.Freq = v, CurveView.MinFreq, CurveView.MaxFreq);
        // A value past the slider's end can be typed; the slider then just rests at its end.
        Number("Gain", "dB", () => band.Gain, v => band.Gain = v, -40, 40,
            new Slider { Minimum = -12, Maximum = 12, SmallChange = 0.5, LargeChange = 1, ToolTip = "-12 to +12 dB. Type a number for more." },
            v => v, v => Math.Abs(v) < 0.15 ? 0 : Math.Round(v, 1));
        Number("Q", "", () => band.Q, v => band.Q = v, 0.1, 20,
            new Slider { Minimum = -1, Maximum = 1, SmallChange = 0.05, LargeChange = 0.1, ToolTip = "Width, from 0.1 (wide) to 10 (narrow)" },
            Math.Log10, v => Math.Pow(10, v) is var q && q < 1 ? Math.Round(q, 2) : Math.Round(q, 1));
        _rowRefresh[band] = refresh;

        var remove = new Button { Content = "\u2715", Padding = new Thickness(9, 5, 9, 5), ToolTip = "Remove this band" };
        AutomationProperties.SetName(remove, "Remove band");
        remove.Click += (_, _) => RemoveBand(band);
        Put(remove, 10);

        var row = new Border { Child = panel, Tag = band, Padding = new Thickness(6, 3, 6, 3), CornerRadius = new CornerRadius(6) };
        row.IsKeyboardFocusWithinChanged += (_, e) => { if ((bool)e.NewValue) { Curve.Show(_profile.Bands, band); HighlightRow(band); } };
        return row;
    }

    void RefreshRows() { foreach (var refresh in _rowRefresh.Values) refresh(); }

    void HighlightRow(Band? band)
    {
        foreach (Border row in BandRows.Children)
        {
            if (row.Tag == band && band is not null)
            {
                row.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
                row.BringIntoView();
            }
            else row.Background = null;
        }
    }

    // ---- Volume, extra file, hotkey

    void ShowPreamp()
    {
        AutoPreamp.IsChecked = _profile.PreampDb is null;
        PreampBox.IsEnabled = _profile.PreampDb is not null;
        PreampBox.Text = Text(ApoConfig.Preamp(_profile));
    }

    void AutoPreamp_Click(object sender, RoutedEventArgs e)
    {
        // Turning it off starts from the current value, so nothing gets louder.
        _profile.PreampDb = AutoPreamp.IsChecked == true ? null : ApoConfig.Preamp(_profile);
        ShowPreamp();
        _host.Changed();
    }

    void Preamp_Commit(object sender, RoutedEventArgs e)
    {
        if (_profile.PreampDb is null) return;
        if (Parse(PreampBox.Text, -60, 20) is { } v && v != _profile.PreampDb) { _profile.PreampDb = v; _host.Changed(); }
        ShowPreamp();
    }

    void Layer_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { InitialDirectory = _host.ConfigDir, Filter = "EQ files (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        string relative = Path.GetRelativePath(_host.ConfigDir, dialog.FileName);
        string[] reserved = ["config.txt", @"OtomoEQ\", @"AppEQ\"]; // including these would make a loop
        if (relative.StartsWith("..") || Path.IsPathRooted(relative) || reserved.Any(r => relative.StartsWith(r, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "Choose one of your own EQ files inside Equalizer APO's config folder.", "OtomoEQ");
            return;
        }
        _profile.LayerFile = relative;
        _host.Changed();
        Show(_profile);
    }

    void LayerClear_Click(object sender, RoutedEventArgs e) { _profile.LayerFile = null; _host.Changed(); Show(_profile); }

    // ---- Microphone

    void ShowMic()
    {
        string? mic = _host.Profiles.Microphone;
        NoiseBox.IsChecked = _profile.NoiseSuppression;
        NoiseBox.IsEnabled = MicButton.IsEnabled = _host.NoiseProblem is null;
        MicButton.Content = mic ?? "Choose microphone";
        MicNote.Text = _host.NoiseProblem is { } problem ? problem
            : mic is null ? ""
            : Endpoints.Microphones().FirstOrDefault(m => m.Name == mic) is not { } found ? "Not connected, or Equalizer APO isn't enabled on it."
            : found.Rate != 48000 ? "Set this microphone to 48000 Hz in Windows, or it stays unprocessed."
            : "";
    }

    void Noise_Click(object sender, RoutedEventArgs e)
    {
        _profile.NoiseSuppression = NoiseBox.IsChecked == true;
        _host.Changed();
        if (_profile.NoiseSuppression && _host.Profiles.Microphone is null) Mic_Click(sender, e);
    }

    void Mic_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var mics = Endpoints.Microphones();
        foreach (var m in mics) menu.Items.Add(Item(m.Name, () => ChooseMic(m.Name), m.Name == _host.Profiles.Microphone));
        if (mics.Count == 0) menu.Items.Add(new MenuItem { Header = "No microphone has Equalizer APO enabled", IsEnabled = false });
        Open(menu, MicButton);
    }

    internal void ChooseMic(string name)
    {
        _host.Profiles.Microphone = name;
        _host.Changed();
        ShowMic();
    }

    void Hotkey_KeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift) return;
        e.Handled = true;
        string keys;
        if (key is Key.Back or Key.Delete && mods == ModifierKeys.None) keys = "";
        else if (mods is ModifierKeys.None or ModifierKeys.Shift || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                 or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return; // needs Ctrl, Alt or Win plus a key
        else try { keys = Hotkey.Format(key, mods); } catch (Exception x) when (x is NotSupportedException or ArgumentException) { return; }
        var set = _host.Profiles;
        if (_host.SetHotkey(keys)) { set.BypassHotkey = keys; _host.Changed(); }
        else _host.SetHotkey(set.BypassHotkey);
        HotkeyBox.Text = set.BypassHotkey.Length == 0 ? "Off" : set.BypassHotkey;
    }

    // ---- Text boxes

    void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitFocused();
        ((TextBox)sender).Focus();
        ((TextBox)sender).SelectAll();
    }

    /// <summary>Text boxes apply when they lose focus; this makes that happen now.</summary>
    void CommitFocused() { if (Keyboard.FocusedElement is TextBox t && GetWindow(t) == this) Keyboard.ClearFocus(); }

    static string Text(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Accepts a comma or a point as the decimal separator.</summary>
    internal static double? Parse(string s, double min, double max) =>
        double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v)
            ? Math.Clamp(v, min, max) : null;
}

/// <summary>Shows an element only when both bound values are the same object.</summary>
sealed class SameToVisible : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values[0] is Profile p && ReferenceEquals(p, values[1]) ? Visibility.Visible : Visibility.Collapsed;
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
