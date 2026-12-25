using System.Runtime.InteropServices;
using System.Text;
using OtomoEQ.Core;
using Microsoft.Win32;

// Compares the microphone with RNNoise off and on. "MicTest" records both and plays them back,
// "MicTest hold" keeps it on until Enter for trying in Discord. The setting is always removed afterwards.
// --mic <part of the name> picks a microphone other than the default. --no-play skips playback.
// --config <folder> is for testing this tool.
string? Option(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
string config = Option("--config") ?? (string)Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\EqualizerAPO", "ConfigPath", null)!;
string main = Path.Combine(config, "config.txt"), plugin = Path.Combine(config, @"OtomoEQ\plugins\rnnoise_mono.dll");
const string Begin = "# OtomoEQ mic test begin", End = "# OtomoEQ mic test end\r\n";

var (mic, id, name) = Audio.FindMic(Option("--mic"));
int micChannels = Audio.Channels(mic);
if (!File.Exists(plugin)) { Console.WriteLine("Missing plugin: " + plugin); return 1; }
Set(false); // clears a leftover if the window was closed mid-test
AppDomain.CurrentDomain.ProcessExit += (_, _) => Set(false);
Console.CancelKeyPress += (_, _) => Set(false);
Console.WriteLine($"Microphone: {name}, {(micChannels == 1 ? "mono" : micChannels + " channels")}\n");

if (args.Contains("hold"))
{
    Set(true);
    Console.WriteLine("Noise suppression is ON for every program using this mic. Press Enter to turn it off.");
    Console.ReadLine();
    return 0;
}

string folder = Path.Combine(AppContext.BaseDirectory, "recordings", name);
Directory.CreateDirectory(folder);
Console.WriteLine("Two recordings of 10 seconds. In each: 4 seconds without talking (fan on, type on the keyboard),\nthen talk normally while still typing.\n");
var off = Take("OFF", false);
var on = Take("ON", true);
Set(false);

Console.WriteLine($"\nNoise while not talking:  off {off.Noise:0} dB, on {on.Noise:0} dB");
Console.WriteLine($"Voice while talking:      off {off.Voice:0} dB, on {on.Voice:0} dB");
if (off.Noise < -119) Console.WriteLine("The recording was silent. Check that the mic isn't muted.");
else if (on.Noise > off.Noise - 3) Console.WriteLine("Little or no noise was removed. The plugin may not have loaded, or the two takes differed.");
if (!args.Contains("--no-play")) do
{
    foreach (var (label, take) in new[] { ("OFF", off), ("ON", on) })
    {
        Console.WriteLine($"Playing: {label}");
        using var player = new System.Media.SoundPlayer(take.File);
        player.PlaySync();
    }
    Console.Write("Press R and Enter to hear them again, or just Enter to finish: ");
} while (Console.ReadLine()?.Trim().Equals("r", StringComparison.OrdinalIgnoreCase) == true);
Console.WriteLine($"Recordings are in {folder}. Delete them whenever you like.");
return 0;

(string File, double Noise, double Voice) Take(string label, bool enabled)
{
    Set(enabled);
    Console.Write($"Suppression {label}: press Enter to start ");
    Console.ReadLine();
    string shown = "";
    var (samples, channels, rate) = Audio.Record(mic, 10, t =>
    {
        string now = t < 4 ? "  don't talk, make noise" : "  now talk, keep typing ";
        if (now != shown) Console.WriteLine(shown = now);
    });
    string file = Path.Combine(folder, $"suppression-{label.ToLowerInvariant()}.wav");
    Audio.SaveWav(file, samples, channels, rate);
    // The first second is skipped while the audio engine settles.
    return (file, Level(1, 3.7), Level(4.5, 10));

    double Level(double from, double to)
    {
        int a = (int)(from * rate) * channels, b = Math.Min(samples.Length, (int)(to * rate) * channels);
        double sum = 0;
        for (int i = a; i < b; i++) sum += samples[i] * samples[i];
        return 10 * Math.Log10(sum / Math.Max(1, b - a) + 1e-12);
    }
}

void Set(bool enabled)
{
    // Latin-1 keeps every byte of the user's file as it is.
    string text = Encoding.Latin1.GetString(File.ReadAllBytes(main)), clean = text;
    int a = text.IndexOf("\r\n" + Begin, StringComparison.Ordinal), b = text.IndexOf(End, StringComparison.Ordinal);
    if (a >= 0 && b > a) clean = text[..a] + text[(b + End.Length)..];
    string wanted = !enabled ? clean : clean + $"\r\n{Begin}\r\nDevice: {id}\r\nStage: capture\r\nChannel: 1\r\nVSTPlugin: Library \"{plugin}\"\r\n{(micChannels > 1 ? "Channel: all\r\nCopy: 2=1\r\n" : "")}{End}";
    if (wanted == text) return;
    ApoConfig.WriteFile(main, Encoding.Latin1.GetBytes(wanted));
    Thread.Sleep(500); // time for Equalizer APO to reload
}

static class Audio
{
    public static (IMMDevice Device, string Guid, string Name) FindMic(string? part)
    {
        var all = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        if (part is null) { Check(all.GetDefaultAudioEndpoint(1, 0, out var d)); return Describe(d); }
        Check(all.EnumAudioEndpoints(1, 1, out var list));
        Check(list.GetCount(out uint n));
        for (uint i = 0; i < n; i++)
        {
            Check(list.Item(i, out var d));
            var found = Describe(d);
            if (found.Name.Contains(part, StringComparison.OrdinalIgnoreCase)) return found;
        }
        throw new Exception("No such microphone: " + part);
    }

    static (IMMDevice Device, string Guid, string Name) Describe(IMMDevice d)
    {
        Check(d.GetId(out string id));
        string guid = id[(id.LastIndexOf('.') + 1)..];
        using var p = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{guid}\Properties");
        return (d, guid, $"{p?.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2")} ({p?.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6")})");
    }

    public static int Channels(IMMDevice mic)
    {
        var iid = typeof(IAudioClient).GUID;
        Check(mic.Activate(ref iid, 23, 0, out var o));
        Check(((IAudioClient)o).GetMixFormat(out nint format));
        int channels = Marshal.ReadInt16(format, 2);
        Marshal.FreeCoTaskMem(format);
        return channels;
    }

    public static (float[] Samples, int Channels, int Rate) Record(IMMDevice mic, double seconds, Action<double> progress)
    {
        var iid = typeof(IAudioClient).GUID;
        Check(mic.Activate(ref iid, 23, 0, out var o));
        var client = (IAudioClient)o;
        Check(client.GetMixFormat(out nint format));
        int channels = Marshal.ReadInt16(format, 2), rate = Marshal.ReadInt32(format, 4);
        if (Marshal.ReadInt16(format, 14) != 32) throw new Exception("Unexpected microphone format.");
        Guid none = Guid.Empty;
        Check(client.Initialize(0, 0, 5_000_000, 0, format, ref none));
        var cid = typeof(IAudioCaptureClient).GUID;
        Check(client.GetService(ref cid, out o));
        var capture = (IAudioCaptureClient)o;
        var samples = new List<float>();
        Check(client.Start());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            progress(clock.Elapsed.TotalSeconds);
            Thread.Sleep(10);
            while (capture.GetNextPacketSize(out uint ready) == 0 && ready > 0)
            {
                Check(capture.GetBuffer(out nint data, out uint frames, out uint flags, out _, out _));
                var packet = new float[frames * channels];
                if ((flags & 2) == 0) Marshal.Copy(data, packet, 0, packet.Length); // 2 = silent
                samples.AddRange(packet);
                Check(capture.ReleaseBuffer(frames));
            }
        }
        Check(client.Stop());
        Marshal.FreeCoTaskMem(format);
        return (samples.ToArray(), channels, rate);
    }

    public static void SaveWav(string path, float[] samples, int channels, int rate)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels);
        w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16); w.Write("data"u8); w.Write(bytes);
        foreach (float s in samples) w.Write((short)(Math.Clamp(s, -1, 1) * 32767));
    }

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
}

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection list); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device); }
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection { [PreserveSig] int GetCount(out uint count); [PreserveSig] int Item(uint index, out IMMDevice device); }
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int context, nint args, [MarshalAs(UnmanagedType.IUnknown)] out object client); [PreserveSig] int OpenPropertyStore(int access, out nint store); [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id); }
[ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient
{
    [PreserveSig] int Initialize(int mode, int flags, long duration, long period, nint format, ref Guid session);
    [PreserveSig] int GetBufferSize(out uint frames); [PreserveSig] int GetStreamLatency(out long latency); [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int mode, nint format, out nint closest); [PreserveSig] int GetMixFormat(out nint format); [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
    [PreserveSig] int Start(); [PreserveSig] int Stop(); [PreserveSig] int Reset(); [PreserveSig] int SetEventHandle(nint handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}
[ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient { [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong time); [PreserveSig] int ReleaseBuffer(uint frames); [PreserveSig] int GetNextPacketSize(out uint frames); }
