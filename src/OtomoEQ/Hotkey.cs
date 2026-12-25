using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace OtomoEQ;

/// <summary>One system-wide hotkey, written like "Ctrl+Alt+B".</summary>
sealed class Hotkey : IDisposable
{
    readonly HwndSource _window = new(new HwndSourceParameters("OtomoEQ hotkey") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }); // message-only; the default style is visible, which takes focus
    readonly Action _pressed;

    public Hotkey(Action pressed)
    {
        _pressed = pressed;
        _window.AddHook((IntPtr _, int msg, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (msg == 0x0312) { handled = true; _pressed(); } // WM_HOTKEY
            return IntPtr.Zero;
        });
    }

    /// <summary>Replaces the hotkey. An empty text turns it off. Returns false if it can't be used.</summary>
    public bool Set(string keys)
    {
        UnregisterHotKey(_window.Handle, 1);
        if (string.IsNullOrWhiteSpace(keys)) return true;
        KeyGesture gesture;
        try { gesture = (KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(keys)!; }
        catch (Exception e) when (e is NotSupportedException or ArgumentException) { return false; }
        const uint noRepeat = 0x4000;
        return RegisterHotKey(_window.Handle, 1, (uint)gesture.Modifiers | noRepeat, (uint)KeyInterop.VirtualKeyFromKey(gesture.Key));
    }

    public static string Format(Key key, ModifierKeys modifiers) =>
        new KeyGestureConverter().ConvertToInvariantString(new KeyGesture(key, modifiers))!;

    public void Dispose() { UnregisterHotKey(_window.Handle, 1); _window.Dispose(); }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
