using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OtomoEQ.Core;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace OtomoEQ;

/// <summary>
/// The EQ curve with one handle per band. Drag moves a band, the wheel changes its width,
/// double-click adds one, right-click or Delete removes one.
/// </summary>
sealed class CurveView : FrameworkElement
{
    public const double MinFreq = 20, MaxFreq = 20000;
    const double Left = 40, Right = 12, Bottom = 24, LaneHeight = 16, HandleRadius = 7;

    public event Action? BandsEdited;
    public event Action<Band?>? BandSelected;
    public event Action<Point>? AddRequested;
    public event Action<Band>? RemoveRequested;

    /// <summary>A named frequency range; the sound is usually strongest between the two Strong values.</summary>
    sealed record Range(string Name, int Lane, double From, double To, double StrongFrom, double StrongTo, Color Color);

    static Range Tone(string name, double from, double to) => new(name, 0, from, to, from, to, Colors.Transparent);
    static readonly Range[] Tones = [Tone("Sub-bass", 20, 60), Tone("Bass", 60, 250), Tone("Low mids", 250, 500), Tone("Mids", 500, 2000), Tone("High mids", 2000, 6000), Tone("Treble", 6000, 20000)];
    // Rough guides: they differ per game, weapon and surface, and overlap a lot.
    static readonly Range[] Games =
    [
        new("Footsteps", 0, 125, 6000, 1000, 4000, SpectrumView.WantedColor),
        new("Gunshots", 1, 50, 10000, 500, 2500, SpectrumView.CoveringColor),
        new("Voices", 2, 100, 8000, 300, 3400, Color.FromRgb(70, 130, 210)),
        new("Explosions", 3, 20, 250, 30, 150, Color.FromRgb(200, 70, 70)),
        new("Reloads", 3, 1500, 9000, 2000, 6000, Color.FromRgb(150, 100, 200)),
    ];

    RangeLabels _labels;
    public RangeLabels Labels { get => _labels; set { _labels = value; InvalidateVisual(); } }
    double Top => _labels switch { RangeLabels.Tone => 10 + LaneHeight, RangeLabels.Games => 10 + 4 * LaneHeight, _ => 10 };

    IReadOnlyList<Band> _bands = [];
    double _range = 12;
    Band? _drag;
    Point _pressed;
    Vector _grab; // from the pointer to the middle of the handle
    bool _moved;

    public Band? Selected { get; private set; }

