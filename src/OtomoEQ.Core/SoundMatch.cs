using System.Numerics;

namespace OtomoEQ.Core;

/// <summary>What a recording is of, which decides how the sound is found in it.</summary>
public enum SoundKind { Any, Footsteps, Gunshots }

/// <summary>
/// Compares a sound you want to hear with one that covers it and suggests bands that favor the first.
/// </summary>
public static class SoundMatch
{
    public const int Rate = 48000;
    const int Size = 4096, Hop = Size / 4;

    /// <summary>Middle of each third-octave band, 50 Hz to 12.7 kHz.</summary>
    public static readonly double[] Centers = [.. Enumerable.Range(-13, 25).Select(k => 1000 * Math.Pow(2, k / 3.0))];

    /// <param name="Db">Average level per band while the sound was playing.</param>
    /// <param name="Events">How many separate sounds were found, or 0 if it was measured as a whole.</param>
    /// <param name="Background">What played between those sounds.</param>
    /// <param name="Measured">Bands where the sound stood out; the others are estimates. Null if all were measured.</param>
    public sealed record Spectrum(double[] Db, int Events = 0, double[]? Background = null, bool[]? Measured = null);
    /// <param name="ImprovementDb">How much louder the wanted sound gets compared with the other one.</param>
    public sealed record Suggestion(List<Band> Bands, double ImprovementDb);

    /// <summary>Measures 48 kHz stereo samples. Returns null if the sound can't be found in them.</summary>
    /// <param name="heardWith">Bands that were on during the recording; their effect is taken out.</param>
    public static Spectrum? Measure(float[] stereo, IReadOnlyList<Band> heardWith, SoundKind kind = SoundKind.Any)
    {
        var weight = Centers.Select(f => Math.Pow(10, AWeight(f) / 10)).ToArray();
        int count = Math.Max(0, (stereo.Length / 2 - Size) / Hop + 1);
        var all = new double[count][];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i => all[i] = BandPower(stereo, i * Hop)); // a game may be running

