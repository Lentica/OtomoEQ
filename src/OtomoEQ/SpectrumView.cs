using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OtomoEQ.Core;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace OtomoEQ;

/// <summary>Draws the two measured sounds, at matched loudness, over a frequency scale.</summary>
sealed class SpectrumView : FrameworkElement
{
    public static readonly Color WantedColor = Color.FromRgb(38, 160, 105), CoveringColor = Color.FromRgb(214, 120, 40);
    double[]? _wanted, _covering;
    bool[]? _measured;

    public void Show(SoundMatch.Spectrum? wanted, SoundMatch.Spectrum? covering)
    {
        (_wanted, _covering) = (Level(wanted), Level(covering));
        _measured = wanted?.Measured;
        InvalidateVisual();
        // How loud each recording was doesn't matter here, only where its sound is.
        static double[]? Level(SoundMatch.Spectrum? s) => s is null ? null : [.. s.Db.Select(d => d - s.Db.Max())];
    }

    protected override void OnRender(DrawingContext dc)
    {
        const double left = 12, right = 12, top = 8, bottom = 22, range = 50;
        double w = Math.Max(1, ActualWidth - left - right), h = Math.Max(1, ActualHeight - top - bottom);
        double lo = SoundMatch.Centers[0], hi = SoundMatch.Centers[^1];
        double X(double f) => left + Math.Log(f / lo) / Math.Log(hi / lo) * w;
        var text = TryFindResource("TextFillColorSecondaryBrush") as Brush ?? System.Windows.Media.Brushes.Gray;
        var line = new Pen(TryFindResource("DividerStrokeColorDefaultBrush") as Brush ?? System.Windows.Media.Brushes.Gray, 1);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var (f, label) in new[] { (50.0, "50 Hz"), (100, "100"), (200, "200"), (500, "500"), (1000, "1k"), (2000, "2k"), (5000, "5k"), (10000, "10k") })
        {
            double x = Math.Max(left, X(f));
            dc.DrawLine(line, new(x, top), new(x, top + h));
            var t = new FormattedText(label, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, text, dpi);
            dc.DrawText(t, new(Math.Max(0, x - t.Width / 2), top + h + 4));
        }
        Draw(_covering, CoveringColor, null);
        Draw(_wanted, WantedColor, _measured);

        void Draw(double[]? db, Color color, bool[]? measured)
        {
            if (db is null) return;
            var points = db.Select((d, i) => new Point(X(SoundMatch.Centers[i]), top + Math.Clamp(-d / range, 0, 1) * h)).ToList();
            Geometry Shape(bool closed)
            {
                var g = new StreamGeometry();
                using var c = g.Open();
                c.BeginFigure(closed ? new(points[0].X, top + h) : points[0], closed, closed);
                c.PolyLineTo(closed ? [.. points, new(points[^1].X, top + h)] : points, true, true);
                return g;
            }
            dc.DrawGeometry(new SolidColorBrush(color) { Opacity = 0.15 }, null, Shape(true));
            var pen = new Pen(new SolidColorBrush(color), 2) { LineJoin = PenLineJoin.Round };
            if (measured is null) { dc.DrawGeometry(null, pen, Shape(false)); return; }
            var dashed = new Pen(pen.Brush, 1.5) { DashStyle = new DashStyle([3, 3], 0) }; // estimates
            for (int i = 1; i < points.Count; i++) dc.DrawLine(measured[i - 1] && measured[i] ? pen : dashed, points[i - 1], points[i]);
            for (int i = 0; i < points.Count; i++) if (measured[i]) dc.DrawEllipse(pen.Brush, null, points[i], 2.5, 2.5);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info) => InvalidateVisual();
}
