using System.Globalization;
using System.Text;
using OtomoEQ.Core;

// Indonesian and most European locales write decimals with a comma, which Equalizer APO would misread.
CultureInfo.CurrentCulture = new CultureInfo("id-ID");
int failed = 0, passed = 0;
void Check(string name, bool ok) { if (ok) passed++; else { failed++; Console.WriteLine("FAIL  " + name); } }
bool Throws(Action a) { try { a(); return false; } catch { return true; } }

var shooter = new Profile { Name = "Shooter", Apps = ["game.exe"], Bands = [new() { Freq = 2500.5, Gain = 6, Q = 1.41 }] };
var music = new Profile { Name = "Music", Apps = [@"C:\Apps\Player.exe"], Bands = [new() { Type = BandType.LowShelf, Freq = 100, Gain = -3, Q = 0.7 }] };
var set = new ProfileSet { Profiles = [new() { Name = "Default" }, shooter, music] };

// Rendering
string r = ApoConfig.Render(shooter);
Check("decimal point", r.Contains("Filter: ON PK Fc 2500.5 Hz Gain 6 dB Q 1.41\r\n"));
Check("auto preamp", r.Contains("Preamp: -6 dB\r\n") || r.Contains("Preamp: -6.1 dB\r\n"));
Check("order", r.IndexOf("Device: all") < r.IndexOf("Stage: post-mix") && r.IndexOf("Channel: all") < r.IndexOf("Preamp:"));
Check("cut needs no preamp", !ApoConfig.Render(music).Contains("Preamp"));
Check("device limit", ApoConfig.Render(new() { Name = "x", Devices = ["D10s", "SXFI AMP"] }).Contains("Device: D10s; SXFI AMP\r\n"));
Check("no line injection", !ApoConfig.Render(new() { Name = "x\r\nPreamp: 30 dB" }).Contains("\nPreamp"));
Check("bypass has no commands", ApoConfig.Render(null).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).All(l => l[0] == '#'));

// Response
double G(BandType t, double g, double f) => Response.GainDb([new() { Type = t, Freq = 1000, Gain = g, Q = 0.707 }], f);
Check("peak centre", Math.Abs(G(BandType.Peak, 6, 1000) - 6) < 0.001);
Check("low shelf", Math.Abs(G(BandType.LowShelf, 6, 20) - 6) < 0.05 && Math.Abs(G(BandType.LowShelf, 6, 15000)) < 0.05);
Check("high shelf", Math.Abs(G(BandType.HighShelf, 6, 20)) < 0.05 && Math.Abs(G(BandType.HighShelf, 6, 15000) - 6) < 0.05);
Check("overlapping boosts add", Response.PeakDb([new() { Gain = 4 }, new() { Gain = 4 }]) > 7.9);

