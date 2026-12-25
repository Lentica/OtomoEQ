using System.Globalization;
using System.Text;

namespace OtomoEQ.Core;

/// <summary>
/// The only code that touches Equalizer APO's config folder. It owns the OtomoEQ subfolder and
/// one marked block at the end of config.txt; everything else in there belongs to the user.
/// </summary>
public sealed class ApoConfig(string configDir)
{
    const string Begin = "# OtomoEQ begin (managed by OtomoEQ)";
    const string End = "# OtomoEQ end";
    // The app was called AppEQ up to version 1.1.0.
    const string OldBegin = "# AppEQ begin (managed by AppEQ)", OldEnd = "# AppEQ end";
    // "Device: all" is required: Equalizer APO skips Include as well when the Device line above it doesn't match.
    const string Block = Begin + "\r\nDevice: all\r\nInclude: OtomoEQ\\eq.txt\r\nDevice: all\r\nInclude: OtomoEQ\\mic.txt\r\n" + End + "\r\n";

    // Latin-1 maps every byte to one character and back, so the user's text survives whatever its encoding.
    static readonly Encoding Bytes = Encoding.Latin1;

    public string MainFile { get; } = Path.Combine(configDir, "config.txt");
    public string AppDir { get; } = Path.Combine(configDir, "OtomoEQ");
    string OldDir { get; } = Path.Combine(configDir, "AppEQ");
    public string LayerFile => Path.Combine(AppDir, "eq.txt");
    public string MicFile => Path.Combine(AppDir, "mic.txt");
    public string NoisePlugin => Path.Combine(AppDir, "plugins", "rnnoise_mono.dll");
    public string ProfilesFile => Path.Combine(AppDir, "profiles.json");
    public string BackupFile => Path.Combine(AppDir, "config.backup.txt");

    /// <summary>Makes sure the block is the last thing in config.txt. Returns true if the file was changed.</summary>
    public bool Install()
    {
        Directory.CreateDirectory(AppDir);
        // Never over newer files: whatever is already here wins.
        foreach (string file in new[] { ProfilesFile, BackupFile })
        {
            string was = Path.Combine(OldDir, Path.GetFileName(file));
            if (File.Exists(was) && !File.Exists(file)) File.Move(was, file);
        }
        bool changed = InstallBlock();
        RemoveOldFiles();
        return changed;
    }

    bool InstallBlock()
    {
        string text = ReadMain();
        string rest = WithoutBlock(text);
        string wanted = rest + (rest.Length == 0 || rest.EndsWith('\n') ? "" : "\r\n") + Block;
        if (text.TrimEnd() == wanted.TrimEnd()) return false;
        // Only a config.txt without the block is a true "before OtomoEQ" copy.
        if (rest == text) File.Copy(MainFile, BackupFile, overwrite: true);
        WriteFile(MainFile, Bytes.GetBytes(wanted));
        return true;
    }

