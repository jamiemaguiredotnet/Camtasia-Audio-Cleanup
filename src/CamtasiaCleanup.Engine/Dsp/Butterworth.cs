using System.Numerics;

namespace CamtasiaCleanup.Engine.Dsp;

/// <summary>
/// Butterworth designs returned as cascaded biquads (second-order sections), matching what
/// <c>scipy.signal.butter(N, Wn, btype, output='sos')</c> produces: bilinear transform with
/// frequency pre-warping, conjugate pole pairs, the section with poles nearest the unit circle last,
/// and the overall gain folded into the first section.
/// </summary>
/// <remarks>
/// A "4th-order high-pass" is two biquads. A scipy "4th-order band-pass" (order N applied to the
/// low-pass prototype) is an 8th-order filter, i.e. FOUR biquads; see docs/deviations.md.
/// </remarks>
public static class Butterworth
{
    /// <summary>High-pass of the given (even) order: <c>order / 2</c> biquads.</summary>
    public static Biquad[] HighPass(int order, double cutoffHz, double sampleRate)
    {
        ValidateOrder(order);
        ValidateFreq(cutoffHz, sampleRate);
        double fs2 = 2.0 * sampleRate;
        double wo = fs2 * Math.Tan(Math.PI * cutoffHz / sampleRate);

        // Analog low-pass prototype poles (left half plane, unit circle), then LP -> HP: p -> wo / p, zeros at origin.
        var prototype = Prototype(order);
        var pAnalog = prototype.Select(p => wo / p).ToArray();
        double kAnalog = (Complex.One / Product(prototype.Select(p => -p))).Real;   // real(prod(-z) / prod(-p)), prototype has no zeros

        // Bilinear transform. Zeros at the origin map to z = +1.
        var pDigital = pAnalog.Select(p => (fs2 + p) / (fs2 - p)).ToArray();
        double kDigital = kAnalog * (Product(pAnalog.Select(_ => new Complex(fs2, 0))) /
                                     Product(pAnalog.Select(p => fs2 - p))).Real;

        var zeros = Enumerable.Repeat(1.0, order).ToArray();
        return ToSections(zeros, pDigital, kDigital);
    }

    /// <summary>
    /// Band-pass built from an order-<paramref name="order"/> low-pass prototype: <paramref name="order"/> biquads
    /// (an order 2N filter overall). Edge frequencies are the -3 dB points of the analog design.
    /// </summary>
    public static Biquad[] BandPass(int order, double lowHz, double highHz, double sampleRate)
    {
        ValidateOrder(order);
        ValidateFreq(lowHz, sampleRate);
        ValidateFreq(highHz, sampleRate);
        if (highHz <= lowHz) throw new ArgumentException("highHz must exceed lowHz.");

        double fs2 = 2.0 * sampleRate;
        double w1 = fs2 * Math.Tan(Math.PI * lowHz / sampleRate);
        double w2 = fs2 * Math.Tan(Math.PI * highHz / sampleRate);
        double bw = w2 - w1;
        double wo = Math.Sqrt(w1 * w2);

        // LP -> BP: each prototype pole p becomes the pair  p*bw/2 +- sqrt((p*bw/2)^2 - wo^2); N zeros at the origin.
        var pAnalog = new List<Complex>(2 * order);
        foreach (var p in Prototype(order))
        {
            var pl = p * (bw / 2.0);
            var root = Complex.Sqrt(pl * pl - wo * wo);
            pAnalog.Add(pl + root);
            pAnalog.Add(pl - root);
        }
        double kAnalog = Math.Pow(bw, order);

        // Bilinear: N analog zeros at 0 -> z = +1; the N missing zeros (degree difference) sit at z = -1.
        var pDigital = pAnalog.Select(p => (fs2 + p) / (fs2 - p)).ToArray();
        double kDigital = kAnalog * (Product(Enumerable.Repeat(new Complex(fs2, 0), order)) /
                                     Product(pAnalog.Select(p => fs2 - p))).Real;

        var zeros = Enumerable.Repeat(1.0, order).Concat(Enumerable.Repeat(-1.0, order)).ToArray();
        return ToSections(zeros, pDigital.ToArray(), kDigital);
    }

    // ---- internals -------------------------------------------------------------------------------------------

    private static Complex[] Prototype(int order)
    {
        var p = new Complex[order];
        for (int i = 0; i < order; i++)
        {
            int m = -order + 1 + 2 * i;
            p[i] = -Complex.Exp(new Complex(0, Math.PI * m / (2.0 * order)));
        }
        return p;
    }

    private static Complex Product(IEnumerable<Complex> values)
    {
        var acc = Complex.One;
        foreach (var v in values) acc *= v;
        return acc;
    }

    /// <summary>Pairs conjugate poles into sections; poles nearest the unit circle go last; gain on section 0.</summary>
    private static Biquad[] ToSections(double[] realZeros, Complex[] poles, double gain)
    {
        // One representative (Im > 0) pole per conjugate pair, farthest from the unit circle first.
        var upper = poles.Where(p => p.Imaginary > 1e-12).OrderBy(p => p.Magnitude).ToList();
        int n = upper.Count;
        if (n * 2 != poles.Length) throw new InvalidOperationException("Expected complex-conjugate pole pairs only.");
        if (realZeros.Length != 2 * n) throw new InvalidOperationException("Expected two zeros per section.");

        // High-pass: every zero is at z = +1, so every section is (z-1)^2.
        // Band-pass: half the zeros are at +1 and half at -1. As scipy does, give the double zero at +1 to the
        // pole pairs nearest z = +1 (smallest angle) and the double zero at -1 to the rest.
        bool allPlus = realZeros.All(z => z > 0);
        var lowAngle = new HashSet<Complex>(upper.OrderBy(p => Math.Atan2(p.Imaginary, p.Real)).Take(n / 2));

        var sections = new Biquad[n];
        for (int i = 0; i < n; i++)
        {
            double a1 = -2.0 * upper[i].Real;
            double a2 = upper[i].Real * upper[i].Real + upper[i].Imaginary * upper[i].Imaginary;
            double g = i == 0 ? gain : 1.0;
            double b1 = allPlus || lowAngle.Contains(upper[i]) ? -2.0 : 2.0;   // (z-1)^2 -> [1,-2,1]; (z+1)^2 -> [1,2,1]
            sections[i] = new Biquad(g, b1 * g, g, a1, a2);
        }
        return sections;
    }

    private static void ValidateOrder(int order)
    {
        if (order < 2 || order % 2 != 0) throw new ArgumentException("Order must be an even number >= 2.", nameof(order));
    }

    private static void ValidateFreq(double hz, double fs)
    {
        if (hz <= 0 || hz >= fs / 2) throw new ArgumentOutOfRangeException(nameof(hz), "Frequency must be in (0, fs/2).");
    }
}
