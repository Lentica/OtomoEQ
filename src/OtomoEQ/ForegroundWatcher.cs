using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OtomoEQ;

/// <summary>
/// Reports which program has focus and when a watched program closes. Windows calls in on both,
/// so nothing polls. It only asks for a program's path and exit, never access to its memory.
/// Create and use it on the UI thread; events arrive there.
/// </summary>
sealed class ForegroundWatcher : IDisposable
{
    public event Action<int, string>? Focused;
    public event Action<int>? Exited;
    /// <summary>Another program has focus, even one that hides its path. May repeat.</summary>
    public event Action? OtherFocused;

    readonly SynchronizationContext _ui = SynchronizationContext.Current!;
    readonly WinEventProc _proc; // held here so it isn't garbage collected while Windows still calls it
    readonly IntPtr _hook;
    (int Pid, IDisposable Watch)? _watch;

    public ForegroundWatcher()
    {
        _proc = (_, _, hwnd, _, _, _, _) => Report(hwnd);
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_hook == IntPtr.Zero) throw new InvalidOperationException("Windows refused the focus notification.");
    }

    /// <summary>Reports the program that has focus right now.</summary>
    public void Refresh() => Report(GetForegroundWindow());

    void Report(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        GetWindowThreadProcessId(hwnd, out int pid);
        // Notifications arrive a little late, and focus may have come back to OtomoEQ by now.
        GetWindowThreadProcessId(GetForegroundWindow(), out int now);
        if (pid != Environment.ProcessId && now != Environment.ProcessId) OtherFocused?.Invoke();
        string? exe = PathOf(pid);
        if (exe is null || pid == Environment.ProcessId) return;
        if (Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            // Store apps sit inside a shared frame; the real program owns a child window.
            int inner = 0;
            EnumChildWindows(hwnd, (child, _) =>
            {
                GetWindowThreadProcessId(child, out int p);
                if (p == pid) return true;
                inner = p;
                return false;
            }, IntPtr.Zero);
            if (inner == 0 || PathOf(inner) is not { } innerExe) return;
            (pid, exe) = (inner, innerExe);
        }
        Focused?.Invoke(pid, exe);
    }

    /// <summary>Raises Exited once when this process closes. Replaces the previous watch; null stops watching.</summary>
    public void WatchExit(int? pid)
    {
        if (pid == _watch?.Pid) return;
        _watch?.Watch.Dispose();
        _watch = null;
        if (pid is not { } id) return;

        void OnExit() => _ui.Post(_ =>
        {
            if (_watch?.Pid != id) return;
            _watch?.Watch.Dispose();
            _watch = null;
            Exited?.Invoke(id);
        }, null);

        IntPtr h = OpenProcess(SYNCHRONIZE, false, id);
        if (h != IntPtr.Zero)
            _watch = (id, new ExitWait(h, OnExit));
        else // Closed already, or a protected game that refuses even this: look for it every few seconds instead.
            _watch = (id, new System.Threading.Timer(_ => { if (PathOf(id) is null) OnExit(); }, null, 0, 3000));
    }

    public void Dispose()
    {
        UnhookWinEvent(_hook);
        _watch?.Watch.Dispose();
    }

    sealed class ExitWait : IDisposable
    {
        readonly ManualResetEvent _handle = new(false);
        readonly RegisteredWaitHandle _wait;

        public ExitWait(IntPtr process, Action onExit)
        {
            _handle.SafeWaitHandle.Dispose();
            _handle.SafeWaitHandle = new SafeWaitHandle(process, ownsHandle: true);
            _wait = ThreadPool.RegisterWaitForSingleObject(_handle, (_, _) => onExit(), null, Timeout.Infinite, executeOnlyOnce: true);
        }

        public void Dispose() { _wait.Unregister(null); _handle.Dispose(); }
    }

    static string? PathOf(int pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            // A process someone still holds a handle to can be opened after it has closed.
            if (GetExitCodeProcess(h, out uint code) && code != STILL_ACTIVE) return null;
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SYNCHRONIZE = 0x100000, STILL_ACTIVE = 259;

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr hwnd, EnumProc proc, IntPtr param);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr handle, int flags, StringBuilder name, ref int size);
}