    /// <summary>Deletes what AppEQ generated. Its profiles and anything the user put there stay.</summary>
    void RemoveOldFiles()
    {
        if (!Directory.Exists(OldDir)) return;
        string plugins = Path.Combine(OldDir, "plugins");
        try
        {
            foreach (string file in new[] { Path.Combine(OldDir, "eq.txt"), Path.Combine(OldDir, "mic.txt"), Path.Combine(plugins, "rnnoise_mono.dll") })
                if (File.Exists(file)) File.Delete(file);
            foreach (string dir in new[] { plugins, OldDir })
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the audio service may still hold the plugin; the next start tries again
    }

    public void Uninstall()
    {
        string text = ReadMain(), rest = WithoutBlock(text);
        if (rest != text) WriteFile(MainFile, Bytes.GetBytes(rest));
        File.Delete(LayerFile);
        File.Delete(MicFile);
    }

    /// <summary>Uninstall, and also delete what OtomoEQ keeps in the config folder.</summary>
    public void RemoveAll(bool deleteProfiles)
    {
        Uninstall();
        File.Delete(BackupFile);
        if (deleteProfiles) File.Delete(ProfilesFile);
        // The audio service lets go of the plugin a moment after the config stops using it.
        for (int attempt = 0; File.Exists(NoisePlugin) && attempt < 25; attempt++)
        {
            try { File.Delete(NoisePlugin); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
        }
        foreach (string dir in new[] { Path.GetDirectoryName(NoisePlugin)!, AppDir })
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    /// <summary>Copies the plugin that came with OtomoEQ to where the audio service can read it.</summary>
    public void InstallPlugin(string source)
    {
        if (!File.Exists(source)) return;
        if (File.Exists(NoisePlugin) && File.ReadAllBytes(NoisePlugin).AsSpan().SequenceEqual(File.ReadAllBytes(source))) return;
        Directory.CreateDirectory(Path.GetDirectoryName(NoisePlugin)!);
        try { File.Copy(source, NoisePlugin, overwrite: true); }
        catch (IOException) when (File.Exists(NoisePlugin)) { } // in use; the older copy keeps working
    }

    /// <summary>Applies a profile, or no EQ when null. Skips the write (and the reload it causes) if nothing changed.</summary>
    public bool Apply(Profile? profile) => WriteIfChanged(LayerFile, Render(profile));

    /// <summary>Turns noise suppression on for a microphone, or off when null.</summary>
    public bool ApplyMic(string? microphone) => WriteIfChanged(MicFile, RenderMic(microphone));

    static bool WriteIfChanged(string path, string text)
    {
        var data = new UTF8Encoding(false).GetBytes(text);
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return false;
        WriteFile(path, data);
        return true;
    }

    public string RenderMic(string? microphone)
    {
        const string header = "# Written by OtomoEQ. Changes here are overwritten.\r\n";
        if (string.IsNullOrWhiteSpace(microphone)) return header + "# Noise suppression: off\r\n";
        // RNNoise only works at 48 kHz. Most "stereo" mics carry one signal twice, so cleaning
        // the first channel and copying it halves the work.
        return header + $"""
            # Noise suppression: on
            Device: {Clean(microphone)}
            Stage: capture
            If: sampleRate == 48000
            Channel: 1
            VSTPlugin: Library "{NoisePlugin}"
            Channel: all
            If: inputChannelCount > 1
            Copy: 2=1
            EndIf:
            EndIf:

            """.ReplaceLineEndings("\r\n");
    }

    public static string Render(Profile? profile)
    {
        var sb = new StringBuilder("# Written by OtomoEQ. Changes here are overwritten.\r\n");
        if (profile is null) return sb.Append("# Profile: none (bypassed)\r\n").ToString();
        sb.Append($"# Profile: {Clean(profile.Name)}\r\n");
        var devices = profile.Devices.Select(Clean).Where(d => d.Length > 0).ToList();
        sb.Append($"Device: {(devices.Count == 0 ? "all" : string.Join("; ", devices))}\r\n");
        // Without this, "Device: all" would put the game EQ on microphones too.
        sb.Append("Stage: post-mix\r\n");
        // The user's own files may end with only one channel selected.
        sb.Append("Channel: all\r\n");
        double preamp = Preamp(profile);
        if (preamp != 0) sb.Append($"Preamp: {Num(preamp)} dB\r\n");
        foreach (var b in profile.Bands)
        {
            string type = b.Type switch { BandType.LowShelf => "LSC", BandType.HighShelf => "HSC", _ => "PK" };
            sb.Append($"Filter: ON {type} Fc {Num(b.Freq)} Hz Gain {Num(b.Gain)} dB Q {Num(b.Q)}\r\n");
        }
        if (!string.IsNullOrWhiteSpace(profile.LayerFile)) sb.Append($"Include: ..\\{Clean(profile.LayerFile)}\r\n");
        return sb.ToString();
    }

    /// <summary>The volume change a profile applies, set by hand or just enough to offset its boosts.</summary>
    public static double Preamp(Profile profile)
    {
        if (profile.PreampDb is { } manual) return manual;
        double peak = Response.PeakDb(profile.Bands);
        return peak < 0.05 ? 0 : -Math.Ceiling(peak * 10 - 0.01) / 10;
    }

    string ReadMain()
    {
        var data = File.ReadAllBytes(MainFile);
        if (data is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..])
            throw new InvalidDataException("config.txt is saved as UTF-16. Save it as UTF-8 and start OtomoEQ again.");
        return Bytes.GetString(data);
    }

    // Leaving the old block in would apply the EQ twice.
    static string WithoutBlock(string text) => Without(Without(text, OldBegin, OldEnd), Begin, End);

    static string Without(string text, string first, string last)
    {
        int start = text.IndexOf(first, StringComparison.Ordinal);
        if (start < 0) return text;
        int end = text.IndexOf(last, start + first.Length, StringComparison.Ordinal);
        if (end < 0) throw new InvalidDataException($"config.txt has \"{first}\" without \"{last}\". Delete that block and start OtomoEQ again.");
        end += last.Length;
        if (end < text.Length && text[end] == '\r') end++;
        if (end < text.Length && text[end] == '\n') end++;
        return text[..start] + text[end..];
    }

    /// <summary>Replaces a file in one step, so Equalizer APO never reads half of it.</summary>
    public static void WriteFile(string path, byte[] data)
    {
        // The temporary file sits next to the target to inherit its permissions; the audio service has to read it.
        string temp = path + ".tmp";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.WriteAllBytes(temp, data);
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(20); // Equalizer APO or an editor has it open
            }
        }
    }

    static string Clean(string s) => s.ReplaceLineEndings(" ").Trim();
    static string Num(double d) => d.ToString("0.####", CultureInfo.InvariantCulture);
}