// Sharing
{
    var mine = new Profile { Name = "My EQ", Apps = [@"C:\Users\me\Fancy.exe", @"D:\X\Game.exe", "b.exe"], Devices = ["D10s"], LayerFile = "mine.txt", NoiseSuppression = true, PreampDb = -3, Bands = [new() { Type = BandType.HighShelf, Freq = 8000, Gain = 2.5, Q = 0.7 }] };
    string shared = ProfileShare.Export([mine]);
    Check("export leaves out private details", !new[] { "Users", "D10s", "mine.txt", "oise", "Game.exe" }.Any(shared.Contains));
    var to = new ProfileSet { Profiles = [new() { Name = "Default" }, new() { Name = "my eq", Apps = ["B.EXE"] }] };
    var result = ProfileShare.Import(shared, to);
    var got = to.Profiles[^1];
    Check("import round trip", got is { Name: "My EQ 2", PreampDb: -3 } && got.Apps.SequenceEqual(["Fancy.exe"]) && got.Bands[0] is { Type: BandType.HighShelf, Freq: 8000, Gain: 2.5, Q: 0.7 });
    Check("taken program reported", result.TakenApps.SequenceEqual(["b.exe"]) && result.Louder.Count == 0);
    Check("imported set still valid", ProfileSet.Parse(to.ToJson()).Profiles.Count == 3);
    string File(string profile) => $$"""{"otomoEq":1,"profiles":[{{profile}}]}""";
    int count = to.Profiles.Count;
    foreach (string bad in new[] { "", "hello", "null", "{}", "[]", """{"otomoEq":2,"profiles":[]}""", """{"appEq":2,"profiles":[{"name":"x"}]}""", File(""), File("null"), File("""{"name":"x","layerFile":"..\\..\\x.txt"}"""), File("""{"name":"x","bands":[null]}"""), File("""{"name":"x","apps":[null]}"""),
        File("""{"name":"ok"},{"name":"x","bands":[{"gain":99}]}"""), File("""{"name":"x","preampDb":60}"""), File("""{"name":"x","bands":[{"freq":1e999}]}""") })
        try { ProfileShare.Import(bad, to); Check("refused: " + bad, false); }
        catch (System.Text.Json.JsonException) { Check("nothing added", to.Profiles.Count == count); }
        catch (Exception e) { Check($"{e.GetType().Name} for {bad}", false); }
    var fromAppEq = ProfileShare.Import("""{"appEq":1,"profiles":[{"name":"Older file"}]}""", to);
    Check("AppEQ files still import", fromAppEq.Added[0].Name == "Older file" && !ProfileShare.Export(to.Profiles).Contains("appEq"));
    var odd = ProfileShare.Import(File("""{"name":" a\r\nInclude: x ","apps":["..\\..\\evil.exe","x.txt","a|b.exe","game.exe"],"preampDb":10,"bands":[{"gain":5}]}"""), to);
    Check("odd content cleaned", odd.Added[0].Name == "aInclude: x" && odd.Added[0].Apps.SequenceEqual(["evil.exe"]) && odd.Louder.Count == 1);
}

