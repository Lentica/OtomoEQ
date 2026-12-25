using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OtomoEQ.Core;
using Button = System.Windows.Controls.Button;

namespace OtomoEQ;

/// <summary>Records two game sounds and suggests bands that bring out the first one.</summary>
sealed partial class TuneWindow : Window
{
    const int LongestSeconds = 20, CountdownSeconds = 5;

    sealed class Slot(string noun, string keys, Button button, TextBlock text)
    {
        public readonly string Noun = noun, Keys = keys;
        public readonly Button Button = button;
        public readonly TextBlock Text = text;
        public bool HotkeyWorks;
        public SoundMatch.Spectrum? Sound;
        /// <summary>The recording, kept so that another choice in the list doesn't need a new one.</summary>
        public (float[] Samples, List<Band> HeardWith)? Raw;
    }

    readonly TrayApp _host;
    readonly Slot _wanted, _covering;
    readonly List<Hotkey> _hotkeys = [];
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly System.Diagnostics.Stopwatch _clock = new();
    Slot? _busy; // counting down or recording
    LoopbackRecorder? _recorder; // set while recording
    readonly bool _ready;
    (float[] Samples, string Name)? _last; // also when nothing was found in it
    bool _closed;
    /// <summary>Replaced in tests, which can't rely on what the PC is playing.</summary>
    internal Func<LoopbackRecorder, float[]> Capture = r => r.Record(TimeSpan.FromSeconds(LongestSeconds));

    /// <summary>The bands to use, once the user has accepted them.</summary>
    public List<Band>? Accepted { get; private set; }
    internal SoundMatch.Suggestion? Suggestion { get; private set; }

    public TuneWindow(TrayApp host, bool hotkeys = true)
    {
        _host = host;
        InitializeComponent();
        _ready = true;
        WantedDot.Background = new SolidColorBrush(SpectrumView.WantedColor);
        CoveringDot.Background = new SolidColorBrush(SpectrumView.CoveringColor);
        _wanted = new("the sound to hear", "Ctrl+Alt+1", WantedButton, WantedText);
        _covering = new("the sound that covers it", "Ctrl+Alt+2", CoveringButton, CoveringText);
        foreach (var slot in new[] { _wanted, _covering })
        {
            if (hotkeys)
            {
                var hotkey = new Hotkey(() => Toggle(slot, countdown: false));
                slot.HotkeyWorks = hotkey.Set(slot.Keys);
                _hotkeys.Add(hotkey);
            }
            slot.Text.Text = Hint(slot);
        }
        _tick.Tick += (_, _) => Progress();
        Closed += (_, _) => { _closed = true; _tick.Stop(); _recorder?.Stop(); foreach (var h in _hotkeys) h.Dispose(); };
        ShowState();
    }

    static string Hint(Slot slot) => slot.HotkeyWorks ? $"In the game, press {slot.Keys} to start and again to stop."
        : "Use the button, then switch to the game. The hotkey is taken by another program.";

    SoundKind KindOf(Slot slot) => slot == _wanted
        ? WantedKind.SelectedIndex switch { 0 => SoundKind.Footsteps, 1 => SoundKind.Gunshots, _ => SoundKind.Any }
        : CoveringKind.SelectedIndex == 0 ? SoundKind.Gunshots : SoundKind.Any;
    /// <summary>The covering sound is what plays between the wanted ones, so there's no second recording.</summary>
    bool UsesBackground => CoveringKind.SelectedIndex == 1;

