namespace CamtasiaCleanup.Engine.Dsp;

/// <summary>
/// One second-order IIR section, normalised so a0 = 1:
/// <c>y[n] = b0 x[n] + b1 x[n-1] + b2 x[n-2] - a1 y[n-1] - a2 y[n-2]</c>.
/// </summary>
public readonly record struct Biquad(double B0, double B1, double B2, double A1, double A2)
{
    /// <summary>Gain at DC (z = 1). Zero for band-pass and high-pass sections.</summary>
    public double DcGain => (B0 + B1 + B2) / (1.0 + A1 + A2);

    /// <summary>Magnitude of the frequency response at <paramref name="freqHz"/>.</summary>
    public double Magnitude(double freqHz, double sampleRate)
    {
        double w = 2.0 * Math.PI * freqHz / sampleRate;
        var z1 = System.Numerics.Complex.FromPolarCoordinates(1.0, -w);   // z^-1
        var z2 = z1 * z1;                                                  // z^-2
        var num = B0 + B1 * z1 + B2 * z2;
        var den = 1.0 + A1 * z1 + A2 * z2;
        return (num / den).Magnitude;
    }
}