// Tuning from recorded sound
{
    // Noise through a band filter, in bursts of 80 ms every 400 ms or without gaps, over a faint background.
    float[] Sound(double freq, double q, double level, bool bursts, double seconds = 8, double? second = null)
    {
        var random = new Random(1);
        var x = new float[(int)(seconds * SoundMatch.Rate) * 2];
        foreach (double f in second is { } other ? new[] { freq, other } : [freq])
        {
            double w = 2 * Math.PI * f / SoundMatch.Rate, alpha = Math.Sin(w) / (2 * q), z1 = 0, z2 = 0, a0 = 1 + alpha;
            for (int i = 0; i < x.Length / 2; i++)
            {
                double n = random.NextDouble() * 2 - 1, y = alpha / a0 * n + z1;
                z1 = 2 * Math.Cos(w) / a0 * y + z2; z2 = -alpha / a0 * n - (1 - alpha) / a0 * y;
                double on = !bursts || i % (SoundMatch.Rate * 4 / 10) < SoundMatch.Rate * 8 / 100 ? level : 0;
                x[2 * i] += (float)(y * on + n * 1e-4); x[2 * i + 1] += (float)(y * on + n * 1e-4);
            }
        }
        return x;
    }
    double Peak(SoundMatch.Spectrum sp) => SoundMatch.Centers[Array.IndexOf(sp.Db, sp.Db.Max())];
    var steps = SoundMatch.Measure(Sound(2500, 1.5, 0.1, true), [])!;
    var rumble = SoundMatch.Measure(Sound(80, 1, 0.5, false), [])!;
    Check("finds where a sound is", Peak(steps) is > 1900 and < 3300 && Peak(rumble) is > 60 and < 110);
    var fit = SoundMatch.Suggest(steps, rumble);
    Check("rumble under steps: cut lows, lift steps", fit.Bands[0] is { Type: BandType.LowShelf, Gain: <= -2 } && Response.GainDb(fit.Bands, 2500) > Response.GainDb(fit.Bands, 80) + 5 && fit.ImprovementDb > 2);
    var shots = SoundMatch.Measure(Sound(700, 0.8, 0.6, true), [])!;
    fit = SoundMatch.Suggest(steps, shots);
    Check("shots below steps", Response.GainDb(fit.Bands, 2500) > Response.GainDb(fit.Bands, 600) + 2 && fit.ImprovementDb > 1);
    fit = SoundMatch.Suggest(shots, steps);
    Check("and the other way round", Response.GainDb(fit.Bands, 600) > Response.GainDb(fit.Bands, 2500) + 2 && fit.ImprovementDb > 1);
    fit = SoundMatch.Suggest(steps, SoundMatch.Measure(Sound(2500, 1.5, 0.4, true), [])!);
    Check("same sound twice has nothing to gain", fit.Bands.Count == 0 && Math.Abs(fit.ImprovementDb) < 0.5);
    fit = SoundMatch.Suggest(SoundMatch.Measure(Sound(9000, 2, 0.1, true), [])!, SoundMatch.Measure(Sound(6000, 1, 0.4, true, second: 100), [])!);
    Check("suggestions stay moderate", fit.Bands.All(b => Math.Abs(b.Gain) <= 6) && SoundMatch.Centers.Where(f => f > 4500).All(f => Response.GainDb(fit.Bands, f) > -4));
    fit = SoundMatch.Suggest(steps, SoundMatch.Measure(Sound(120, 4, 0.6, true), [])!);
    Console.WriteLine("steps over a 120 Hz thump: " + string.Join(", ", fit.Bands.Select(b => $"{b.Type} {b.Freq} {b.Gain}")) + $", {fit.ImprovementDb:0.0} dB");
    Check("a thump right above the lows is cut well", fit.ImprovementDb > 2.5);
    // Steps every 0.55 s, each a little different, in wind that swells. stepDb is their level against the wind.
    float[] Walk(double stepDb, int seed, bool steps = true, double seconds = 15, int scuffMs = 0)
    {
        var random = new Random(seed);
        int count = (int)(seconds * SoundMatch.Rate), every = scuffMs > 0 ? SoundMatch.Rate * 85 / 100 : SoundMatch.Rate * 55 / 100, scuff = scuffMs * 48;
        double[] wind = new double[count], step = new double[count];
        double low = 0, slow = 0, z1 = 0, z2 = 0, w = 2 * Math.PI * 1800 / SoundMatch.Rate, alpha = Math.Sin(w) / 1.6, loud = 0;
        for (int i = 0; i < count; i++)
        {
            double n = random.NextDouble() * 2 - 1, m = random.NextDouble() * 2 - 1;
            low += 0.03 * (n - low); slow += 0.0001 * (m - slow);
            wind[i] = (low + 0.03 * n) * (1 + 0.4 * Math.Sin(2 * Math.PI * 0.23 * i / SoundMatch.Rate) + 8 * slow);
            if (i % every == 0) loud = 0.8 + 0.4 * random.NextDouble();
            double y = alpha / (1 + alpha) * m + z1;
            z1 = 2 * Math.Cos(w) / (1 + alpha) * y + z2; z2 = -alpha / (1 + alpha) * m - (1 - alpha) / (1 + alpha) * y;
            // A crouched step swells and fades; a normal one hits and rings out.
            step[i] = y * loud * (scuffMs == 0 ? Math.Exp(-(i % every) / (0.03 * SoundMatch.Rate)) : i % every < scuff ? Math.Pow(Math.Sin(Math.PI * (i % every) / scuff), 2) : 0);
        }
        double Rms(double[] v, int len) => Math.Sqrt(v.Take(len).Average(q => q * q));
        double gain = steps ? Rms(wind, count) / Rms(step, scuffMs > 0 ? scuff : SoundMatch.Rate / 20) * Math.Pow(10, stepDb / 20) : 0;
        var x = new float[count * 2];
        for (int i = 0; i < count; i++) x[2 * i] = x[2 * i + 1] = (float)(0.02 * (wind[i] + gain * step[i]));
        return x;
    }
    // How far the measured balance is from the steps on their own, over the bands that matter.
    var alone = SoundMatch.Measure(Sound(1800, 0.8, 0.1, true), [], SoundKind.Gunshots)!;
    double Off(SoundMatch.Spectrum? sp)
    {
        if (sp is null) return 99;
        var at = Enumerable.Range(0, SoundMatch.Centers.Length).Where(i => SoundMatch.Centers[i] is > 700 and < 4500).ToArray();
        double shift = at.Average(i => sp.Db[i] - alone.Db[i]);
        return Math.Sqrt(at.Average(i => Math.Pow(sp.Db[i] - alone.Db[i] - shift, 2)));
    }
    foreach (double db in new[] { 0.0, -6, -12, -15, -18 })
    {
        var now = Enumerable.Range(1, 5).Select(k => SoundMatch.Measure(Walk(db, k), [], SoundKind.Footsteps)).ToList();
        var before = Enumerable.Range(1, 5).Select(k => SoundMatch.Measure(Walk(db, k), [], SoundKind.Gunshots)).ToList();
        string Peaks(IEnumerable<SoundMatch.Spectrum?> l) => string.Join("/", l.Select(q => q is null ? "-" : $"{Peak(q):0}"));
        Console.WriteLine($"steps {db} dB: new finds {string.Join("/", now.Select(q => q?.Events ?? 0))} of 28, off {now.Average(Off):0.0} dB, peak {Peaks(now)}; old off {before.Average(Off):0.0} dB, peak {Peaks(before)}");
        if (db >= -12) Check($"quiet steps at {db} dB", now.Count(q => q is { Events: >= 8 and <= 32 } && Off(q) < 3.5 && Peak(q) is > 1000 and < 3300) >= (db > -12 ? 5 : 4));
    }
    foreach (int ms in new[] { 150, 250, 350 })
        foreach (double db in new[] { 0.0, -6, -10 })
        {
            var now = Enumerable.Range(1, 6).AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(k => SoundMatch.Measure(Walk(db, k, scuffMs: ms), [], SoundKind.Footsteps)).ToList();
            Console.WriteLine($"scuffs of {ms} ms at {db} dB: finds {string.Join("/", now.Select(q => q?.Events ?? 0))} of 18, off {now.Average(Off):0.0} dB");
            if (db >= -6) Check($"scuffs of {ms} ms at {db} dB", now.All(q => q is { Events: >= 12 and <= 21 } && Off(q) < 3.5));
        }
    var walk = SoundMatch.Measure(Walk(-6, 1), [], SoundKind.Footsteps)!;
    fit = SoundMatch.Suggest(walk, new(walk.Background!));
    Console.WriteLine("steps over the wind between them: " + string.Join(", ", fit.Bands.Select(b => $"{b.Type} {b.Freq} {b.Gain}")) + $", {fit.ImprovementDb:0.0} dB");
    Check("quiet steps brought out of the wind", fit.ImprovementDb > 1 && Response.GainDb(fit.Bands, 2000) > Response.GainDb(fit.Bands, 150) + 4);
    foreach (double hz in new[] { 200.0, 400, 1000, 2500, 5000 })
    foreach (int length in new[] { 1500, 4800, 7000 })
    {
        var tone = new float[SoundMatch.Rate * 2 * 4];
        for (int i = 0; i < tone.Length / 2; i++) tone[2 * i] = tone[2 * i + 1] = i % 19200 is >= 6000 && i % 19200 < 6000 + length ? (float)(0.1 * Math.Sin(2 * Math.PI * hz * i / SoundMatch.Rate)) : 0;
        int found = SoundMatch.Measure(tone, [], SoundKind.Footsteps)?.Events ?? 0;
        Console.WriteLine($"steps in silence at {hz} Hz, {length / 48} ms: {found} of 10");
        Check("each sound counted once", found == 10);
    }
    // Crouched steps and gunshots from a real game, read off a chart.
    double[] Chart(params int[] y) => [.. y.Select(v => (258 - v) / 5.58)];
    var crouch = new SoundMatch.Spectrum(Chart(537, 537, 527, 504, 482, 460, 437, 415, 393, 370, 348, 326, 303, 281, 259, 258, 262, 263, 285, 290, 267, 289, 312, 334, 356), 8, null, [.. Enumerable.Range(0, 25).Select(i => i is >= 14 and <= 20)]);
    var guns = new SoundMatch.Spectrum(Chart(264, 258, 270, 302, 324, 344, 342, 321, 314, 331, 332, 329, 312, 300, 290, 288, 297, 311, 316, 319, 336, 340, 347, 345, 347));
    fit = SoundMatch.Suggest(crouch, guns);
    Check("real crouching over gunshots gets bands", fit.Bands[0] is { Type: BandType.LowShelf, Gain: <= -3 } && fit.ImprovementDb is > 0.2 and < 1 && Response.GainDb(fit.Bands, 600) > -4.5);
    Console.WriteLine("real crouching over gunshots: " + string.Join(", ", fit.Bands.Select(b => $"{b.Type} {b.Freq} {b.Gain}")) + $", {fit.ImprovementDb:0.00} dB");
    int wrong = Enumerable.Range(1, 40).Count(k => SoundMatch.Measure(Walk(0, 100 + k, steps: false), [], SoundKind.Footsteps) is not null);
    Console.WriteLine($"steps found in wind alone: {wrong} of 40");
    Check("wind alone has no steps", wrong <= 1);
    foreach (double a in new[] { 100.0, 250, 700, 2500, 6000 })
        foreach (double b in new[] { 80.0, 120, 400, 1500, 4000 })
        {
            var f = SoundMatch.Suggest(SoundMatch.Measure(Sound(a, 1.2, 0.1, true, 3), [])!, SoundMatch.Measure(Sound(b, 1, 0.5, true, 3), [])!).Bands;
            if (f.Zip(f.Skip(1)).Any(p => p.Second.Freq / p.First.Freq < 1.7)) Check($"bands apart for {a} over {b}", false);
        }
    // A band that was on while recording must not change the measurement.
    Band[] on = [new() { Freq = 2500, Gain = 6, Q = 1 }];
    var without = SoundMatch.Measure(Sound(2500, 1.5, 0.1, true), on)!;
    Check("current EQ taken out", SoundMatch.Centers.Select((f, i) => Math.Abs(steps.Db[i] - without.Db[i] - Response.GainDb(on, f))).Max() < 0.01);
    Check("silence and scraps refused", SoundMatch.Measure(new float[SoundMatch.Rate * 4], []) is null && SoundMatch.Measure([], []) is null && SoundMatch.Measure(Sound(2500, 1, 0.1, false, 0.1), []) is null && SoundMatch.Measure(Sound(2500, 1, 1e-5, false), []) is not { } quiet);
    // A 0.5 amplitude sine in both channels carries 2 x 0.125 of power.
    var sine = new float[SoundMatch.Rate * 4];
    for (int i = 0; i < sine.Length; i++) sine[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * (i / 2) / SoundMatch.Rate));
    Check("level is right", Math.Abs(SoundMatch.Measure(sine, [])!.Db[13] - 10 * Math.Log10(0.25)) < 0.3);
    var timer = System.Diagnostics.Stopwatch.StartNew(); SoundMatch.Measure(Sound(2500, 1, 0.1, false, 20), []); Console.WriteLine($"20 s analyzed in {timer.ElapsedMilliseconds} ms (with making the sound)");
}

