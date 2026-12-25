using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OtomoEQ.Core;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

namespace OtomoEQ.UiTests;

/// <summary>Drives the real editor off-screen, without taking focus, against a temporary config folder.</summary>
static class Program
{
    static int _failed, _passed;
    static void Check(string name, bool ok) { if (ok) _passed++; else { _failed++; Console.WriteLine("FAIL  " + name); } }

    /// <summary>Lets timers and layout run for a while.</summary>
    static void Pump(int ms = 0)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(TimeSpan.FromMilliseconds(Math.Max(1, ms)), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        t.Stop();
    }

    static void Click(object o) => ((UIElement)o).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    static void Enter(TextBox box, string text)
    {
        box.Text = text;
        box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
    }

    static void Shot(Window w, string path)
    {
        Pump(150);
        var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen())
            dc.DrawRectangle(w.TryFindResource("SolidBackgroundFillColorBaseBrush") as System.Windows.Media.Brush, null, new Rect(root.RenderSize));
        bmp.Render(back);
        bmp.Render(root);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using var f = File.Create(path);
        png.Save(f);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    [STAThread]
    static int Main(string[] args)
    {
        string dir = Directory.CreateTempSubdirectory("otomoeq-ui").FullName;
        try { Run(dir, args.FirstOrDefault()); }
        finally { Directory.Delete(dir, true); }
        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed;
    }

    static void Run(string dir, string? shots)
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var cfg = new ApoConfig(dir);
        string devices = Endpoints.Key;
        File.WriteAllText(cfg.MainFile, "Preamp: -1 dB\r\n");
        cfg.Install();
        Directory.CreateDirectory(Path.GetDirectoryName(cfg.NoisePlugin)!);
        File.WriteAllText(cfg.NoisePlugin, ""); // only its presence matters here
        File.WriteAllText(cfg.ProfilesFile, new ProfileSet
        {
            BypassHotkey = "",
            Profiles =
            [
                new() { Name = "Default" },
                new() { Name = "Shooter", Apps = ["no_such_game.exe"], Bands = [new() { Type = BandType.LowShelf, Freq = 120, Gain = -4, Q = 0.7 }, new() { Freq = 3000, Gain = 6, Q = 1.2 }, new() { Type = BandType.HighShelf, Freq = 9000, Gain = 2, Q = 0.7 }] },
            ],
        }.ToJson());

        cfg.ApplyMic("X"); // left on from before
        Endpoints.Key = @"SOFTWARE\OtomoEQ-no-such-key";
        using (var old = new TrayApp(cfg, new Version(1, 3, 2)))
        {
            old.Profiles.Microphone = "X"; old.Profiles.Default.NoiseSuppression = true;
            old.Preview(null);
            Check("suppression stays off on old Equalizer APO", old.NoiseProblem is not null && !File.ReadAllText(cfg.MicFile).Contains("VSTPlugin"));
        }
        using (var none = new TrayApp(cfg, null)) Check("unknown version counts as old", none.NoiseProblem is not null);
        Check("no outputs ticked is noticed", Endpoints.Outputs().Count == 0);
        Endpoints.Key = devices;
        Check("ticked outputs are found", Endpoints.Outputs().Count > 0);
        Check("installed version read", Apo.Version >= Apo.PluginMinimum);
        using var tray = new TrayApp(cfg, new Version(1, 4, 2));
        var notes = new List<string>();
        tray.Notify = (title, _, on) => notes.Add(title + (on ? "" : " off"));
        string Notes() { string all = string.Join(",", notes); notes.Clear(); return all; }
        string Eq() { Pump(250); return File.ReadAllText(cfg.LayerFile); }
        ProfileSet Saved() { Pump(900); return ProfileSet.Parse(File.ReadAllText(cfg.ProfilesFile)); }

