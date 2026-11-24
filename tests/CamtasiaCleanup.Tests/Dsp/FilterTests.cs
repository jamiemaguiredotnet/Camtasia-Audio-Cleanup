using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Tests.Dsp;

/// <summary>
/// Expected values below were produced with scipy.signal (butter / sosfilt / sosfiltfilt, output='sos'); see
/// tests/golden/README.md for how to regenerate them.
/// </summary>
public class FilterTests
{
    private const double Tol = 1e-9;

    private static void AssertSections((double b0, double b1, double b2, double a1, double a2)[] expected, IReadOnlyList<Biquad> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(Math.Abs(expected[i].b0 - actual[i].B0) < Tol, $"section {i} b0: {expected[i].b0} vs {actual[i].B0}");
            Assert.True(Math.Abs(expected[i].b1 - actual[i].B1) < Tol, $"section {i} b1: {expected[i].b1} vs {actual[i].B1}");
            Assert.True(Math.Abs(expected[i].b2 - actual[i].B2) < Tol, $"section {i} b2: {expected[i].b2} vs {actual[i].B2}");
            Assert.True(Math.Abs(expected[i].a1 - actual[i].A1) < Tol, $"section {i} a1: {expected[i].a1} vs {actual[i].A1}");
            Assert.True(Math.Abs(expected[i].a2 - actual[i].A2) < Tol, $"section {i} a2: {expected[i].a2} vs {actual[i].A2}");
        }
    }

    // ---- design ---------------------------------------------------------------------------------------------

    [Fact]
    public void HighPass70Hz_matches_scipy_and_is_two_biquads()
    {
        var s = Butterworth.HighPass(4, 70, 44100);
        AssertSections(
        [
            (0.9870537127960188, -1.9741074255920377, 0.9870537127960188, -1.981641718346965, 0.9817402763234369),
            (1.0, -2.0, 1.0, -1.9922968190702584, 0.9923959069836793),
        ], s);
    }

    [Fact]
    public void HighPass2kHz_matches_scipy()
    {
        AssertSections(
        [
            (0.6881179899153391, -1.3762359798306782, 0.6881179899153391, -1.5236413003220306, 0.5876634687678299),
            (1.0, -2.0, 1.0, -1.7329280106367695, 0.8057442364623507),
        ], Butterworth.HighPass(4, 2000, 44100));
    }

    [Fact]
    public void BandPass100to1000_matches_scipy_four_sections()
    {
        AssertSections(
        [
            (1.4367403517116925e-05, 2.873480703423385e-05, 1.4367403517116925e-05, -1.8000059322097028, 0.8127003459932541),
            (1.0, 2.0, 1.0, -1.8965230075386303, 0.9151372442297776),
            (1.0, -2.0, 1.0, -1.9701537703155365, 0.9704435800376368),
            (1.0, -2.0, 1.0, -1.990562199495645, 0.9907728820465548),
        ], Butterworth.BandPass(4, 100, 1000, 44100));
    }

    [Fact]
    public void BandPass_at_8k_matches_scipy()
    {
        AssertSections(
        [
            (0.007184041070521214, 0.014368082141042429, 0.007184041070521214, -1.0159305734519262, 0.29474215376342267),
            (1.0, 2.0, 1.0, -1.1714825985661996, 0.6337000447072787),
            (1.0, -2.0, 1.0, -1.8400719920559148, 0.8481678305485328),
            (1.0, -2.0, 1.0, -1.9435286282842816, 0.9497868285396823),
        ], Butterworth.BandPass(4, 100, 1000, 8000));
    }

    [Fact]
    public void HighPass_is_minus3dB_at_cutoff_and_flat_in_passband()
    {
        var f = SosFilter.HighPass(4, 70, 44100);
        Assert.Equal(1.0 / Math.Sqrt(2.0), f.Magnitude(70, 44100), 6);
        Assert.Equal(1.0, f.Magnitude(5000, 44100), 4);
        Assert.True(f.Magnitude(10, 44100) < 0.001);          // 24 dB/octave below cutoff
    }

    [Fact]
    public void BandPass_is_minus3dB_at_both_edges()
    {
        var f = SosFilter.BandPass(4, 100, 1000, 44100);
        Assert.Equal(1.0 / Math.Sqrt(2.0), f.Magnitude(100, 44100), 3);
        Assert.Equal(1.0 / Math.Sqrt(2.0), f.Magnitude(1000, 44100), 3);
        Assert.Equal(1.0, f.Magnitude(Math.Sqrt(100 * 1000), 44100), 3);   // geometric centre
        Assert.True(f.Magnitude(10, 44100) < 1e-3);
        Assert.True(f.Magnitude(10000, 44100) < 1e-3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Invalid_orders_throw(int order) =>
        Assert.Throws<ArgumentException>(() => Butterworth.HighPass(order, 100, 44100));

    [Fact]
    public void Cutoff_above_nyquist_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Butterworth.HighPass(4, 30000, 44100));

    // ---- filtering ------------------------------------------------------------------------------------------

    private static double[] TestSignal()
    {
        const double fs = 8000;
        var x = new double[400];
        for (int n = 0; n < x.Length; n++)
            x[n] = Math.Sin(2 * Math.PI * 50 * n / fs) + 0.5 * Math.Sin(2 * Math.PI * 1500 * n / fs) + (n > 200 ? 0.25 : 0);
        return x;
    }

    private static readonly int[] Idx = [0, 1, 2, 150, 300, 399];

    [Fact]
    public void Causal_filter_matches_scipy_sosfilt()
    {
        var f = SosFilter.HighPass(4, 300, 8000);
        var y = f.Filter(TestSignal());
        double[] expected = [0.0, 0.3680849816201631, 0.09089112318702419, 0.4739843038895953, 0.4462327357769782, -0.32677321444113117];
        for (int i = 0; i < Idx.Length; i++) Assert.Equal(expected[i], y[Idx[i]], 9);
    }

    [Fact]
    public void FiltFilt_matches_scipy_sosfiltfilt_for_highpass()
    {
        var f = SosFilter.HighPass(4, 300, 8000);
        var y = f.FiltFilt(TestSignal());
        double[] expected = [0.03419103986433018, 0.49075586760239936, 0.37630724905363394, 0.35353795551258294, 0.4999628462304454, -0.030836824744573388];
        for (int i = 0; i < Idx.Length; i++) Assert.Equal(expected[i], y[Idx[i]], 9);
    }

    [Fact]
    public void FiltFilt_matches_scipy_sosfiltfilt_for_bandpass()
    {
        var f = SosFilter.BandPass(4, 100, 1000, 8000);
        var y = f.FiltFilt(TestSignal());
        double[] expected = [0.00910345828910174, 0.01564171590418164, 0.014627882804255822, 0.016707443473887203, 0.0015612021129110783, 0.02161657193474842];
        for (int i = 0; i < Idx.Length; i++) Assert.Equal(expected[i], y[Idx[i]], 9);
    }

    [Fact]
    public void FiltFilt_has_zero_phase_and_squared_gain()
    {
        const double fs = 44100, f0 = 1000;
        var f = SosFilter.HighPass(4, 500, fs);        // 1 kHz is one octave above cutoff
        var x = new double[20000];
        for (int n = 0; n < x.Length; n++) x[n] = Math.Sin(2 * Math.PI * f0 * n / fs);

        var y = f.FiltFilt(x);
        double expectedGain = Math.Pow(f.Magnitude(f0, fs), 2);

        // No phase shift: the filtered tone stays aligned with the input (correlation of the middle section ~ gain).
        double dot = 0, xx = 0, yy = 0;
        for (int n = 5000; n < 15000; n++) { dot += x[n] * y[n]; xx += x[n] * x[n]; yy += y[n] * y[n]; }
        Assert.Equal(expectedGain, dot / xx, 3);                     // projection on the input == gain => in phase
        Assert.Equal(expectedGain, Math.Sqrt(yy / xx), 3);
        // A causal pass of the same filter DOES shift the phase, so the projection is smaller than the amplitude.
        var yc = f.Filter(x);
        double dotC = 0, ycc = 0;
        for (int n = 5000; n < 15000; n++) { dotC += x[n] * yc[n]; ycc += yc[n] * yc[n]; }
        Assert.True(dotC / xx < Math.Sqrt(ycc / xx) - 0.01);
    }

    [Fact]
    public void FiltFilt_is_time_reversal_symmetric_away_from_the_edges()
    {
        // Exact symmetry only holds once start-up transients have died away: like scipy, the forward and backward
        // passes begin from different steady-state guesses (x[0] and the forward pass's last sample), so the
        // first/last few tens of samples legitimately differ.
        // The 100 Hz band edge at 8 kHz rings with a time constant of ~40 samples, so use a long signal and a wide guard band.
        var f = SosFilter.BandPass(4, 100, 1000, 8000);
        var x = new double[4000];
        for (int n = 0; n < x.Length; n++)
            x[n] = Math.Sin(2 * Math.PI * 50 * n / 8000.0) + 0.5 * Math.Sin(2 * Math.PI * 1500 * n / 8000.0) + (n > 2000 ? 0.25 : 0);
        var y = f.FiltFilt(x);
        var yr = f.FiltFilt(x.Reverse().ToArray()).Reverse().ToArray();
        for (int i = 1000; i < x.Length - 1000; i++) Assert.Equal(y[i], yr[i], 8);
    }

    [Fact]
    public void FiltFilt_of_dc_through_highpass_has_no_startup_transient()
    {
        var f = SosFilter.HighPass(4, 70, 44100);
        var y = f.FiltFilt(Enumerable.Repeat(0.5, 2000).ToArray());
        Assert.All(y, v => Assert.True(Math.Abs(v) < 1e-9));
    }

    [Fact]
    public void FiltFilt_rejects_signals_shorter_than_the_padding()
    {
        var f = SosFilter.HighPass(4, 70, 44100);
        Assert.Throws<ArgumentException>(() => f.FiltFilt(new double[10]));
    }
}