// Selection
var s = new ProfileSelector(set);
Check("starts on default", s.Current!.Name == "Default");
s.OnFocus(10, @"D:\Games\GAME.exe"); Check("focus game", s.Current!.Name == "Shooter");
s.OnFocus(11, @"C:\Discord\Discord.exe"); Check("alt-tab keeps profile", s.Current!.Name == "Shooter");
s.OnExit(11); Check("other exit ignored", s.Current!.Name == "Shooter");
s.OnFocus(12, @"D:\Other\Player.exe"); Check("full path must match", s.Current!.Name == "Shooter");
s.OnFocus(13, @"c:\apps\player.exe"); Check("other profiled app wins", s.Current!.Name == "Music");
s.OnExit(10); Check("old game exit ignored", s.Current!.Name == "Music");
s.OnExit(13); Check("exit returns to default", s.Current!.Name == "Default");
s.Pinned = "Music"; s.OnFocus(10, "game.exe"); Check("pin wins", s.Current!.Name == "Music");
s.Bypassed = true; Check("bypass wins", s.Current is null);
s.Bypassed = false; s.Pinned = null; Check("unpin returns to running game", s.Current!.Name == "Shooter");
music.NoiseSuppression = true; s.Preview = music; Check("mic ignores preview", s.Assigned == shooter); Check("preview wins", s.Current == music); s.Bypassed = true; Check("bypass beats preview", s.Current is null); Check("mic ignores bypass", s.Assigned == shooter); s.Bypassed = false; s.Preview = null;
s.Update(new ProfileSet()); Check("deleted profile", s.Current!.Name == "Default" && s.ActivePid is null);