        var w = new EditorWindow(tray) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, AlwaysInUse = true };
        T Get<T>(string name) => (T)w.FindName(name);
        w.Show();
        w.Select(tray.Profiles.Find("Shooter")!);
        Pump(100);
        var rows = Get<StackPanel>("BandRows");
        var curve = Get<CurveView>("Curve");
        TextBox Box(int row, int n) => ((System.Windows.Controls.Panel)((Border)rows.Children[row]).Child).Children.OfType<TextBox>().ElementAt(n);
        Profile P() => tray.Profiles.Find("Shooter")!;

        Check("no note for starting or previewing", Notes() == "");
        Check("previewed while editing", Eq().Contains("# Profile: Shooter"));
        Check("one row per band", rows.Children.Count == 3);
        // The badge follows the profile in charge, not the one being edited
        string Badged()
        {
            Pump(50);
            var list = Get<ListBox>("ProfileList");
            return string.Join(",", list.Items.Cast<Profile>().Where(p => Badge(list.ItemContainerGenerator.ContainerFromItem(p))).Select(p => p.Name));
            static bool Badge(DependencyObject? o)
            {
                if (o is TextBlock { Text: "Active", IsVisible: true }) return true;
                for (int i = 0; o is not null && i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++)
                    if (Badge(System.Windows.Media.VisualTreeHelper.GetChild(o, i))) return true;
                return false;
            }
        }
        string Status() => Get<TextBlock>("StatusText").Text;
        Check("badge on the active profile", Badged() == "Default" && Status().Contains("no other profile applies") && Status().Contains("hearing Shooter"));
        string self = Path.GetFileName(Environment.ProcessPath!);
        tray.OnFocused(Environment.ProcessId, Environment.ProcessPath!);
        P().Apps.Add(self); tray.OnFocused(Environment.ProcessId, Environment.ProcessPath!);
        Check("badge follows the program", Badged() == "Shooter" && Status() == $"Shooter is active because {self} is running.");
        Check("note for a switch", Notes() == "Shooter");
        tray.ToggleBypass(); Check("no badge while bypassed", Badged() == "" && Status().StartsWith("EQ is off")); tray.ToggleBypass();
        Check("notes for bypass and back", Notes() == "EQ off off,Shooter");
        var eqOn = Get<CheckBox>("EqOnBox");
        void ClickEq() => ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(eqOn).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
        Check("EQ switch starts on", eqOn.IsChecked == true);
        ClickEq();
        Check("EQ switch turns only our EQ off", !Eq().Contains("Filter:") && !tray.EqOn && File.ReadAllText(cfg.MainFile).StartsWith("Preamp: -1 dB"));
        Check("EQ off is saved", Saved().Bypassed);
        using (var again = new TrayApp(cfg, new Version(1, 4, 2))) Check("EQ stays off after a restart", !again.EqOn && !File.ReadAllText(cfg.LayerFile).Contains("Filter:"));
        tray.ToggleBypass();
        Check("hotkey and switch agree", eqOn.IsChecked == true && Eq().Contains("Filter:") && !Saved().Bypassed);
        string good = File.ReadAllText(cfg.ProfilesFile);
        File.WriteAllText(cfg.ProfilesFile, "{ typo"); Pump(700); tray.ToggleBypass(); Pump(900);
        Check("the switch never overwrites a file with a mistake", File.ReadAllText(cfg.ProfilesFile) == "{ typo" && !tray.EqOn);
        tray.ToggleBypass(); File.WriteAllText(cfg.ProfilesFile, good); Pump(700); w.Select(P()); Notes();
        tray.Profiles.ShowSwitches = false; tray.ToggleBypass(); tray.ToggleBypass(); tray.Profiles.ShowSwitches = true;
        Check("notes can be turned off", Notes() == "");
        if (shots is not null)
        {
            curve.Show(P().Bands, P().Bands[1]);
            foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark }) { w.ThemeMode = mode; Shot(w, Path.Combine(shots, $"editor-{mode.Value}.png")); }
            var undoShot = (Button)w.FindName("UndoButton"); undoShot.Content = "Undo flatten"; undoShot.Visibility = Visibility.Visible;
            w.Width = w.MinWidth; w.Height = w.MinHeight; Shot(w, Path.Combine(shots, "editor-small.png"));
            undoShot.Visibility = Visibility.Collapsed;
            w.Width = 1100; w.Height = 800; Pump(50);
        }

        P().Apps.Remove(self); tray.SetChanged(); Pump(200);
        Check("badge returns to default", Badged() == "Default" && Notes() == "Default");

        string big = Path.Combine(dir, "big.otomoeq");
        File.WriteAllText(big, new string(' ', 2_000_001));
        Check("oversized import is refused politely", w.Import([big]).Contains("too big"));

        // Labels on the graph
        var labels = (System.Windows.Controls.ComboBox)w.FindName("LabelsBox");
        Check("tone ranges first", labels.SelectedIndex == 0 && curve.Labels == RangeLabels.Tone);
        foreach (int i in new[] { 1, 2, 0 })
        {
            labels.SelectedIndex = i; Pump(50);
            var (hz, db) = curve.ValueAt(curve.HandleOf(P().Bands[1]));
            Check($"labels {i}", curve.Labels == (RangeLabels)i && Math.Abs(hz - 3000) <= 10 && Math.Abs(db - 6) < 0.11);
            if (i != 1) continue;
            Check("choice is saved", Saved().RangeLabels == RangeLabels.Games);
            if (shots is null) continue;
            foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark }) { w.ThemeMode = mode; Shot(w, Path.Combine(shots, $"games-{mode.Value}.png")); }
            w.Width = w.MinWidth; w.Height = w.MinHeight; Shot(w, Path.Combine(shots, "games-small.png")); w.Width = 1100; w.Height = 800; Pump(50);
        }

        // Dragging
        var band = P().Bands[1];
        var at = curve.HandleOf(band);
        var (f, g) = curve.ValueAt(at);
        Check("handle and value agree", Math.Abs(f - 3000) <= 10 && Math.Abs(g - 6) < 0.11);
        curve.MoveBand(band, new Point(at.X + 40, at.Y - 20));
        Check("drag up and right", band.Freq > 3000 && band.Gain > 6 && Box(1, 1).Text != "6");
        Check("drag reaches Equalizer APO", Eq().Contains("Fc " + band.Freq.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        // Typing
        Enter(Box(1, 0), "2500"); Enter(Box(1, 1), "3,5"); Enter(Box(1, 2), "abc");
        Check("typed values", band.Freq == 2500 && band.Gain == 3.5 && band.Q == 1.2 && Box(1, 2).Text == "1.2");
        Enter(Box(1, 1), "999"); Check("clamped", band.Gain == 40);
        Slider Slide(int n) => ((System.Windows.Controls.Panel)((Border)rows.Children[1]).Child).Children.OfType<Slider>().ElementAt(n);
        Check("slider rests at its end and keeps the typed gain", Slide(0).Value == 12 && band.Gain == 40 && Box(1, 1).Text == "40");
        Slide(0).Value = -4.52; Check("gain slider", band.Gain == -4.5 && Box(1, 1).Text == Box(1, 1).Text.Trim() && Box(1, 1).Text.StartsWith("-4"));
        Slide(0).Value = 0.1; Check("gain slider catches zero", band.Gain == 0);
        Slide(1).Value = 0.5; Check("Q slider", band.Q == 3.2 && Box(1, 2).Text.StartsWith("3"));
        Slide(1).Value = -1; Check("Q slider at its end", band.Q == 0.1);
        Check("sliders reach Equalizer APO", Eq().Contains("Gain 0 dB Q 0.1") || Eq().Contains("Q 0.1"));
        curve.MoveBand(band, curve.HandleOf(new Band { Freq = 2500, Gain = 3 })); Check("sliders follow the curve", Math.Abs(Slide(0).Value - band.Gain) < 0.01 && Math.Abs(band.Gain - 3) < 0.11);
        band.Freq = 2500; Enter(Box(1, 2), "1.2"); Enter(Box(1, 1), "5");
        Check("typing moves the sliders", Slide(0).Value == 5 && Math.Abs(Slide(1).Value - Math.Log10(1.2)) < 1e-9);

        // Adding and removing
        w.AddBand(new Band { Freq = 500, Gain = -2 }); Check("add band", rows.Children.Count == 4);
        w.RemoveBand(P().Bands[0]); Check("remove band", rows.Children.Count == 3 && P().Bands[0] == band);
        var saved = Saved().Find("Shooter")!;
        Check("saved to disk", saved.Bands.Count == 3 && saved.Bands[0].Gain == 5);
        Check("own save does not reset the editor", P().Bands[0] == band);

        // Flatten, clear and undo
        var undo = Get<Button>("UndoButton");
        Click(Get<Button>("FlattenButton"));
        Check("flatten keeps the bands", P().Bands.Count == 3 && P().Bands.All(b => b.Gain == 0) && P().Bands[0].Freq == 2500 && Box(0, 1).Text == "0" && !Get<Button>("FlattenButton").IsEnabled);
        Check("flatten is heard", !Eq().Contains("Gain 5 dB") && undo.IsVisible);
        Click(undo); Check("undo flatten", P().Bands[0].Gain == 5 && Box(0, 1).Text == "5" && !undo.IsVisible);
        Click(Get<Button>("ClearButton")); Check("clear", P().Bands.Count == 0 && rows.Children.Count == 0 && !Get<Button>("ClearButton").IsEnabled);
        Click(undo); Check("undo clear", rows.Children.Count == 3);
        Click(Get<Button>("FlattenButton")); Enter(Box(0, 1), "5"); Check("an edit ends undo", !undo.IsVisible);
        Click(Get<Button>("ClearButton")); w.Select(tray.Profiles.Default); w.Select(P()); Check("switching profile ends undo", !undo.IsVisible);
        w.AddBand(band = new Band { Freq = 2500, Gain = 5 });

        // Tuning, with made-up recordings
        float[] Bursts(double freq, double level)
        {
            var x = new float[SoundMatch.Rate * 2 * 4];
            var random = new Random(1);
            for (int i = 0; i < x.Length / 2; i++) x[2 * i] = x[2 * i + 1] = (float)((i % 19200 < 4800 ? level * Math.Sin(2 * Math.PI * freq * i / SoundMatch.Rate) : 0) + 0.01 * (random.NextDouble() - 0.5));
            return x;
        }
        notes.Clear();
        var tune = new TuneWindow(tray, hotkeys: false) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000 };
        T In<T>(string n) => (T)tune.FindName(n);
        tune.Show();
        void Run(string button, float[] sound) { tune.Capture = _ => sound; Click(In<Button>(button)); Pump(5600); }
        Click(In<Button>("WantedButton")); Pump(50);
        Check("counts down first", In<TextBlock>("WantedText").Text.Contains("starts in 5 s") && !In<Button>("CoveringButton").IsEnabled && notes.Count == 0);
        Click(In<Button>("WantedButton")); Check("countdown can be canceled", In<Button>("CoveringButton").IsEnabled && (string)In<Button>("WantedButton").Content == "Record");
        Run("WantedButton", new float[1000]);
        Check("too little sound is reported", In<TextBlock>("WantedText").Text.StartsWith("Couldn't tell any steps") && notes.Contains("Recording didn't work off"));
        Check("a failed recording can be saved", In<Button>("SaveButton").IsEnabled);
        string wav = Path.Combine(dir, "r.wav");
        TuneWindow.SaveWav(wav, [0.25f, -0.5f, 1, 0]);
        var sound = File.ReadAllBytes(wav);
        Check("saved as sound", sound.Length == 44 + 16 && BitConverter.ToInt32(sound, 40) == 16 && BitConverter.ToSingle(sound, 48) == -0.5f);
        Run("WantedButton", Bursts(2500, 0.1)); Run("CoveringButton", Bursts(120, 0.6));
        Check("suggestion shown", tune.Suggestion is { ImprovementDb: > 2 } && In<Button>("UseButton").IsEnabled && In<TextBlock>("ResultText").Text.StartsWith("Suggested: "));
        Check("steps are counted", In<TextBlock>("WantedText").Text.StartsWith("Found 10 steps") && notes.Contains("Found 10 steps"));
        In<System.Windows.Controls.ComboBox>("CoveringKind").SelectedIndex = 1;
        Check("background needs no recording", !In<Button>("CoveringButton").IsEnabled && In<TextBlock>("CoveringText").Text.StartsWith("No recording needed"));
        In<System.Windows.Controls.ComboBox>("WantedKind").SelectedIndex = 1;
        Check("gunshots have no background", tune.Suggestion is null && !In<Button>("UseButton").IsEnabled && In<TextBlock>("ResultText").Text.Contains("no clear gaps"));
        In<System.Windows.Controls.ComboBox>("WantedKind").SelectedIndex = 0; In<System.Windows.Controls.ComboBox>("CoveringKind").SelectedIndex = 0;
        Check("changing back keeps both recordings", tune.Suggestion is { ImprovementDb: > 2 } && In<Button>("UseButton").IsEnabled);
        Check("estimates are pointed out", In<TextBlock>("WantedText").Text.Contains("Dashed parts"));
        if (shots is not null) { tune.ThemeMode = ThemeMode.Dark; Shot(tune, Path.Combine(shots, "tune.png")); }
        Click(In<Button>("UseButton")); Check("suggestion accepted", tune.Accepted is { Count: > 0 } && !tune.IsVisible);
        notes.Clear();

        // Volume
        var auto = Get<CheckBox>("AutoPreamp"); double before = ApoConfig.Preamp(P());
        auto.IsChecked = false; Click(auto); Check("manual volume starts equal", P().PreampDb == before && before < 0);
        Enter(Get<TextBox>("PreampBox"), "-9"); Check("manual volume applied", Eq().Contains("Preamp: -9 dB"));
        auto.IsChecked = true; Click(auto); Check("automatic again", P().PreampDb is null);

        // Profiles
        var name = Get<TextBox>("NameBox"); var shooter = P();
        Enter(name, "default"); Check("duplicate name refused", shooter.Name == "Shooter" && name.Text == "Shooter");
        Enter(name, "FPS"); Check("renamed", tray.Profiles.Find("FPS") == shooter && Eq().Contains("# Profile: FPS"));
        w.Select(tray.AddProfile(@"C:\x\other_game.exe")); Check("add profile for a program", name.Text == "other_game" && tray.Profiles.ForApp(@"D:\other_game.exe")?.Name == "other_game");
        w.DeleteCurrent(); Check("delete returns to default", tray.Profiles.Find("other_game") is null && name.Text == "Default");
        Check("default can't be deleted", !Get<Button>("DeleteButton").IsEnabled);
        Enter(name, "Everyday"); Check("default renamed", tray.Profiles.Default.Name == "Everyday" && Saved().DefaultProfile == "Everyday");

        // Import and export
        string share = Path.Combine(dir, "x.otomoeq"), junk = Path.Combine(dir, "junk.otomoeq");
        File.WriteAllText(junk, "junk");
        EditorWindow.Export(share, [shooter]);
        string said = w.Import([share, junk]);
        Check("import selects the new profile", name.Text == "FPS 2" && said.Contains("Added FPS 2.") && said.Contains("junk.otomoeq") && said.Contains("no_such_game.exe"));
        Check("import is saved", Saved().Find("FPS 2") is { Bands.Count: 1, Apps.Count: 0 });
        w.DeleteCurrent();

        // Game scan, on made-up folders
        string games = Path.Combine(dir, "games");
        void Exe(string path, int size = 10) { path = Path.Combine(games, path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, new byte[size]); }
        Exe(@"lib\steamapps\common\Big Shooter\BigShooter.exe"); Exe(@"lib\steamapps\common\Big Shooter\BS\Binaries\Win64\BS-Win64-Shipping.exe", 99);
        Exe(@"lib\steamapps\common\Big Shooter\Engine\Extras\Redist\UEPrereqSetup.exe", 500); Exe(@"lib\steamapps\common\Big Shooter\UnityCrashHandler64.exe", 500);
        Exe(@"loose\Tiny.Game\game.exe"); Exe(@"loose\Tiny.Game\unins000.exe", 50); Exe(@"loose\Racer 2\RC2AVX.exe", 60); Exe(@"loose\Racer 2\RC2.exe", 50); Exe(@"loose\Racer 2\Launcher.exe", 90);
        Directory.CreateDirectory(Path.Combine(games, @"steam\steamapps")); Directory.CreateDirectory(Path.Combine(games, "epic")); Directory.CreateDirectory(Path.Combine(games, @"riot\v.live"));
        File.WriteAllText(Path.Combine(games, @"steam\steamapps\libraryfolders.vdf"), $"\"0\" {{ \"path\"  \"{Path.Combine(games, "lib").Replace("\\", "\\\\")}\" }}");
        File.WriteAllText(Path.Combine(games, @"lib\steamapps\appmanifest_1.acf"), "\"appid\" \"1\"\n\"name\" \"Big Shooter™\"\n\"installdir\" \"Big Shooter\"");
        File.WriteAllText(Path.Combine(games, @"lib\steamapps\appmanifest_2.acf"), "\"appid\" \"228980\"\n\"name\" \"Redist\"\n\"installdir\" \"x\"");
        var steam = GameScan.Steam(Path.Combine(games, "steam")).ToList();
        Check("Steam library read", steam is [{ Name: "Big Shooter" }]);
        Check("real Unreal program picked", GameScan.Programs(steam[0], []).Select(Path.GetFileName).SequenceEqual(["BS-Win64-Shipping.exe"]));
        File.WriteAllText(Path.Combine(games, @"epic\a.item"), """{"DisplayName":"Epic Game","InstallLocation":"D:/Epic/Thing"}"""); File.WriteAllText(Path.Combine(games, @"epic\b.item"), "broken");
        Check("Epic read", GameScan.Epic(Path.Combine(games, "epic")).ToList() is [{ Name: "Epic Game", Folder: @"D:\Epic\Thing" }]);
        File.WriteAllText(Path.Combine(games, @"riot\v.live\v.live.product_settings.yaml"), "a: 1\nproduct_install_full_path: \"C:/Riot Games/VALORANT/live\"\n");
        Check("Riot read", GameScan.Riot(Path.Combine(games, "riot")).ToList() is [{ Name: "VALORANT", Folder: @"C:\Riot Games\VALORANT\live" }]);
        Check("title matching", GameScan.Resembles("cs2.exe", "Counter-Strike 2") && GameScan.Resembles("RainbowSix_DX11.exe", "Tom Clancy's Rainbow Six Siege") && !GameScan.Resembles("notes.exe", "Counter-Strike 2"));
        Check("folder above Unreal's", GameScan.FolderOf(@"D:\G\Ready Or Not\ReadyOrNot\Binaries\Win64\x.exe") == @"D:\G\Ready Or Not");
        var loose = GameScan.InFolder(Path.Combine(games, "loose"));
        Check("folder scan", loose.Select(g => g.Name).SequenceEqual(["Racer 2", "Tiny"]) && loose[0].Exes.SequenceEqual(["RC2AVX.exe", "RC2.exe"]) && loose[1].Exes is [var full] && full.EndsWith(@"Tiny.Game\game.exe") && Path.IsPathRooted(full));
        var shown = loose.Append(new Game("Owned", @"C:\o", "Steam", ["no_such_game.exe"])).ToList();
        GameScanWindow Scan() { var s = new GameScanWindow(tray, () => shown) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000 }; s.Show(); Pump(400); return s; }
        var scan = Scan();
        Check("scan window lists games", scan.Rows.Count == 3 && scan.Rows.Single(r => !r.Free).Detail.Contains("already in FPS"));
        scan.Rows[2].Chosen = true; scan.Rows[1].Chosen = false; scan.Rows[0].Chosen = false; scan.ShowCount();
        if (shots is not null) { scan.ThemeMode = ThemeMode.Dark; Shot(scan, Path.Combine(shots, "scan.png")); }
        scan.AddChosen(); scan.Close();
        Check("a profile per game", tray.Profiles.Find("Tiny") is { } tiny && tray.Profiles.ForApp(loose[1].Exes[0]) == tiny && tray.Profiles.ForApp(@"C:\other\game.exe") is null);
        scan = Scan(); scan.Rows.Single(r => r.Game.Name == "Racer 2").Chosen = true; ((System.Windows.Controls.ComboBox)scan.FindName("TargetBox")).SelectedIndex = 1; scan.AddChosen(); scan.Close();
        Check("added to an existing profile", shooter.Apps.SequenceEqual(["no_such_game.exe", "RC2AVX.exe", "RC2.exe"]));
        shooter.Apps.RemoveRange(1, 2); tray.Profiles.Profiles.Remove(tray.Profiles.Find("Tiny")!); tray.SetChanged(); w.Select(tray.Profiles.Default); notes.Clear();

        // Editing the file by hand while the window is open
        var outside = Saved(); outside.Find("FPS")!.Bands.Clear();
        File.WriteAllText(cfg.ProfilesFile, outside.ToJson()); Pump(900);
        w.Select(tray.Profiles.Find("FPS")!);
        Check("outside edit picked up", rows.Children.Count == 0 && Get<ListBox>("ProfileList").Items.Count == 2);

        Check("no note for renaming or outside edits", Notes() == "");

        // Microphone: "FPS" is selected and previewed, but the default profile is the active one
        string Mic() { Pump(700); // updates are slower while suppression is on
            return File.ReadAllText(cfg.MicFile); }
        w.ChooseMic("Microphone Test");
        var noise = Get<CheckBox>("NoiseBox"); noise.IsChecked = true; Click(noise);
        Check("previewed profile leaves the mic alone", Mic().Contains("suppression: off"));
        w.Select(tray.Profiles.Default); Check("switch is per profile", noise.IsChecked == false);
        noise.IsChecked = true; Click(noise);
        Check("active profile turns it on", Mic().Contains("Device: Microphone Test"));
        Check("mic saved", Saved() is { Microphone: "Microphone Test" } m && m.Default.NoiseSuppression && m.Find("FPS")!.NoiseSuppression);
        noise.IsChecked = false; Click(noise); Check("off again", Mic().Contains("suppression: off"));
        w.Select(tray.Profiles.Find("FPS")!);

        // Leaving the editor: the program in front really is another one here
        // If the person at this PC switches windows meanwhile, that reaches OtomoEQ too, so try again.
        bool InEditor(Func<bool> check)
        {
            int switches = 0;
            void Count() => switches++;
            tray.OtherFocused += Count;
            bool ok = false;
            for (int i = 0; i < 8 && !ok; i++) { switches = 0; w.SetInUse(false); w.SetInUse(true); ok = check(); if (!ok && switches == 0) break; }
            tray.OtherFocused -= Count;
            return ok;
        }
        w.AlwaysInUse = false;
        Check("previewed while in the editor", InEditor(() => Eq().Contains("# Profile: FPS")));
        tray.RefreshFocus();
        GetWindowThreadProcessId(GetForegroundWindow(), out int front);
        Check("tests never take focus", front != Environment.ProcessId);
        Check("another program gets the active profile", Eq().Contains("# Profile: Everyday") && !Status().Contains("hearing"));
        Check("preview resumes in the editor", InEditor(() => Eq().Contains("# Profile: FPS") && Status().Contains("hearing FPS")));
        w.AlwaysInUse = true;

        // Preview, hotkey
        var preview = Get<CheckBox>("PreviewBox"); preview.IsChecked = false; Click(preview);
        Check("preview off returns to automatic", Eq().Contains("# Profile: Everyday"));
        Check("hotkey accepted", tray.SetHotkey("Ctrl+Alt+Shift+F11") && tray.SetHotkey(""));
        string startupName = "OtomoEQ-uitest" + Environment.ProcessId;
        var startup = new Startup(startupName);
        Check("starts off", !startup.Enabled);
        startup.Enabled = true; Check("startup on", new Startup(startupName).Enabled);
        startup.Enabled = false; Check("startup off", !new Startup(startupName).Enabled);
        Console.WriteLine("outputs offered: " + string.Join(" | ", Endpoints.Outputs()));
        Console.WriteLine("mics offered: " + string.Join(" | ", Endpoints.Microphones()));
        w.Close();
    }
}
