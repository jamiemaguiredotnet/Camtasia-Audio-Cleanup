using CamtasiaCleanup.Engine.Analysis;

namespace CamtasiaCleanup.Tests.Analysis;

/// <summary>Mouse clicks and keyboard taps: loud, sharp, short, and alone in quiet. Words must be left alone.</summary>
public class TapDetectorTests
{
    private const int Sr = Synth.SampleRate;

    /// <summary>A keystroke: a burst of noise that dies away exponentially (about 10 ms time constant).</summary>
    private static void AddTap(float[] buf, double at, double amp, int seed = 1)
    {
        var rng = new Random(seed);
        int a = (int)(at * Sr);
        for (int i = 0; i < (int)(0.08 * Sr) && a + i < buf.Length; i++)
            buf[a + i] += (float)(amp * Math.Exp(-i / (0.010 * Sr)) * (rng.NextDouble() * 2 - 1));
    }

    private static float[] Quiet(double seconds = 4) => Synth.Silence(seconds);
    private static double[] ToDouble(float[] f) => f.Select(x => (double)x).ToArray();

    [Fact]
    public void A_loud_sharp_click_alone_in_quiet_is_found()
    {
        var audio = Quiet();
        AddTap(audio, 2.0, 0.3);                                        // about -13 dB at the start

        var taps = TapDetector.Detect(ToDouble(audio), Sr);

        var tap = Assert.Single(taps);
        Assert.InRange(tap.Start, 1.98, 2.0);
        Assert.InRange(tap.PeakDb, -25, -5);
        Assert.InRange(tap.LengthMs, 20, 200);
    }

    [Fact]
    public void A_run_of_keystrokes_a_tenth_of_a_second_apart_is_one_group()
    {
        var audio = Quiet();
        for (int k = 0; k < 5; k++) AddTap(audio, 1.5 + k * 0.1, 0.25, seed: k + 3);

        var taps = TapDetector.Detect(ToDouble(audio), Sr);

        var group = Assert.Single(taps);
        Assert.InRange(group.Start, 1.48, 1.5);
        Assert.True(group.End > 1.9 && group.End < 2.2, $"ends at {group.End}");
    }

    [Fact]
    public void A_held_pitched_sound_like_a_word_is_left_alone()
    {
        var audio = Quiet();
        Synth.AddTone(audio, 1.0, 1.4, 220, 0.2, edgeSeconds: 0.003);   // a sharp attack, but it stays up for 400 ms
        Synth.AddTone(audio, 1.0, 1.4, 440, 0.1, edgeSeconds: 0.003);

        Assert.Empty(TapDetector.Detect(ToDouble(audio), Sr));
    }

    [Fact]
    public void A_click_right_next_to_a_word_is_left_alone()
    {
        var audio = Quiet();
        Synth.AddTone(audio, 1.0, 1.5, 220, 0.2);
        AddTap(audio, 1.52, 0.3);                                       // 20 ms after the word: part of how it ends

        Assert.Empty(TapDetector.Detect(ToDouble(audio), Sr));
    }

    [Fact]
    public void A_quiet_tick_is_left_to_the_mouth_click_rules()
    {
        var audio = Quiet();
        AddTap(audio, 2.0, 0.003);                                      // about -50 dB

        Assert.Empty(TapDetector.Detect(ToDouble(audio), Sr));
    }

    [Fact]
    public void A_slow_swell_is_not_a_click()
    {
        var audio = Quiet();
        Synth.AddNoise(audio, 1.0, 1.3, 0.2);                           // noise that fades in and out over 150 ms each way
        for (int i = 0; i < audio.Length; i++)
        {
            double t = (double)i / Sr;
            if (t >= 1.0 && t < 1.3) audio[i] *= (float)Math.Sin(Math.PI * (t - 1.0) / 0.3);
        }

        Assert.Empty(TapDetector.Detect(ToDouble(audio), Sr));
    }

    [Fact]
    public void Typing_at_a_relaxed_pace_with_room_noise_between_keys_is_one_group()
    {
        var audio = Quiet();
        Synth.AddNoise(audio, 0.0, 4.0, 0.0015);                        // room noise, about -56 dB
        double[] at = { 1.50, 1.69, 1.85, 2.04 };                      // 150-190 ms between keys
        for (int k = 0; k < at.Length; k++) AddTap(audio, at[k], 0.05 + 0.04 * (k % 2), seed: k + 11);

        var group = Assert.Single(TapDetector.Detect(ToDouble(audio), Sr));
        Assert.InRange(group.Start, 1.48, 1.5);
        Assert.True(group.End > 2.05, $"ends at {group.End}");
    }

    [Fact]
    public void A_click_is_still_found_when_a_word_starts_two_hundred_milliseconds_later()
    {
        var audio = Quiet();
        AddTap(audio, 1.0, 0.3);
        Synth.AddTone(audio, 1.22, 2.0, 220, 0.2);                      // speech right after, so the pair is not isolated

        var tap = Assert.Single(TapDetector.Detect(ToDouble(audio), Sr));
        Assert.InRange(tap.Start, 0.98, 1.0);
        Assert.True(tap.End < 1.2, $"ends at {tap.End}");
    }
}