// JSON
var back = ProfileSet.Parse(set.ToJson());
Check("round trip", back.Profiles.Count == 3 && back.Profiles[2].Bands[0].Type == BandType.LowShelf && back.Profiles[1].Bands[0].Freq == 2500.5);
Check("older file gets the default hotkey", ProfileSet.Parse("{}").BypassHotkey == "Ctrl+Alt+B");
Check("EQ off is remembered, and only written when off", ProfileSet.Parse(new ProfileSet { Bypassed = true }.ToJson()).Bypassed && !new ProfileSet().ToJson().Contains("bypassed"));
Check("unique name", set.UniqueName("music") == "music 2" && set.UniqueName("New") == "New");
Check("typo reported", Throws(() => ProfileSet.Parse("""{"profiles":[{"name":"a","band":[]}]}""")));
Check("duplicate reported", Throws(() => ProfileSet.Parse("""{"profiles":[{"name":"a"},{"name":"A"}]}""")));
Check("null list reported", Throws(() => ProfileSet.Parse("""{"profiles":[{"name":"a","bands":null}]}""")));
Check("bad band reported", Throws(() => ProfileSet.Parse("""{"profiles":[{"name":"a","bands":[{"freq":0}]}]}""")));

// Upgrading a config.txt written by the first version, which had no mic line
string old = Directory.CreateTempSubdirectory("otomoeq-old").FullName;
try
{
    var cfg = new ApoConfig(old);
    File.WriteAllText(cfg.MainFile, "Preamp: -1 dB\r\n# OtomoEQ begin (managed by OtomoEQ)\r\nDevice: all\r\nInclude: OtomoEQ\\eq.txt\r\n# OtomoEQ end\r\n");
    Check("block upgraded", cfg.Install());
    var lines = File.ReadAllLines(cfg.MainFile);
    Check("mic has its own Device line", lines.SequenceEqual(["Preamp: -1 dB", "# OtomoEQ begin (managed by OtomoEQ)", "Device: all", "Include: OtomoEQ\\eq.txt", "Device: all", "Include: OtomoEQ\\mic.txt", "# OtomoEQ end"]));
    Check("upgrade makes no false backup", !File.Exists(cfg.BackupFile));
    string on = cfg.RenderMic("Microphone X\r\nPreamp: 9 dB");
    Check("mic settings", on.Contains("Device: Microphone X Preamp: 9 dB\r\nStage: capture\r\n") && on.Contains($"Library \"{cfg.NoisePlugin}\"") && !on.Contains("\n\n") && on.Split("EndIf:").Length == 3);
    Check("mic off has no commands", cfg.RenderMic(null).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).All(l => l[0] == '#'));
    string bundled = Path.Combine(old, "bundled.dll");
    File.WriteAllText(bundled, "plugin"); cfg.InstallPlugin(bundled);
    Check("plugin copied", File.ReadAllText(cfg.NoisePlugin) == "plugin");
    File.WriteAllText(cfg.ProfilesFile, "{}"); cfg.ApplyMic("X"); cfg.RemoveAll(deleteProfiles: false);
    Check("removal keeps only profiles", Directory.GetFileSystemEntries(cfg.AppDir).SequenceEqual([cfg.ProfilesFile]));
    cfg.Install(); cfg.RemoveAll(deleteProfiles: true);
    Check("full removal", !Directory.Exists(cfg.AppDir) && File.ReadAllText(cfg.MainFile) == "Preamp: -1 dB\r\n");
    cfg.Install(); cfg.ApplyMic("X"); cfg.Uninstall();
    Check("uninstall clears mic", !File.Exists(cfg.MicFile) && File.ReadAllText(cfg.MainFile) == "Preamp: -1 dB\r\n");
}
finally { Directory.Delete(old, true); }

