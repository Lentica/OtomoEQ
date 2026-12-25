using Microsoft.Win32;

namespace OtomoEQ;

/// <summary>Starts OtomoEQ when this user signs in to Windows.</summary>
sealed class Startup(string name)
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Task Manager and Settings record "disabled" here and leave the Run entry in place.
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    static string Command => $"\"{Environment.ProcessPath}\"";

    public bool Enabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(Run);
            using var approved = Registry.CurrentUser.OpenSubKey(Approved);
            bool disabled = approved?.GetValue(name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
            return !disabled && string.Equals(run?.GetValue(name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var run = Registry.CurrentUser.CreateSubKey(Run);
            using var approved = Registry.CurrentUser.OpenSubKey(Approved, writable: true);
            approved?.DeleteValue(name, throwOnMissingValue: false);
            if (value) run.SetValue(name, Command);
            else run.DeleteValue(name, throwOnMissingValue: false);
        }
    }
}
