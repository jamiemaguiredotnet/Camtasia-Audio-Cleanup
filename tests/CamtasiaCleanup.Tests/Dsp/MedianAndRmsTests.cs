using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Tests.Dsp;

public class MedianAndRmsTests
{
    // ---- sliding median -------------------------------------------------------------------------------------

    [Fact]
    public void Median_removes_isolated_spikes_and_keeps_steps()
    {
        double[] x = [0, 0, 0, 9, 0, 0, 5, 5, 5, 5];
        var y = SlidingMedian.Filter(x, 3);
        Assert.Equal([0, 0, 0, 0, 0, 0, 5, 5, 5, 5], y);
    }

    [Fact]
    public void Median_of_constant_is_constant_including_edges()
    {
        var y = SlidingMedian.Filter(Enumerable.Repeat(2.5, 20).ToArray(), 7);
        Assert.All(y, v => Assert.Equal(2.5, v));
    }

    [Fact]
    public void Median_matches_brute_force_on_random_data()
    {
        var rng = new Random(1234);
        var x = Enumerable.Range(0, 300).Select(_ => Math.Round(rng.NextDouble() * 20 - 10)).ToArray();   // many ties
        foreach (int w in new[] { 1, 3, 5, 9 })
        {
            var y = SlidingMedian.Filter(x, w);
            for (int i = 0; i < x.Length; i++)
            {
                int lo = Math.Max(0, i - w / 2), hi = Math.Min(x.Length - 1, i + w / 2);
                var window = x[lo..(hi + 1)].OrderBy(v => v).ToArray();
                double expected = window.Length % 2 == 1 ? window[window.Length / 2] : 0.5 * (window[window.Length / 2 - 1] + window[window.Length / 2]);
                Assert.Equal(expected, y[i]);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Median_rejects_even_or_zero_windows(int w) =>
        Assert.Throws<ArgumentException>(() => SlidingMedian.Filter(new double[5], w));

    [Fact]
    public void Plain_median_matches_numpy_conventions()
    {
        Assert.Equal(3, SlidingMedian.Median([5, 1, 3]));
        Assert.Equal(2.5, SlidingMedian.Median([4, 1, 2, 3]));
    }

    // ---- framed RMS -----------------------------------------------------------------------------------------

    [Fact]
    public void Hann_matches_numpy_hanning()
    {
        double[] expected = [0.0, 0.18825509907063326, 0.6112604669781572, 0.9504844339512095, 0.9504844339512095, 0.6112604669781572, 0.18825509907063326, 0.0];
        var w = FramedRms.Hann(8);
        for (int i = 0; i < 8; i++) Assert.Equal(expected[i], w[i], 12);
    }

    [Fact]
    public void Digital_silence_reads_minus_180_dB()
    {
        var db = FramedRms.BlocksDb(new double[1000], 100);
        Assert.Equal(10, db.Length);
        Assert.All(db, v => Assert.Equal(-180.0, v, 6));
    }

    [Fact]
    public void Block_rms_of_a_sine_is_amplitude_over_root_two()
    {
        const int sr = 44100, hop = 88;
        var x = Enumerable.Range(0, sr).Select(n => 0.5 * Math.Sin(2 * Math.PI * 1000 * n / sr)).ToArray();
        var db = FramedRms.BlocksDb(x, hop);
        // Whole-number cycles are not guaranteed in 88 samples, so compare the long-run average power instead.
        double meanPower = db.Select(d => Math.Pow(10, d / 10)).Average();
        Assert.Equal(0.5 * 0.5 / 2, meanPower, 3);
        Assert.Equal(x.Length / hop, db.Length);
    }

    [Fact]
    public void Hann_frames_follow_the_reference_frame_count_and_level()
    {
        const int sr = 44100, hop = 441, win = 1323;
        var x = Enumerable.Range(0, sr * 2).Select(n => 0.5 * Math.Sin(2 * Math.PI * 440 * n / sr)).ToArray();
        var db = FramedRms.HannFramesDb(x, hop, win);
        Assert.Equal((x.Length - win) / hop, db.Length);
        // mean(hann^2) = 3/8 and a sine has mean square A^2/2, so rms = A * sqrt(3/16)  ->  -13.29 dB for A = 0.5.
        double expected = 20 * Math.Log10(0.5 * Math.Sqrt(3.0 / 16.0));
        Assert.Equal(expected, db[10], 1);
    }

    [Fact]
    public void Too_short_input_yields_no_frames() =>
        Assert.Empty(FramedRms.HannFramesDb(new double[100], 441, 1323));

    // ---- index -> time (regression: the reference once used index * 0.002) -----------------------------------

    [Fact]
    public void Index_to_seconds_uses_hop_over_sample_rate_not_a_rounded_constant()
    {
        const int sr = 44100;
        int hop = (int)(sr * 0.002);                 // 88 samples = 1.99546 ms, NOT 2 ms
        Assert.Equal(88, hop);

        long index = 53_500;                           // ~106.8 s into a recording
        double correct = FramedRms.IndexToSeconds(index, hop, sr);
        double buggy = index * 0.002;

        Assert.Equal(index * 88.0 / sr, correct, 12);
        Assert.Equal(106.7574, correct, 3);
        Assert.True(Math.Abs(buggy - correct) > 0.2, "the old constant would have drifted by roughly a quarter second");
    }

    [Fact]
    public void Index_to_seconds_is_exact_when_hop_divides_the_rate()
    {
        Assert.Equal(1.23, FramedRms.IndexToSeconds(123, 441, 44100), 12);
        Assert.Equal(1.23, FramedRms.IndexToSeconds(123, 480, 48000), 12);
    }
}