    public CurveView()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null; // the selected handle shows focus
    }

    public void Show(IReadOnlyList<Band> bands, Band? selected)
    {
        _bands = bands;
        Selected = selected;
        Redraw();
    }

    public void Redraw()
    {
        if (_drag is null) // rescaling under the pointer would make the handle run away
        {
            double most = _bands.Count == 0 ? 0 : _bands.Max(b => Math.Abs(b.Gain));
            most = Math.Max(most, Grid(120).Max(f => Math.Abs(Response.GainDb(_bands, f))));
            _range = most <= 11 ? 12 : most <= 22 ? 24 : 48;
        }
        InvalidateVisual();
    }

    static IEnumerable<double> Grid(int n) => Enumerable.Range(0, n + 1).Select(i => MinFreq * Math.Pow(MaxFreq / MinFreq, i / (double)n));

    double PlotW => Math.Max(1, ActualWidth - Left - Right);
    double PlotH => Math.Max(1, ActualHeight - Top - Bottom);
    double X(double freq) => Left + Math.Log(Math.Clamp(freq, MinFreq, MaxFreq) / MinFreq) / Math.Log(MaxFreq / MinFreq) * PlotW;
    double Y(double db) => Top + (1 - (db + _range) / (2 * _range)) * PlotH;
    double FreqAt(double x) => MinFreq * Math.Pow(MaxFreq / MinFreq, Math.Clamp((x - Left) / PlotW, 0, 1));
    double GainAt(double y) => Math.Clamp((1 - (y - Top) / PlotH) * 2 * _range - _range, -_range, _range);

    /// <summary>Where a band's handle is drawn.</summary>
    public Point HandleOf(Band b) => new(X(b.Freq), Y(b.Gain));

    /// <summary>The frequency and gain under a point, rounded to values worth reading.</summary>
    public (double Freq, double Gain) ValueAt(Point p)
    {
        double f = FreqAt(p.X), step = f < 100 ? 1 : f < 1000 ? 5 : f < 5000 ? 10 : 50;
        return (Math.Round(f / step) * step, Math.Round(GainAt(p.Y) * 10) / 10);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var text = Brush("TextFillColorSecondaryBrush", Colors.Gray);
        var ink = Brush("TextFillColorPrimaryBrush", Colors.Black);
        var line = new Pen(Brush("DividerStrokeColorDefaultBrush", Color.FromArgb(40, 128, 128, 128)), 1);
        var zero = new Pen(text, 1) { DashStyle = DashStyles.Dash };
        var accent = Brush("AccentFillColorDefaultBrush", System.Windows.SystemColors.AccentColor);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRectangle(System.Windows.Media.Brushes.Transparent, null, new Rect(RenderSize)); // makes the empty area clickable

        FormattedText Label(string s) => new(s, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, text, dpi);

        foreach (var (f, label) in new[] { (20.0, "20"), (50, "50"), (100, "100"), (200, "200"), (500, "500"), (1000, "1k"), (2000, "2k"), (5000, "5k"), (10000, "10k"), (20000, "20k") })
        {
            dc.DrawLine(line, new Point(X(f), Top), new Point(X(f), Top + PlotH));
            var t = Label(label);
            dc.DrawText(t, new Point(Math.Min(X(f) - t.Width / 2, ActualWidth - t.Width), Top + PlotH + 5));
        }
        for (int i = -2; i <= 2; i++)
        {
            double db = _range * i / 2;
            dc.DrawLine(i == 0 ? zero : line, new Point(Left, Y(db)), new Point(Left + PlotW, Y(db)));
            var t = Label(db > 0 ? $"+{db}" : $"{db}");
            dc.DrawText(t, new Point(Left - t.Width - 6, Y(db) - t.Height / 2));
        }

        DrawRanges(dc, text, ink, line, dpi);

        dc.PushClip(new RectangleGeometry(new Rect(Left, Top, PlotW, PlotH)));
        if (Selected is { } sel && _bands.Contains(sel)) dc.DrawGeometry(null, new Pen(accent, 1) { DashStyle = DashStyles.Dot }, Curve([sel], closed: false));
        var fill = accent.Clone();
        fill.Opacity = 0.15;
        dc.DrawGeometry(fill, null, Curve(_bands, closed: true));
        dc.DrawGeometry(null, new Pen(accent, 2) { LineJoin = PenLineJoin.Round }, Curve(_bands, closed: false));
        dc.Pop();

        foreach (var b in _bands)
        {
            bool on = b == Selected;
            dc.DrawEllipse(on ? accent : Brush("SolidBackgroundFillColorBaseBrush", Colors.White), new Pen(on ? ink : accent, 2), HandleOf(b), HandleRadius, HandleRadius);
        }
    }

    void DrawRanges(DrawingContext dc, Brush text, Brush ink, Pen line, double dpi)
    {
        bool tones = _labels == RangeLabels.Tone;
        foreach (var (r, i) in (tones ? Tones : _labels == RangeLabels.Games ? Games : []).Select((r, i) => (r, i)))
        {
            double y = 4 + r.Lane * LaneHeight, x = X(r.From), w = X(r.To) - x, from = X(r.StrongFrom), to = X(r.StrongTo);
            var t = new FormattedText(r.Name, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, tones ? text : ink, dpi);
            if (tones)
            {
                if (i % 2 == 0) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(14, 128, 128, 128)), null, new Rect(x, y, w, Top + PlotH - y));
                dc.DrawRectangle(null, line, new Rect(x, y, w, LaneHeight));
            }
            else
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(r.Color) { Opacity = 0.18 }, null, new Rect(x, y, w, LaneHeight - 2), 3, 3);
                dc.DrawRoundedRectangle(new SolidColorBrush(r.Color) { Opacity = 0.45 }, null, new Rect(from, y, to - from, LaneHeight - 2), 3, 3);
                (x, w) = (from, to - from);
            }
            dc.DrawText(t, new Point(x + (w - t.Width) / 2, y + (LaneHeight - (tones ? 0 : 2) - t.Height) / 2));
        }
    }

    Geometry Curve(IReadOnlyList<Band> bands, bool closed)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            int n = Math.Max(2, (int)(PlotW / 2));
            c.BeginFigure(new Point(Left, Y(closed ? 0 : Response.GainDb(bands, MinFreq))), closed, closed);
            foreach (double f in Grid(n)) c.LineTo(new Point(X(f), Y(Response.GainDb(bands, f))), true, true);
            if (closed) c.LineTo(new Point(Left + PlotW, Y(0)), true, true);
        }
        return g;
    }

    Brush Brush(string key, Color fallback) => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    Band? Hit(Point p) => _bands.Where(b => (HandleOf(b) - p).Length <= HandleRadius + 5).MinBy(b => (HandleOf(b) - p).Length);

    void Choose(Band? band) { Selected = band; BandSelected?.Invoke(band); InvalidateVisual(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        var hit = Hit(p);
        if (hit is null && e.ClickCount == 2 && p.Y >= Top) { AddRequested?.Invoke(p); return; }
        Choose(hit);
        if (hit is not null && CaptureMouse()) (_drag, _pressed, _grab, _moved) = (hit, p, HandleOf(hit) - p, false);
        e.Handled = true;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_drag is null) { Cursor = Hit(p) is null ? null : System.Windows.Input.Cursors.Hand; return; }
        if (!_moved && (p - _pressed).Length < 3) return; // a click only selects
        _moved = true;
        MoveBand(_drag, p + _grab);
    }

    public void MoveBand(Band band, Point p)
    {
        (band.Freq, band.Gain) = ValueAt(p);
        BandsEdited?.Invoke();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e) { _drag = null; Redraw(); }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (Hit(e.GetPosition(this)) is { } hit) RemoveRequested?.Invoke(hit);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if ((Hit(e.GetPosition(this)) ?? Selected) is not { } b) return;
        b.Q = Math.Round(Math.Clamp(b.Q * (e.Delta > 0 ? 1.12 : 1 / 1.12), 0.1, 20), 2);
        if (b != Selected) Choose(b);
        BandsEdited?.Invoke();
        Redraw();
        e.Handled = true;
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Selected is { } b) { RemoveRequested?.Invoke(b); e.Handled = true; }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info) => InvalidateVisual();
}