// Taking over from AppEQ, the name up to 1.1.0
string takeover = Directory.CreateTempSubdirectory("otomoeq-before").FullName;
try
{
    var cfg = new ApoConfig(takeover);
    string was = Path.Combine(takeover, "AppEQ"), oldBlock = "# AppEQ begin (managed by AppEQ)\r\nDevice: all\r\nInclude: AppEQ\\eq.txt\r\nDevice: all\r\nInclude: AppEQ\\mic.txt\r\n# AppEQ end\r\n";
    void OldInstall(string profiles)
    {
        Directory.CreateDirectory(Path.Combine(was, "plugins"));
        File.WriteAllText(Path.Combine(was, "profiles.json"), profiles);
        File.WriteAllText(Path.Combine(was, "config.backup.txt"), "original");
        File.WriteAllText(Path.Combine(was, "eq.txt"), "x"); File.WriteAllText(Path.Combine(was, "mic.txt"), "x"); File.WriteAllText(Path.Combine(was, "plugins", "rnnoise_mono.dll"), "x");
        File.WriteAllText(cfg.MainFile, "Preamp: -1 dB\r\n" + oldBlock);
    }
    OldInstall("mine");
    Check("AppEQ is replaced", cfg.Install());
    string main = File.ReadAllText(cfg.MainFile);
    Check("AppEQ's block is gone", !main.Contains("AppEQ") && main.StartsWith("Preamp: -1 dB\r\n# OtomoEQ begin") && main.Split("OtomoEQ begin").Length == 2);
    Check("AppEQ's profiles and backup carried over", File.ReadAllText(cfg.ProfilesFile) == "mine" && File.ReadAllText(cfg.BackupFile) == "original");
    Check("AppEQ's folder is gone", !Directory.Exists(was) && !cfg.Install());

    OldInstall("older"); File.WriteAllText(Path.Combine(was, "note.txt"), "user's own");
    Check("newer profiles win, nothing of the user's is deleted", cfg.Install() && File.ReadAllText(cfg.ProfilesFile) == "mine"
        && File.ReadAllText(Path.Combine(was, "profiles.json")) == "older" && File.Exists(Path.Combine(was, "note.txt")) && !File.Exists(Path.Combine(was, "eq.txt")));

    OldInstall("held");
    using (File.Open(Path.Combine(was, "plugins", "rnnoise_mono.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        Check("a plugin in use doesn't stop the switch", cfg.Install() && !File.ReadAllText(cfg.MainFile).Contains("AppEQ"));
    cfg.Install();
    Check("and is cleaned up next time", !File.Exists(Path.Combine(was, "plugins", "rnnoise_mono.dll")));
}
finally { Directory.Delete(takeover, true); }

// config.txt
string dir = Directory.CreateTempSubdirectory("otomoeq-test").FullName;
try
{
    var cfg = new ApoConfig(dir);
    byte[] original = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("Device: Kopfhörer\nInclude: mine.txt\r\n# last"), 0xFF];
    File.WriteAllBytes(cfg.MainFile, original);
    Check("install changes", cfg.Install());
    var installed = File.ReadAllBytes(cfg.MainFile);
    Check("user bytes kept", installed.AsSpan(0, original.Length).SequenceEqual(original));
    Check("backup exact", File.ReadAllBytes(cfg.BackupFile).AsSpan().SequenceEqual(original));
    Check("install once", !cfg.Install());
    File.AppendAllText(cfg.MainFile, "Device: New\r\nPreamp: -1 dB\r\n");
    Check("block moves back to end", cfg.Install() && File.ReadAllText(cfg.MainFile).TrimEnd().EndsWith("# OtomoEQ end"));
    Check("one block only", File.ReadAllText(cfg.MainFile).Split("OtomoEQ begin").Length == 2);
    Check("backup not overwritten", File.ReadAllBytes(cfg.BackupFile).AsSpan().SequenceEqual(original));
    Check("apply writes once", cfg.Apply(shooter) && !cfg.Apply(shooter) && cfg.Apply(null));
    cfg.Uninstall();
    string after = Encoding.Latin1.GetString(File.ReadAllBytes(cfg.MainFile));
    Check("uninstall keeps user edits", !after.Contains("OtomoEQ") && after.EndsWith("Preamp: -1 dB\r\n") && !File.Exists(cfg.LayerFile));
    File.WriteAllBytes(cfg.MainFile, [0xFF, 0xFE, 0x41, 0]);
    Check("UTF-16 refused", Throws(() => cfg.Install()));
    Check("no temp files", Directory.GetFiles(dir, "*.tmp", SearchOption.AllDirectories).Length == 0);
}
finally { Directory.Delete(dir, true); }

Console.WriteLine($"{passed} passed, {failed} failed");
return failed;
