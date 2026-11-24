namespace CamtasiaCleanup.Engine.Dsp;

/// <summary>A cascade of biquads with causal and zero-phase (filtfilt) application.</summary>
public sealed class SosFilter
{
    private readonly Biquad[] _sections;

    public SosFilter(IEnumerable<Biquad> sections)
    {
        _sections = sections.ToArray();
        if (_sections.Length == 0) throw new ArgumentException("At least one section is required.");
    }

    public IReadOnlyList<Biquad> Sections => _sections;

    public static SosFilter HighPass(int order, double cutoffHz, double sampleRate) =>
        new(Butterworth.HighPass(order, cutoffHz, sampleRate));

    public static SosFilter BandPass(int order, double lowHz, double highHz, double sampleRate) =>
        new(Butterworth.BandPass(order, lowHz, highHz, sampleRate));

    /// <summary>Combined magnitude response of the cascade (single pass).</summary>
    public double Magnitude(double freqHz, double sampleRate)
    {
        double m = 1.0;
        foreach (var s in _sections) m *= s.Magnitude(freqHz, sampleRate);
        return m;
    }

    /// <summary>Causal filtering with zero initial state (what <c>scipy.signal.sosfilt</c> does by default).</summary>
    public double[] Filter(ReadOnlySpan<double> x)
    {
        var y = x.ToArray();
        FilterInPlace(y, null);
        return y;
    }

    /// <summary>
    /// Zero-phase filtering: forward pass, reverse, forward pass, reverse. Like <c>scipy.signal.sosfiltfilt</c> the
    /// signal is odd-extended by <c>3 * (2 * sections + 1)</c> samples at each end and each pass starts from the
    /// steady-state response to the first sample, so there is no start-up transient. Overall gain is |H|^2.
    /// </summary>
    public double[] FiltFilt(ReadOnlySpan<double> x)
    {
        int edge = 3 * (2 * _sections.Length + 1);
        if (x.Length <= edge) throw new ArgumentException($"Input must be longer than {edge} samples for zero-phase filtering.");

        // Odd extension: 2*x[0] - x[edge..1] , x , 2*x[n-1] - x[n-2 .. n-edge-1]
        var ext = new double[x.Length + 2 * edge];
        for (int i = 0; i < edge; i++) ext[i] = 2.0 * x[0] - x[edge - i];
        x.CopyTo(ext.AsSpan(edge));
        for (int i = 0; i < edge; i++) ext[edge + x.Length + i] = 2.0 * x[^1] - x[^(2 + i)];

        var zi = SteadyStateZi();

        // Pass 1 (forward) and pass 2 (the same filter run over the reversed signal), then reverse back.
        FilterInPlace(ext, Scale(zi, ext[0]));
        Array.Reverse(ext);
        FilterInPlace(ext, Scale(zi, ext[0]));
        Array.Reverse(ext);

        var y = new double[x.Length];
        Array.Copy(ext, edge, y, 0, x.Length);
        return y;
    }

    /// <summary>Per-section initial state that gives the steady-state response to a unit step (<c>sosfilt_zi</c>).</summary>
    public (double z1, double z2)[] SteadyStateZi()
    {
        var zi = new (double, double)[_sections.Length];
        double scale = 1.0;
        foreach (var (s, i) in _sections.Select((s, i) => (s, i)))
        {
            double aSum = 1.0 + s.A1 + s.A2;
            double g = (s.B0 + s.B1 + s.B2) / aSum;               // H(1) of this section alone
            double z2 = s.B2 - s.A2 * g;
            double z1 = s.B1 - s.A1 * g + z2;
            zi[i] = (scale * z1, scale * z2);
            scale *= g;
        }
        return zi;
    }

    private static (double z1, double z2)[]? Scale((double z1, double z2)[] zi, double k) =>
        zi.Select(z => (z.z1 * k, z.z2 * k)).ToArray();

    /// <summary>Direct form II transposed, one section after another.</summary>
    private void FilterInPlace(double[] data, (double z1, double z2)[]? zi)
    {
        for (int s = 0; s < _sections.Length; s++)
        {
            var c = _sections[s];
            double z1 = zi?[s].z1 ?? 0.0, z2 = zi?[s].z2 ?? 0.0;
            for (int n = 0; n < data.Length; n++)
            {
                double x = data[n];
                double y = c.B0 * x + z1;
                z1 = c.B1 * x - c.A1 * y + z2;
                z2 = c.B2 * x - c.A2 * y;
                data[n] = y;
            }
        }
    }
}
