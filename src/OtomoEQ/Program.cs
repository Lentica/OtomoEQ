using System.Windows.Threading;
using OtomoEQ.Core;
using Microsoft.Win32;
using MessageBox = System.Windows.MessageBox;

namespace OtomoEQ;

/// <summary>
/// Without arguments: start, or open the editor if OtomoEQ is already running. The installer uses
/// --quit, --startup-on, --check-devices and --remove [--delete-profiles].
/// </summary>
static class Program
{
    // For testing against another config folder, next to a normal copy that keeps running.
    static readonly string? TestConfig = Environment.GetEnvironmentVariable("OTOMOEQ_CONFIG");
    static readonly string Name = TestConfig is null ? "OtomoEQ" : "OtomoEQ-test";

    [STAThread]
    static int Main(string[] args)
    {
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{Name}.quit");
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{Name}.show");
        using var single = new Mutex(false, $@"Local\{Name}");
        var startup = new Startup(Name);
        if (TestConfig is not null)
        {
            Apo.Folder = Environment.GetEnvironmentVariable("OTOMOEQ_APO") ?? Apo.Folder;
            Endpoints.Key = Environment.GetEnvironmentVariable("OTOMOEQ_DEVICES") ?? Endpoints.Key;
        }
        string? configDir = TestConfig ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\EqualizerAPO", "ConfigPath", null) as string;
        bool hasConfig = configDir is not null && File.Exists(Path.Combine(configDir, "config.txt"));

        if (args.Contains("--startup-on")) { startup.Enabled = true; return 0; }
        if (args.Contains("--check-devices")) return Endpoints.Outputs().Count > 0 ? 0 : 2;
        if (args.Contains("--quit")) return StopRunning() ? 0 : 1;
        if (args.Contains("--remove"))
        {
            if (!StopRunning()) return 1;
            startup.Enabled = false;
            try { if (hasConfig) new ApoConfig(configDir!).RemoveAll(args.Contains("--delete-profiles")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 1; }
            return 0;
        }

        if (!Take(0)) { show.Set(); return 0; }
        if (!hasConfig)
        {
            MessageBox.Show("Equalizer APO isn't installed, or its config.txt is missing.\n\nRun OtomoEQ-Setup.exe again to install it.", "OtomoEQ");
            return 1;
        }

        quit.Reset(); // left over if nothing was running to receive it
        show.Reset();
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        try
        {
            var apo = new ApoConfig(configDir!);
            apo.InstallPlugin(Path.Combine(AppContext.BaseDirectory, "plugins", "rnnoise_mono.dll"));
            using var tray = new TrayApp(apo, Apo.Version) { Startup = startup };
            tray.QuitRequested += app.Shutdown;
            // Lets the "using" above clean up when Windows signs out as well.
            app.SessionEnding += (_, _) => app.Shutdown();
            ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => app.Dispatcher.BeginInvoke(app.Shutdown), null, -1, true);
            ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(tray.OpenEditor), null, -1, false);
            app.Run();
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "OtomoEQ couldn't start");
            return 1;
        }
        finally { single.ReleaseMutex(); }

        bool Take(int ms)
        {
            try { return single.WaitOne(ms); }
            catch (AbandonedMutexException) { return true; } // the last copy crashed or was ended
        }

        bool StopRunning()
        {
            if (!Take(0))
            {
                quit.Set();
                if (!Take(8000)) return false;
            }
            single.ReleaseMutex();
            return true;
        }
    }
}