    void Kind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var slot = sender == WantedKind ? _wanted : _covering;
        if (slot == _covering && UsesBackground) slot.Text.Text = "No recording needed. It's taken from the gaps in the first one.";
        else if (slot.Raw is { } raw) slot.Text.Text = Took(slot, slot.Sound = SoundMatch.Measure(raw.Samples, raw.HeardWith, KindOf(slot)), raw.Samples.Length);
        else slot.Text.Text = Hint(slot);
        Compare();
        ShowState();
    }

    string Took(Slot slot, SoundMatch.Spectrum? sound, int samples) => (sound, KindOf(slot)) switch
    {
        (null, SoundKind.Footsteps) => "Couldn't tell any steps from the background. Try a calmer spot or a harder floor, and keep walking for the full 20 s.",
        (null, _) => "Not enough sound to work with. Make the sound several times while it records.",
        (_, SoundKind.Footsteps) => $"Found {sound.Events} steps"
            + (sound.Events < 8 || sound.Events < 0.8 * samples / 2 / SoundMatch.Rate ? ", fewer than expected. A longer recording in a calmer spot is more reliable." : ".")
            + (sound.Measured!.All(m => m) ? "" : " Dashed parts are estimates, where the background hides them."),
        _ => "Recorded. You can record it again to replace it.",
    };

    void Wanted_Click(object sender, RoutedEventArgs e) => Toggle(_wanted, countdown: true);
    void Covering_Click(object sender, RoutedEventArgs e) => Toggle(_covering, countdown: true);

    /// <summary>Starts recording, or stops if this one is already under way.</summary>
    void Toggle(Slot slot, bool countdown)
    {
        if (_busy == slot)
        {
            if (_recorder is not null) _recorder.Stop();
            else { _tick.Stop(); _busy = null; slot.Text.Text = "Canceled."; ShowState(); }
            return;
        }
        if (_busy is not null || slot == _covering && UsesBackground) return;
        _busy = slot;
        _clock.Restart();
        ShowState();
        if (countdown) { _tick.Start(); Progress(); }
        else Record(slot);
    }

    void Progress()
    {
        if (_busy is not { } slot) return;
        if (_recorder is { } r)
        {
            int left = Math.Max(0, LongestSeconds - (int)_clock.Elapsed.TotalSeconds);
            slot.Text.Text = $"Recording, up to {left} s left. {(r.Level < 0.0002f ? "Nothing is playing." : "Sound is coming in.")}";
        }
        else if (_clock.Elapsed.TotalSeconds < CountdownSeconds)
            slot.Text.Text = $"Switch to the game. Recording starts in {CountdownSeconds - (int)_clock.Elapsed.TotalSeconds} s.";
        else Record(slot);
    }

    async void Record(Slot slot)
    {
        var recorder = _recorder = new LoopbackRecorder();
        var heardWith = _host.HeardBands.Select(b => b.Copy()).ToList();
        _clock.Restart();
        _tick.Start();
        ShowState();
        _host.Notify("Recording " + slot.Noun, slot.HotkeyWorks ? $"Press {slot.Keys} to stop" : $"Stops after {LongestSeconds} s", true);
        SoundMatch.Spectrum? sound = null;
        float[] samples = [];
        var kind = KindOf(slot);
        string? problem = null;
        try { sound = await Task.Run(() => SoundMatch.Measure(samples = Capture(recorder), heardWith, kind)); }
        catch (Exception e) { problem = "Windows didn't allow the recording. " + e.Message; }
        if (_closed) return;
        _tick.Stop();
        (_busy, _recorder) = (null, null);
        slot.Text.Text = problem ?? Took(slot, sound, samples.Length);
        if (samples.Length > 0) _last = (samples, kind.ToString().ToLowerInvariant());
        if (sound is null) problem ??= slot.Text.Text;
        else (slot.Sound, slot.Raw) = (sound, (samples, heardWith)); // a failed retry keeps the earlier recording
        _host.Notify(problem is null ? kind == SoundKind.Footsteps ? $"Found {sound!.Events} steps" : "Recorded" : "Recording didn't work", problem is not null ? "See the OtomoEQ window" : slot == _wanted && !UsesBackground && _covering.Sound is null && _covering.HotkeyWorks ? $"Next: {_covering.Keys} for the sound that covers it" : "Go back to OtomoEQ", problem is null);
        Compare();
        ShowState();
    }

    void Compare()
    {
        var covering = !UsesBackground ? _covering.Sound : _wanted.Sound?.Background is { } b ? new SoundMatch.Spectrum(b) : null;
        Chart.Show(_wanted.Sound, covering);
        Suggestion = null;
        ResultText.Text = "";
        if (_wanted.Sound is not null && covering is null && UsesBackground) ResultText.Text = "The first recording has no clear gaps to take the background from. Record it again with pauses, or choose another sound.";
        if (_wanted.Sound is null || covering is null) return;
        var s = SoundMatch.Suggest(_wanted.Sound, covering);
        if (s.Bands.Count == 0 || s.ImprovementDb < 0.2)
        {
            ResultText.Text = "These two sounds use the same frequencies, so an EQ can't separate them. A night mode or low dynamic range setting in the game may help more.";
            return;
        }
        Suggestion = s;
        ResultText.Text = "Suggested: " + string.Join(", ", s.Bands.Select(Describe)) + ".\n"
            + $"Compared with the other sound, the one you want gets about {Text(s.ImprovementDb)} dB louder. "
            + (s.ImprovementDb >= 4 ? "That's a clear difference." : s.ImprovementDb >= 2 ? "You should notice that." : s.ImprovementDb >= 1 ? "That's a small difference."
                : "You'll hardly notice that while both play, because they're strong at the same frequencies. A night mode in the game may help more.")
            + (s.ImprovementDb < 1 && !UsesBackground && _wanted.Sound.Background is not null ? " To hear quiet steps when nobody is shooting, choose Background noise as the second sound. You don't need to record again." : "");

        static string Describe(Band b) => $"{(b.Gain > 0 ? "+" : "−")}{Text(Math.Abs(b.Gain))}\u00A0dB {(b.Type == BandType.LowShelf ? "below" : "around")} {(b.Freq >= 1000 ? Text(b.Freq / 1000) + "\u00A0kHz" : Text(b.Freq) + "\u00A0Hz")}";
        static string Text(double v) => v.ToString("0.#", CultureInfo.CurrentCulture);
    }

    void ShowState()
    {
        foreach (var slot in new[] { _wanted, _covering })
        {
            slot.Button.Content = _busy == slot ? (_recorder is null ? "Cancel" : "Stop") : slot.Sound is null ? "Record" : "Record again";
            slot.Button.IsEnabled = (_busy is null || _busy == slot) && !(slot == _covering && UsesBackground);
        }
        WantedKind.IsEnabled = CoveringKind.IsEnabled = _busy is null;
        SaveButton.IsEnabled = _last is not null && _busy is null;
        UseButton.IsEnabled = Suggestion is not null && _busy is null;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_last is not { } last) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = $"OtomoEQ {last.Name} {DateTime.Now:yyyy-MM-dd HHmm}.wav", Filter = "Sound|*.wav", DefaultExt = ".wav" };
        if (dialog.ShowDialog(this) != true) return;
        try { SaveWav(dialog.FileName, last.Samples); }
        catch (Exception x) when (x is System.IO.IOException or UnauthorizedAccessException) { System.Windows.MessageBox.Show(this, "The recording couldn't be saved. " + x.Message, "OtomoEQ"); }
    }

    /// <summary>32-bit float stereo, so quiet sounds keep their detail.</summary>
    internal static void SaveWav(string path, float[] samples)
    {
        using var w = new System.IO.BinaryWriter(System.IO.File.Create(path));
        int bytes = samples.Length * 4;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)3); w.Write((short)2);
        w.Write(SoundMatch.Rate); w.Write(SoundMatch.Rate * 8); w.Write((short)8); w.Write((short)32); w.Write("data"u8); w.Write(bytes);
        w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
    }

    void Use_Click(object sender, RoutedEventArgs e)
    {
        Accepted = Suggestion?.Bands;
        Close();
    }
}
