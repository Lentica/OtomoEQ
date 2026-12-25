using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using OtomoEQ.Core;

namespace OtomoEQ;

sealed class TrayApp : IDisposable
{
    readonly ApoConfig _apo;
    readonly bool _apoSupportsPlugin;
    readonly NotifyIcon _tray = new() { Visible = true, ContextMenuStrip = new ContextMenuStrip() };
    readonly ForegroundWatcher _watcher;
    readonly FileSystemWatcher _files;
    readonly System.Windows.Forms.Timer _reload = new() { Interval = 300 };
    // Dragging a band changes it many times a second; Equalizer APO reloads on every write.
    readonly System.Windows.Forms.Timer _applySoon = new() { Interval = 100 }, _saveSoon = new() { Interval = 500 };
    // Audio devices can take a moment to appear after signing in to Windows.
    readonly System.Windows.Forms.Timer _checkDevices = new() { Interval = 10_000 };
    readonly Hotkey _hotkey;
    EditorWindow? _editor;
    Toast? _toast;
    (Profile Profile, string Name, bool Bypassed)? _announced;
    /// <summary>Shows a title, a detail and whether the EQ is on. Replaced in tests.</summary>
    internal Action<string, string, bool> Notify;
    string _savedText = "";
    readonly List<string> _recent = []; // programs that had focus lately, newest first
    readonly Icon _on = DrawIcon(Color.FromArgb(70, 200, 130)), _idle = DrawIcon(Color.Gainsboro), _off = DrawIcon(Color.DimGray);
    readonly ProfileSelector _selector;
    ProfileSet _profiles;

    /// <summary>The entry that starts OtomoEQ when the user signs in.</summary>
    public Startup Startup { get; init; } = new("OtomoEQ");

    public event Action? QuitRequested;
    /// <summary>profiles.json was changed outside the editor, so every Profile object is new.</summary>
    public event Action? ProfilesReplaced;

    /// <summary>The active profile, or what is heard, may have changed.</summary>
    public event Action? StateChanged;

    /// <summary>The profile in charge, whatever the editor is previewing. Null while bypassed.</summary>
    public Profile? Active => _selector.Bypassed ? null : _selector.Assigned;
    /// <summary>The master switch. Off leaves the user's own Equalizer APO settings and the microphone alone.</summary>
    public bool EqOn => !_selector.Bypassed;
    bool Previewing => _selector.Current is { } heard && heard != _selector.Assigned;

    /// <summary>Which profile is active and why, and what is heard if that's something else.</summary>
    public string Status
    {
        get
        {
            string name = _selector.Assigned.Name;
            if (_selector.Bypassed) return $"EQ is off, so you hear only your own Equalizer APO settings. {name} applies when you turn it back on.";
            string why = _selector.ActiveExe is { } exe ? $"{name} is active because {exe} is running."
                : _selector.Pinned is not null ? $"{name} is active because you picked it in the tray menu."
                : $"{name} is active because no other profile applies.";
            return Previewing ? $"{why} You're hearing {_selector.Current!.Name} while you edit it." : why;
        }
    }

    /// <summary>Bands that are heard right now.</summary>
    public IReadOnlyList<Band> HeardBands => _selector.Current?.Bands ?? [];

    /// <summary>The user is in another program.</summary>
    public event Action? OtherFocused;
    internal void RefreshFocus() => _watcher.Refresh();

    public ProfileSet Profiles => _profiles;
    public IReadOnlyList<string> Recent => _recent;
    public bool NoisePluginInstalled => File.Exists(_apo.NoisePlugin);
    /// <summary>Why noise suppression can't be used on this PC, or null if it can.</summary>
    public string? NoiseProblem => !NoisePluginInstalled ? "The RNNoise plugin is missing: " + NoisePluginPath
        : !_apoSupportsPlugin ? $"Needs Equalizer APO {Apo.PluginMinimum} or newer. Update it, then restart OtomoEQ." : null;
    public string NoisePluginPath => _apo.NoisePlugin;
    public string ConfigDir => Path.GetDirectoryName(_apo.MainFile)!;

