using System.Diagnostics;
using Microsoft.Win32;

namespace OtomoEQ;

/// <summary>The installed Equalizer APO.</summary>
static class Apo
{
    /// <summary>Older versions crash the audio service when they load the RNNoise plugin.</summary>
    public static readonly Version PluginMinimum = new(1, 4, 2);

    // Program.cs points this elsewhere for tests.
    public static string? Folder = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\EqualizerAPO", "InstallPath", null) as string;

    public static Version? Version
    {
        get
        {
            string dll = Path.Combine(Folder ?? "", "EqualizerAPO.dll");
            if (Folder is null || !File.Exists(dll)) return null;
            var v = FileVersionInfo.GetVersionInfo(dll);
            return new(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
        }
    }

    public static void OpenDeviceSelector() =>
        Process.Start(new ProcessStartInfo(Path.Combine(Folder ?? "", "DeviceSelector.exe")) { UseShellExecute = true });
}
