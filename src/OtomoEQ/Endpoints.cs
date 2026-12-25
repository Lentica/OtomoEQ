using Microsoft.Win32;

namespace OtomoEQ;

/// <summary>Connected devices that Equalizer APO is enabled on, named the way its Device command matches them.</summary>
static class Endpoints
{
    public sealed record Endpoint(string Name, int Rate);

    // Program.cs points this elsewhere for tests.
    public static string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\";
    const string Connection = "{a45c254e-df1c-4efd-8020-67d146a850e0},2", Device = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6";
    const string Format = "{f19f064d-082c-4e27-bc73-6882a1bb8e4c},0"; // a WAVEFORMATEX after an 8-byte header
    static readonly string[] ApoIds = ["EACD2258-FCAC-4FF4-B36D-419E924A6D79", "EC1CC9CE-FAED-4822-828A-82A81A6F018F"];

    public static List<Endpoint> Outputs() => List("Render");
    public static List<Endpoint> Microphones() => List("Capture");

    static List<Endpoint> List(string flow)
    {
        var found = new List<Endpoint>();
        using var root = Registry.LocalMachine.OpenSubKey(Key + flow);
        foreach (string id in root?.GetSubKeyNames() ?? [])
        {
            using var k = root!.OpenSubKey(id);
            using var p = k?.OpenSubKey("Properties");
            using var fx = k?.OpenSubKey("FxProperties");
            if (k?.GetValue("DeviceState") is not 1 || p is null || fx is null) continue;
            var effects = fx.GetValueNames().SelectMany(n => fx.GetValue(n) switch { string s => [s], string[] many => many, _ => Array.Empty<string>() });
            if (effects.Any(v => ApoIds.Any(a => v.Contains(a, StringComparison.OrdinalIgnoreCase))))
                found.Add(new($"{p.GetValue(Connection)} {p.GetValue(Device)}", p.GetValue(Format) is byte[] { Length: >= 16 } f ? BitConverter.ToInt32(f, 12) : 0));
        }
        return found;
    }
}