        // Gunfire is the loudest thing there is, and may leave no gaps to compare with.
        if (kind != SoundKind.Gunshots && Quiet(all, weight, heardWith) is { } found) return found;
        return kind == SoundKind.Footsteps ? null : Loudest(all, weight, heardWith);
    }

    /// <summary>
    /// Finds short sounds by how they rise above what plays around them in many bands at once,
    /// so a step can be far quieter than the background as a whole.
    /// </summary>
    static Spectrum? Quiet(double[][] all, double[] weight, IReadOnlyList<Band> heardWith)
    {
        int count = all.Length, n = Centers.Length;
        if (count < 3 * Rate / 2 / Hop) return null; // 1.5 s
        var log = all.Select(p => p.Select(v => 10 * Math.Log10(v + 1e-13)).ToArray()).ToArray(); // -130 dB: below any real sound
        // Compare each moment with those 0.1 to 0.2 s before and after it, so wind that swells doesn't count.
        const int reach = Rate * 4 / 10 / Hop;
        var marks = new double[n][]; // per band: how unusual each moment is
        for (int b = 0; b < n; b++)
        {
            if (Centers[b] is < 90 or > 9000) continue; // rumble and hiss say little about steps
            var rise = new double[count];
            for (int i = 0; i < count; i++)
            {
                var near = new List<double>(12);
                for (int d = 5; d <= 10; d++)
                {
                    if (i - d >= 0) near.Add(log[i - d][b]);
                    if (i + d < count) near.Add(log[i + d][b]);
                }
                near.Sort();
                rise[i] = Math.Max(-8, log[i][b] - near[near.Count / 4]); // the quieter ones, or a step would make the gaps around it look unusual
            }
            var (usual, varies) = Usual(rise, 0.5);
            marks[b] = [.. rise.Select(r => Math.Clamp((r - usual) / varies, -4, 12))];
        }
        var used = Enumerable.Range(0, n).Where(b => marks[b] is not null).ToArray();
        var importance = new double[n];
        foreach (int b in used) importance[b] = 1;
        var (score, events) = Find();
        if (events.Count < 4) return null;
        // The clear ones show which bands they stand out in, and that finds the fainter ones.
        foreach (int b in used) importance[b] = Math.Max(0, events.Average(e => marks[b][e]) - 0.5);
        var again = Find();
        if (again.Events.Count >= events.Count) (score, events) = again;

        // Measure each one where it's strongest, not at its edge, which stands out just as much in silence.
        events = [.. events.Select(e => Enumerable.Range(e - 8, 17).Where(i => i >= 0 && i < count && score[i] >= 0.8 * score[e])
            .MaxBy(i => used.Where(b => marks[b][i] > 6).Sum(b => all[i][b] * weight[b]))).Distinct()];

        (double[] Score, List<int> Events) Find()
        {
            var sum = new double[count];
            foreach (int b in used) for (int i = 0; i < count; i++) sum[i] += importance[b] * marks[b][i];
            var (middle, unit) = Usual(sum, 0.4 * Math.Sqrt(importance.Sum(w => w * w)) + 1e-9);
            var z = sum.Select(v => (v - middle) / unit).ToArray();
            const int apart = Rate / 5 / Hop; // running takes about 0.3 s per step
            var found = new List<int>();
            foreach (int i in Enumerable.Range(0, count).Where(i => z[i] > 3.7).OrderByDescending(i => z[i]))
                if (found.All(e => Math.Abs(e - i) >= apart && Enumerable.Range(Math.Min(e, i), Math.Abs(e - i)).Min(j => z[j]) < 0.3 * z[i])) found.Add(i);
            found.Sort();
            return (z, found);
        }

        // Middle and spread of what's normal, from the lower part, which the steps themselves don't reach.
        static (double Middle, double Spread) Usual(double[] v, double least)
        {
            var o = v.Order().ToArray();
            double q30 = o[o.Length * 3 / 10], spread = Math.Max(least, (q30 - o[o.Length / 20]) / 1.12);
            return (q30 + 0.52 * spread, spread);
        }

        var isNear = new bool[count];
        foreach (int e in events) for (int i = Math.Max(0, e - 4); i <= Math.Min(count - 1, e + 4); i++) isNear[i] = true;
        var between = Enumerable.Range(0, count).Where(i => !isNear[i] && score[i] < 2.5).ToArray();
        if (between.Length < 10) return null;
        double[] own = new double[n], error = new double[n], background = new double[n];
        var sure = new bool[n];
        for (int b = 0; b < n; b++)
        {
            background[b] = between.Average(i => all[i][b]);
            var rises = events.Select(e =>
            {
                var near = between.Where(i => Math.Abs(i - e) <= reach).Select(i => all[i][b]).DefaultIfEmpty(background[b]);
                return all[e][b] - near.Average();
            }).ToArray();
            own[b] = rises.Average();
            double varies = Math.Sqrt(rises.Sum(r => Math.Pow(r - own[b], 2)) / (rises.Length - 1));
            error[b] = varies / Math.Sqrt(rises.Length);
            sure[b] = own[b] > 2.5 * error[b] && own[b] > 1e-13;
        }
        if (!sure.Any(x => x)) return null;
        double top = Enumerable.Range(0, n).Where(b => sure[b]).Max(b => own[b] * weight[b]);
        if (top < 1e-4 * background.Zip(weight, (p, w) => p * w).Sum()) return null; // 40 dB below everything else: nobody hears that
        // Where the sound can't be told from the background, assume it fades out from the bands where it can.
        var level = own.Select((p, b) => sure[b] ? p : Math.Min(Math.Max(0, p) + error[b],
            Enumerable.Range(0, n).Where(o => sure[o]).Max(o => own[o] * Math.Pow(10, -0.4 * Math.Abs(o - b)))));
        return new([.. level.Select((p, b) => 10 * Math.Log10(p + 1e-14) - Response.GainDb(heardWith, Centers[b]))], events.Count,
            [.. background.Select((p, b) => 10 * Math.Log10(p + 1e-14) - Response.GainDb(heardWith, Centers[b]))], sure);
    }

    /// <summary>Measures the loudest part of a recording.</summary>
    static Spectrum? Loudest(double[][] all, double[] weight, IReadOnlyList<Band> heardWith)
    {
        var frames = all.Select(p => (Power: p, Loudness: p.Zip(weight, (v, w) => v * w).Sum())).Where(f => f.Loudness > 1e-9).ToList(); // -90 dB: nothing playing
        if (frames.Count < 16) return null;
        frames.Sort((a, b) => b.Loudness.CompareTo(a.Loudness));

        // Shots are short. The loudest quarter is mostly them, the quietest fifth is what plays in between.
        var loudest = Mean(frames.Take(Math.Max(6, frames.Count / 4)));
        var quiet = Mean(frames.TakeLast(Math.Max(1, frames.Count / 5)));
        if (loudest.Zip(weight, (p, w) => p * w).Sum() < 1e-7) return null; // -70 dB
        return new([.. loudest.Select((p, i) =>
        {
            double own = p > 4 * quiet[i] ? p - quiet[i] : p; // a steady sound has no gaps to subtract
            return 10 * Math.Log10(own + 1e-14) - Response.GainDb(heardWith, Centers[i]);
        })]);

        static double[] Mean(IEnumerable<(double[] Power, double Loudness)> some)
        {
            var list = some.ToList();
            return [.. Centers.Select((_, i) => list.Average(f => f.Power[i]))];
        }
    }

    public static Suggestion Suggest(Spectrum wanted, Spectrum covering)
    {
        int n = Centers.Length;
        // Loud low sounds also hide what's above them.
        var cover = (double[])covering.Db.Clone();
        for (int i = 1; i < n; i++) cover[i] = Math.Max(cover[i], cover[i - 1] - 8);

        var heard = wanted.Db.Select((d, i) => d + AWeight(Centers[i])).ToArray();
        double top = heard.Max();
        var loud = covering.Db.Select((d, i) => d + AWeight(Centers[i])).ToArray();
        double loudTop = loud.Max();
        var matters = heard.Select(h => Math.Pow(10, Math.Max(-3, (h - top) / 20))).ToArray();
        var lead = Smooth([.. wanted.Db.Select((d, i) => d - cover[i])]);
        double middle = lead.Zip(matters, (l, m) => l * m).Sum() / matters.Sum();
        var goal = lead.Select((l, i) =>
        {
            double g = 0.5 * (l - middle);
            if (heard[i] < top - 25) g = loud[i] < loudTop - 25 ? 0 : Math.Min(g, 0); // hardly any of the wanted sound here to bring out
            // High frequencies tell you where a sound comes from, so never take much away.
            // Go easy where the wanted sound is only an estimate: it may be there, hidden by the background.
            bool estimate = wanted.Measured is { } m && !m[i];
            return Math.Clamp(g, Centers[i] >= 4000 ? -2 : estimate && Centers[i] > 200 ? -3 : -6, estimate ? 2 : 5);
        }).ToArray();

        // Only differences matter, so leave out whatever would just change the volume.
        var bands = new List<Band>();
        // The shelf that comes closest to the goal in the lows. It only reaches half its gain at its own frequency.
        var shelf = new[] { 80.0, 100, 120, 150, 200, 250 }
            .SelectMany(f => Enumerable.Range(-12, 23).Select(g => new Band { Type = BandType.LowShelf, Freq = f, Gain = g / 2.0, Q = 0.7 }))
            .MinBy(b => Enumerable.Range(0, n).Where(i => Centers[i] < 520).Sum(i => Math.Pow(goal[i] - Response.GainDb([b], Centers[i]), 2)))!;
        if (Math.Abs(shelf.Gain) >= 1) bands.Add(shelf);
        for (int count = 0; count < 4; count++)
        {
            var rest = Smooth([.. goal.Select((g, i) => g - Response.GainDb(bands, Centers[i]))]);
            // Bands close together would mostly correct each other.
            int at = Enumerable.Range(0, n).Where(i => Centers[i] is > 150 and < 9000 && bands.All(b => Math.Abs(Math.Log2(Centers[i] / b.Freq)) > 0.8))
                .DefaultIfEmpty(-1).MaxBy(i => i < 0 ? 0 : Math.Abs(rest[i]));
            if (at < 0) break;
            if (Math.Abs(rest[at]) < 1) break;
            bands.Add(new() { Freq = Math.Round(Centers[at] / 10) * 10, Gain = Round(Math.Clamp(rest[at], -5, 5)), Q = 1.2 });
        }
        bands = [.. bands.Where(b => b.Gain != 0).OrderBy(b => b.Freq)];
        return new(bands, Loudness(wanted.Db, bands) - Loudness(wanted.Db, []) - (Loudness(covering.Db, bands) - Loudness(covering.Db, [])));

        static double Round(double g) => Math.Round(g * 2) / 2;
        static double Loudness(double[] db, List<Band> bands) =>
            10 * Math.Log10(db.Select((d, i) => Math.Pow(10, (d + AWeight(Centers[i]) + Response.GainDb(bands, Centers[i])) / 10)).Sum());
    }

    static double[] Smooth(double[] v) => [.. v.Select((x, i) => (v[Math.Max(0, i - 1)] + 2 * x + v[Math.Min(v.Length - 1, i + 1)]) / 4)];

    /// <summary>How sensitive ears are at a frequency, in dB relative to 1 kHz.</summary>
    static double AWeight(double f)
    {
        double q = f * f;
        return 2 + 20 * Math.Log10(12194.0 * 12194 * q * q / ((q + 20.6 * 20.6) * Math.Sqrt((q + 107.7 * 107.7) * (q + 737.9 * 737.9)) * (q + 12194.0 * 12194)));
    }

    static double[] BandPower(float[] stereo, int start)
    {
        // Left as the real part and right as the imaginary part: one transform gives the power of both.
        var x = new Complex[Size];
        for (int i = 0; i < Size; i++)
        {
            double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Size);
            x[i] = new(stereo[2 * (start + i)] * w, stereo[2 * (start + i) + 1] * w);
        }
        Transform(x);
        const double bin = (double)Rate / Size, scale = 1 / (Size * (double)Size * 0.375);
        return [.. Centers.Select(c =>
        {
            double lo = c / Math.Pow(2, 1 / 6.0) / bin, hi = c * Math.Pow(2, 1 / 6.0) / bin, sum = 0;
            for (int k = (int)Math.Round(lo); k <= (int)Math.Round(hi); k++)
            {
                double part = Math.Min(hi, k + 0.5) - Math.Max(lo, k - 0.5); // bins at the edges count partly
                if (part > 0) sum += part * (Abs2(x[k]) + Abs2(x[Size - k]));
            }
            return sum * scale;
        })];
        static double Abs2(Complex c) => c.Real * c.Real + c.Imaginary * c.Imaginary;
    }

    /// <summary>Fast Fourier transform in place; the length is a power of two.</summary>
    static void Transform(Complex[] x)
    {
        int n = x.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (x[i], x[j]) = (x[j], x[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (int k = 0; k < len / 2; k++, w *= step)
                {
                    var (a, b) = (x[i + k], x[i + k + len / 2] * w);
                    (x[i + k], x[i + k + len / 2]) = (a + b, a - b);
                }
            }
        }
    }
}
