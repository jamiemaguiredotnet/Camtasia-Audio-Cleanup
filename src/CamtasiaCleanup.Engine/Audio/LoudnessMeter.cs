using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Engine.Audio;

/// <summary>
/// ITU-R BS.1770-4 integrated loudness (LUFS): K-weighting, 400 ms blocks with 75 % overlap,
/// -70 LUFS absolute gate, then a -10 LU relative gate. Channels are weighted 1.0 (mono / stereo).
/// </summary>
public static class LoudnessMeter
{
    public static double IntegratedLufs(AudioBuffer audio)
    {
        int sr = audio.SampleRate;
        var weighted = audio.Channels.Select(ch => KWeight(ch.Select(v => (double)v).ToArray(), sr)).ToArray();

        int block = (int)Math.Round(0.4 * sr), hop = (int)Math.Round(0.1 * sr);
        int n = audio.Length;
        if (n < block) return double.NegativeInfinity;

        var energies = new List<double>();                  // sum over channels of mean-square, per block
        for (int start = 0; start + block <= n; start += hop)
        {
            double sum = 0;
            foreach (var ch in weighted)
            {
                double acc = 0;
                for (int i = start; i < start + block; i++) acc += ch[i] * ch[i];
                sum += acc / block;
            }
            energies.Add(sum);
        }

        static double ToLufs(double e) => -0.691 + 10.0 * Math.Log10(e);
        var aboveAbs = energies.Where(e => e > 0 && ToLufs(e) > -70.0).ToList();
        if (aboveAbs.Count == 0) return double.NegativeInfinity;

        double relThreshold = ToLufs(aboveAbs.Average()) - 10.0;
        var gated = aboveAbs.Where(e => ToLufs(e) > relThreshold).ToList();
        return gated.Count == 0 ? double.NegativeInfinity : ToLufs(gated.Average());
    }

    /// <summary>Stage 1: head-related high shelf (+4 dB). Stage 2: RLB high-pass at ~38 Hz.</summary>
    private static double[] KWeight(double[] x, int sampleRate) =>
        new SosFilter(KWeightingSections(sampleRate)).Filter(x);

    /// <summary>
    /// K-weighting as two biquads, derived from the analog filter parameters (the libebur128 formulation). At 48 kHz
    /// this reproduces the coefficients printed in ITU-R BS.1770 exactly; other rates use the same analog filter.
    /// </summary>
    internal static Biquad[] KWeightingSections(double fs)
    {
        // Stage 1: shelving filter.
        const double f0 = 1681.974450955533, g = 3.999843853973347, q = 0.7071752369554196;
        double k = Math.Tan(Math.PI * f0 / fs);
        double vh = Math.Pow(10.0, g / 20.0), vb = Math.Pow(vh, 0.4996667741545416);
        double a0 = 1.0 + k / q + k * k;
        var shelf = new Biquad(
            (vh + vb * k / q + k * k) / a0,
            2.0 * (k * k - vh) / a0,
            (vh - vb * k / q + k * k) / a0,
            2.0 * (k * k - 1.0) / a0,
            (1.0 - k / q + k * k) / a0);

        // Stage 2: revised low-frequency B-curve (high-pass).
        const double f1 = 38.13547087602444, q1 = 0.5003270373238773;
        double k1 = Math.Tan(Math.PI * f1 / fs);
        double a01 = 1.0 + k1 / q1 + k1 * k1;
        var rlb = new Biquad(1.0, -2.0, 1.0, 2.0 * (k1 * k1 - 1.0) / a01, (1.0 - k1 / q1 + k1 * k1) / a01);

        return [shelf, rlb];
    }
}
