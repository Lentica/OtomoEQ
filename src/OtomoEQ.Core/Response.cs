namespace OtomoEQ.Core;

/// <summary>Frequency response of a set of bands (RBJ biquads, as Equalizer APO uses).</summary>
public static class Response
{
    const double SampleRate = 48000;

    public static double GainDb(IEnumerable<Band> bands, double freq) => bands.Sum(b => GainDb(b, freq));

    public static double PeakDb(IReadOnlyList<Band> bands)
    {
        if (bands.Count == 0) return 0;
        var grid = Enumerable.Range(0, 400).Select(i => 20 * Math.Pow(1000, i / 399.0));
        return grid.Concat(bands.Select(b => b.Freq)).Max(f => GainDb(bands, f));
    }

    static double GainDb(Band band, double freq)
    {
        double a = Math.Pow(10, band.Gain / 40);
        double w0 = 2 * Math.PI * Math.Min(band.Freq, SampleRate / 2 - 1) / SampleRate;
        double cos = Math.Cos(w0), alpha = Math.Sin(w0) / (2 * band.Q), s = 2 * Math.Sqrt(a) * alpha;
        // A high shelf is a low shelf with the sign of the cosine terms flipped.
        double k = band.Type == BandType.HighShelf ? -1 : 1;
        var (b0, b1, b2, a0, a1, a2) = band.Type == BandType.Peak
            ? (1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a)
            : (a * (a + 1 - k * (a - 1) * cos + s), k * 2 * a * (a - 1 - k * (a + 1) * cos), a * (a + 1 - k * (a - 1) * cos - s),
               a + 1 + k * (a - 1) * cos + s, -k * 2 * (a - 1 + k * (a + 1) * cos), a + 1 + k * (a - 1) * cos - s);
        double w = 2 * Math.PI * freq / SampleRate;
        return 10 * Math.Log10(Power(b0, b1, b2, w) / Power(a0, a1, a2, w));
    }

    static double Power(double c0, double c1, double c2, double w)
    {
        double re = c0 + c1 * Math.Cos(w) + c2 * Math.Cos(2 * w);
        double im = c1 * Math.Sin(w) + c2 * Math.Sin(2 * w);
        return re * re + im * im;
    }
}
