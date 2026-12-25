using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Orientation = System.Windows.Controls.Orientation;

namespace OtomoEQ;

/// <summary>
/// A short note at the top of the screen in use. Clicks go through it and it never takes focus,
/// so it can't interrupt a game.
/// </summary>
sealed class Toast : Window
{
    static readonly Brush On = Frozen(Color.FromRgb(70, 200, 130)), Off = Frozen(Color.FromRgb(150, 150, 150));

    readonly Border _dot = new() { Width = 10, Height = 10, CornerRadius = new(5), Margin = new(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _detail = new() { FontSize = 12, Foreground = Frozen(Color.FromRgb(200, 200, 200)), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(2) };
    IntPtr _handle;

    public Toast()
    {
        Title = "OtomoEQ notification";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = ShowActivated = Focusable = IsHitTestVisible = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 420;
        FontFamily = new("Segoe UI Variable Text, Segoe UI");
        Content = new Border
        {
            Background = Frozen(Color.FromArgb(235, 32, 32, 32)),
            BorderBrush = Frozen(Color.FromArgb(60, 255, 255, 255)),
            BorderThickness = new(1),
            CornerRadius = new(10),
            Padding = new(18, 10, 20, 11),
            Child = new DockPanel { Children = { _dot, new StackPanel { Orientation = Orientation.Vertical, Children = { _title, _detail } } } },
        };
        _hide.Tick += (_, _) => { _hide.Stop(); Fade(0, 250); };
    }

    public void Show(string title, string detail, bool on)
    {
        _title.Text = title;
        _detail.Text = detail;
        _dot.Background = on ? On : Off;
        if (!IsVisible) { Opacity = 0; Show(); }
        UpdateLayout();
        Place();
        Fade(1, 120);
        _hide.Stop();
        _hide.Start();
    }

    void Fade(double to, int ms)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? ms : 0));
        // Hidden when idle, so nothing stays on top of a game.
        if (to == 0) a.Completed += (_, _) => { if (!_hide.IsEnabled) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        SetWindowLong(_handle, GWL_EXSTYLE, GetWindowLong(_handle, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    /// <summary>Top center of the screen that has the window in use.</summary>
    void Place()
    {
        var area = System.Windows.Forms.Screen.FromHandle(GetForegroundWindow()).WorkingArea;
        GetWindowRect(_handle, out var r);
        int width = r.Right - r.Left;
        SetWindowPos(_handle, HWND_TOPMOST, area.Left + (area.Width - width) / 2, area.Top + area.Height / 30, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    const uint SWP_NOSIZE = 1, SWP_NOACTIVATE = 0x10;
    static readonly IntPtr HWND_TOPMOST = -1;
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
}