    public TrayApp(ApoConfig apo, Version? apoVersion)
    {
        _apo = apo;
        Notify = (title, detail, on) => (_toast ??= new Toast()).Show(title, detail, on);
        _apoSupportsPlugin = apoVersion >= Apo.PluginMinimum;
        bool added = apo.Install();
        if (!File.Exists(apo.ProfilesFile))
            Save(new ProfileSet { Profiles = [new Profile { Name = "Default" }] });
        try { _profiles = Load(); }
        catch (Exception e) { _profiles = new ProfileSet(); _fileHasMistake = true; Warn("profiles.json has a mistake", e.Message); }
        _selector = new ProfileSelector(_profiles);

        _hotkey = new Hotkey(ToggleBypass);
        SetHotkey(_profiles.BypassHotkey);
        _applySoon.Tick += (_, _) => { _applySoon.Stop(); Apply(); };
        _saveSoon.Tick += (_, _) => FlushSave();

        _watcher = new ForegroundWatcher();
        // First, so switching from the editor to a game goes straight to the right profile.
        _watcher.OtherFocused += () => OtherFocused?.Invoke();
        _watcher.Focused += OnFocused;
        _watcher.Exited += pid =>
        {
            _selector.OnExit(pid);
            _watcher.Refresh();
            Apply();
        };

        // Editors save in several steps, so wait for the file to settle.
        _reload.Tick += (_, _) => { _reload.Stop(); Reload(); };
        var ui = SynchronizationContext.Current!;
        _files = new FileSystemWatcher(apo.AppDir, "profiles.json");
        FileSystemEventHandler changed = (_, _) => ui.Post(_ => { _reload.Stop(); _reload.Start(); }, null);
        _files.Changed += changed;
        _files.Created += changed;
        _files.Renamed += (s, e) => changed(s, e);
        _files.EnableRaisingEvents = true;

        _tray.DoubleClick += (_, _) => OpenEditor();
        _tray.ContextMenuStrip!.Opening += (_, e) => { BuildMenu(); e.Cancel = false; };
        _checkDevices.Tick += (_, _) =>
        {
            _checkDevices.Stop();
            if (Endpoints.Outputs().Count == 0)
                Warn("OtomoEQ can't change your sound yet", "No connected output is ticked in Equalizer APO. Right-click the tray icon to choose devices.");
        };
        _checkDevices.Start();
        _watcher.Refresh();
        Apply();
        if (added) _tray.ShowBalloonTip(5000, "OtomoEQ is running", "Right-click the tray icon to add a profile for a program.", ToolTipIcon.Info);
    }

