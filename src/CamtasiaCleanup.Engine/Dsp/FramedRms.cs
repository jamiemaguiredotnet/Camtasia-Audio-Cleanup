namespace CamtasiaCleanup.Engine.Dsp;

/// <summary>Framed RMS envelopes in dB, as used by the reference's <c>feat.py</c> and <c>declick.py</c>.</summary>
public static class FramedRms
{
    /// <summary>Added before the log so digital silence reads -180 dB instead of -infinity (same as the reference).</summary>
    public const double Epsilon = 1e-9;

    /// <summary>NumPy's symmetric Hann window: <c>0.5 - 0.5 cos(2 pi n / (M - 1))</c>.</summary>
    public static double[] Hann(int length)
    {
        if (length < 1) throw new ArgumentOutOfRangeException(nameof(length));
        var w = new double[length];
        if (length == 1) { w[0] = 1; return w; }
        for (int n = 0; n < length; n++) w[n] = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * n / (length - 1));
        return w;
    }

    /// <summary>
    /// Overlapping, Hann-windowed frames (<c>feat.py</c>): frame i covers samples [i*hop, i*hop + window).
    /// Returns <c>(len - window) / hop</c> values of <c>20 log10( rms + 1e-9 )</c>.
    /// </summary>
    public static double[] HannFramesDb(ReadOnlySpan<double> x, int hop, int window)
    {
        if (hop < 1 || window < 1) throw new ArgumentOutOfRangeException();
        int n = (x.Length - window) / hop;
        if (n <= 0) return [];
        var w = Hann(window);
        var db = new double[n];
        for (int i = 0; i < n; i++)
        {
            int start = i * hop;
            double acc = 0;
            for (int k = 0; k < window; k++)
            {
                double v = x[start + k] * w[k];
                acc += v * v;
            }
            db[i] = 20.0 * Math.Log10(Math.Sqrt(acc / window) + Epsilon);
        }
        return db;
    }

    /// <summary>
    /// Non-overlapping, unwindowed blocks (<c>declick.py</c> <c>env()</c>): <c>len / hop</c> values.
    /// </summary>
    public static double[] BlocksDb(ReadOnlySpan<double> x, int hop)
    {
        if (hop < 1) throw new ArgumentOutOfRangeException(nameof(hop));
        int n = x.Length / hop;
        var db = new double[n];
        for (int i = 0; i < n; i++)
        {
            double acc = 0;
            int start = i * hop;
            for (int k = 0; k < hop; k++) acc += x[start + k] * x[start + k];
            db[i] = 20.0 * Math.Log10(Math.Sqrt(acc / hop) + Epsilon);
        }
        return db;
    }

    /// <summary>
    /// Start time in seconds of envelope index <paramref name="index"/>. Always <c>index * hop / sampleRate</c>:
    /// the reference once used <c>index * 0.002</c> for an 88-sample hop (really 1.9955 ms) and drifted by ~0.25 s
    /// after 107 s. Do not "simplify" this to a constant per-index step.
    /// </summary>
    public static double IndexToSeconds(long index, int hop, int sampleRate) => (double)(index * hop) / sampleRate;
}