    internal void OnFocused(int pid, string exe)
    {
        if (!Path.GetFileName(exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            _recent.RemoveAll(r => r.Equals(exe, StringComparison.OrdinalIgnoreCase));
            _recent.Insert(0, exe);
            if (_recent.Count > 8) _recent.RemoveAt(8);
        }
        _selector.OnFocus(pid, exe);
        Apply();
    }

    void Apply()
    {
        _watcher.WatchExit(_selector.ActivePid);
        var p = _selector.Current;
        bool quiet = _selector.Assigned.NoiseSuppression && _profiles.Microphone is not null && NoiseProblem is null;
        // Each reload restarts RNNoise and costs about 30 ms of voice, so dragging a band must reload less often.
        _applySoon.Interval = quiet ? 500 : 100;
        try
        {
            _apo.Apply(p);
            _apo.ApplyMic(quiet ? _profiles.Microphone : null);
        }
        catch (Exception e) { Warn("Couldn't change the EQ", e.Message); return; }
        string text = "OtomoEQ: " + (p is null ? "EQ off" : p.Name + (Previewing ? " (previewing)" : _selector.Pinned is null ? "" : " (manual)")) + (quiet ? "\nMic noise suppression on" : "");
        _tray.Text = text.Length > 127 ? text[..127] : text;
        _tray.Icon = p is null ? _off : p == _profiles.Default ? _idle : _on;
        StateChanged?.Invoke();
        Announce();
    }

    /// <summary>Tells the user about a switch. Previewing, renaming and starting up aren't switches.</summary>
    void Announce()
    {
        var now = (Profile: _selector.Assigned, _selector.Assigned.Name, _selector.Bypassed);
        var before = _announced;
        _announced = now;
        if (before is not { } old || !_profiles.ShowSwitches) return;
        // Reloading the file makes new objects with the same names; renaming keeps the object.
        bool sameProfile = old.Profile == now.Profile || old.Name == now.Name;
        if (old.Bypassed != now.Bypassed && now.Bypassed) Notify("EQ off", "Your own Equalizer APO settings still apply", false);
        else if (!now.Bypassed && (old.Bypassed || !sameProfile)) Notify(now.Name, "EQ profile active", true);
    }

    ProfileSet Load() => ProfileSet.Parse(File.ReadAllText(_apo.ProfilesFile));
    void Save(ProfileSet set)
    {
        _savedText = set.ToJson();
        ApoConfig.WriteFile(_apo.ProfilesFile, new UTF8Encoding(false).GetBytes(_savedText));
    }

    void FlushSave()
    {
        if (!_saveSoon.Enabled) return;
        _saveSoon.Stop();
        try { Save(_profiles); }
        catch (Exception e) { Warn("Couldn't save the profiles", e.Message); }
    }

    /// <summary>Call after editing a profile: it is heard within 100 ms and saved shortly after.</summary>
    public void Changed()
    {
        if (!_applySoon.Enabled) _applySoon.Start();
        _saveSoon.Stop();
        _saveSoon.Start();
    }

    /// <summary>Call after adding or removing profiles or programs, which can change which one applies.</summary>
    public void SetChanged()
    {
        _selector.Update(_profiles);
        Changed();
    }

    public void Preview(Profile? profile) { _selector.Preview = profile; Apply(); }

    public void Rename(Profile profile, string name)
    {
        if (_selector.Pinned == profile.Name) _selector.Pinned = name;
        if (_profiles.Default == profile) _profiles.DefaultProfile = name;
        profile.Name = name;
        Changed();
    }

    /// <summary>Returns false if the hotkey isn't valid or another program already uses it.</summary>
    public bool SetHotkey(string keys)
    {
        bool ok = _hotkey.Set(keys);
        if (!ok) Warn("EQ on/off hotkey not available", $"{keys} isn't valid or another program uses it.");
        return ok;
    }

    // A hotkey press must not replace a file the user still has to correct.
    bool _fileHasMistake;

    internal void ToggleBypass()
    {
        _selector.Bypassed = !_selector.Bypassed;
        Apply();
        if (_fileHasMistake) return;
        _saveSoon.Stop();
        _saveSoon.Start();
    }

    void Reload()
    {
        try
        {
            if (File.ReadAllText(_apo.ProfilesFile) == _savedText) { _fileHasMistake = false; return; } // our own save
            var set = Load();
            _fileHasMistake = false;
            _saveSoon.Stop();
            _savedText = "";
            _profiles = set;
        }
        catch (Exception e) { _fileHasMistake = true; Warn("profiles.json has a mistake, still using the previous version", e.Message); return; }
        SetHotkey(_profiles.BypassHotkey);
        _selector.Preview = null;
        _selector.Update(_profiles);
        ProfilesReplaced?.Invoke();
        _watcher.Refresh();
        Apply();
    }

    /// <summary>Adds a profile for a program and returns it.</summary>
    public Profile AddProfile(string? exe)
    {
        var p = new Profile { Name = _profiles.UniqueName(exe is null ? "New profile" : Path.GetFileNameWithoutExtension(exe)) };
        if (exe is not null) p.Apps.Add(Path.GetFileName(exe));
        _profiles.Profiles.Add(p);
        SetChanged();
        _watcher.Refresh(); // the program may be in front right now
        return p;
    }

    /// <summary>Adds games to one profile, or gives each its own when null. Programs that already have a profile are left there.</summary>
    public void AddGames(IEnumerable<Game> games, Profile? to)
    {
        foreach (var game in games)
        {
            var exes = game.Exes.Where(e => Owner(e) is null).ToList();
            if (exes.Count == 0) continue;
            var p = to;
            if (p is null) _profiles.Profiles.Add(p = new Profile { Name = _profiles.UniqueName(game.Name) });
            p.Apps.AddRange(exes);
        }
        SetChanged();
        _watcher.Refresh(); // one of them may be in front right now
    }

    /// <summary>The profile that already has this program, listed by name or by full path.</summary>
    public Profile? Owner(string exe) => _profiles.ForApp(exe) ?? _profiles.Profiles.FirstOrDefault(p => p.Apps.Contains(exe, StringComparer.OrdinalIgnoreCase));

    public EditorWindow OpenEditor(Profile? select = null)
    {
        if (_editor is null)
        {
            _editor = new EditorWindow(this);
            _editor.Closed += (_, _) => { _editor = null; Preview(null); FlushSave(); };
            _editor.Show();
        }
        if (_editor.WindowState == System.Windows.WindowState.Minimized) _editor.WindowState = System.Windows.WindowState.Normal;
        _editor.Activate();
        _editor.Select(select ?? _selector.Current ?? _profiles.Default);
        return _editor;
    }

    public void OpenEditor() => OpenEditor(null);

    void BuildMenu()
    {
        var items = _tray.ContextMenuStrip!.Items;
        while (items.Count > 0) items[0].Dispose();

        void Add(ToolStripItemCollection to, string text, Action click, bool isChecked = false) =>
            to.Add(new ToolStripMenuItem(text.Replace("&", "&&"), null, (_, _) => click()) { Checked = isChecked });

        Add(items, "Open editor", OpenEditor);
        items[0].Font = new Font(items[0].Font, FontStyle.Bold);
        items.Add(new ToolStripMenuItem(_tray.Text.Replace("\n", ", ").Replace("&", "&&")) { Enabled = false });
        if (Endpoints.Outputs().Count == 0) Add(items, "No outputs ticked in Equalizer APO. Choose devices...", ChooseDevices);
        items.Add(new ToolStripSeparator());
        Add(items, "Switch automatically", () => { _selector.Pinned = null; Apply(); }, _selector.Pinned is null);
        foreach (var p in _profiles.Profiles)
            Add(items, p.Name + (p == Active ? "  (active)" : ""), () => { _selector.Pinned = p.Name; Apply(); }, p.Name == _selector.Pinned);
        items.Add(new ToolStripSeparator());
        Add(items, "EQ on", ToggleBypass, EqOn);
        items.Add(new ToolStripSeparator());
        var add = new ToolStripMenuItem("Add profile for");
        foreach (var exe in _recent.Where(r => _profiles.ForApp(r) is null)) Add(add.DropDownItems, Path.GetFileName(exe), () => OpenEditor(AddProfile(exe)));
        add.Enabled = add.DropDownItems.Count > 0;
        items.Add(add);
        items.Add(new ToolStripSeparator());
        Add(items, "Show profile switches on screen", () => { _profiles.ShowSwitches = !_profiles.ShowSwitches; Changed(); }, _profiles.ShowSwitches);
        Add(items, "Start with Windows", () => Startup.Enabled = !Startup.Enabled, Startup.Enabled);
        items.Add(new ToolStripSeparator());
        Add(items, "Remove from Equalizer APO and quit", () =>
        {
            FlushSave();
            try { _apo.Uninstall(); _removed = true; QuitRequested?.Invoke(); }
            catch (Exception e) { Warn("Couldn't clean up config.txt", e.Message); }
        });
        Add(items, "Quit", () => QuitRequested?.Invoke());
    }

    void ChooseDevices()
    {
        try { Apo.OpenDeviceSelector(); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { } // the user said no to the admin prompt
        catch (Exception e) { Warn("Couldn't open Device Selector", e.Message); }
    }

    bool _removed;

    void Warn(string title, string text) => _tray.ShowBalloonTip(8000, title, text, ToolTipIcon.Warning);

    public void Dispose()
    {
        _editor?.Close();
        _toast?.Close();
        FlushSave();
        _files.Dispose();
        _hotkey.Dispose();
        _applySoon.Dispose();
        _saveSoon.Dispose();
        _checkDevices.Dispose();
        _watcher.Dispose();
        _reload.Dispose();
        // Don't leave a game's settings on when nothing is running to change it back.
        if (!_removed) try { _apo.Apply(null); _apo.ApplyMic(null); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        _tray.Dispose();
    }

    static Icon DrawIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        using (var brush = new SolidBrush(color))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int[] heights = [12, 24, 18, 28];
            for (int i = 0; i < 4; i++) g.FillRectangle(brush, 2 + i * 7.5f, 30 - heights[i], 5.5f, heights[i]);
        }
        IntPtr h = bmp.GetHicon();
        try { using var shared = Icon.FromHandle(h); return (Icon)shared.Clone(); }
        finally { DestroyIcon(h); }
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
}
