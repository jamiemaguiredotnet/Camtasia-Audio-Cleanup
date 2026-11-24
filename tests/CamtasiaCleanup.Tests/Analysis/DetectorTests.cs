using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;

namespace CamtasiaCleanup.Tests.Analysis;

public class DetectorTests
{
    private const int Sr = Synth.SampleRate;

    // ---- pauses ----------------------------------------------------------------------------------------------

    [Fact]
    public void Tone_bursts_become_speech_events_at_roughly_the_right_times()
    {
        var x = Synth.Silence(10);
        Synth.AddTone(x, 1.0, 2.0, 220, 0.1);
        Synth.AddTone(x, 5.0, 6.0, 220, 0.1);

        var r = SpeechAnalyzer.Analyze(x.Select(v => (double)v).ToArray(), Sr);

        Assert.Equal(2, r.Speech.Count);
        Assert.Empty(r.Noise);
        // Frames are 30 ms long and reported at their start, so an event reads up to ~30 ms early.
        Assert.InRange(r.Speech[0].Start, 0.93, 1.02);
        Assert.InRange(r.Speech[0].End, 1.93, 2.02);
        Assert.InRange(r.Speech[1].Start, 4.93, 5.02);
        Assert.Equal(10.0, r.LengthSeconds, 6);
    }

    [Fact]
    public void Runs_closer_than_60ms_merge_but_further_apart_do_not()
    {
        var x = Synth.Silence(5);
        Synth.AddTone(x, 1.00, 1.30, 220, 0.1);
        Synth.AddTone(x, 1.33, 1.60, 220, 0.1);         // 30 ms gap: one event
        Synth.AddTone(x, 2.50, 2.80, 220, 0.1);
        Synth.AddTone(x, 2.95, 3.20, 220, 0.1);         // 150 ms gap: two events

        var r = SpeechAnalyzer.Analyze(x.Select(v => (double)v).ToArray(), Sr);
        Assert.Equal(3, r.Speech.Count);
    }

    [Fact]
    public void Short_quiet_bursts_and_anything_below_minus_45_dB_are_noise_not_speech()
    {
        var x = Synth.Silence(8);
        Synth.AddTone(x, 1.0, 2.0, 220, 0.1);           // speech
        Synth.AddNoise(x, 3.0, 3.04, 0.05);              // 40 ms quiet smack (about -39 dB): noise
        Synth.AddTone(x, 5.0, 6.5, 220, 0.01);           // long but very quiet (-53 dB): noise

        var r = SpeechAnalyzer.Analyze(x.Select(v => (double)v).ToArray(), Sr);
        Assert.Single(r.Speech);
        Assert.Equal(2, r.Noise.Count);
    }

    [Fact]
    public void Digital_silence_has_no_events()
    {
        var r = SpeechAnalyzer.Analyze(new double[Sr * 3], Sr);
        Assert.Empty(r.Speech);
        Assert.Empty(r.Noise);
    }

    // ---- clicks ----------------------------------------------------------------------------------------------

    [Fact]
    public void An_isolated_6ms_click_is_found_with_the_right_time_and_removed()
    {
        var x = Synth.Silence(5);
        Synth.AddTone(x, 1.0, 2.0, 220, 0.1);
        Synth.AddNoise(x, 3.000, 3.006, 0.02);

        var clicks = ClickDetector.Detect(x.Select(v => (double)v).ToArray(), Sr);

        var click = Assert.Single(clicks);
        Assert.InRange(click.Start, 2.995, 3.004);                 // envelope index * hop / sampleRate, not a rounded constant
        Assert.InRange(click.LengthMs, 4, 12);
        Assert.InRange(click.PeakDb, -50, -30);

        var audio = Synth.Mono((float[])x.Clone());
        ClickDetector.Apply(audio, clicks);
        var cleaned = audio.Channels[0];
        Assert.All(cleaned[(int)(3.0 * Sr)..(int)(3.006 * Sr)], v => Assert.Equal(0f, v));
        Assert.Equal(x[(int)(1.5 * Sr)], cleaned[(int)(1.5 * Sr)]);        // speech untouched
    }

    [Fact]
    public void Click_time_does_not_drift_late_in_a_long_recording()
    {
        // Regression: the reference once converted envelope index -> seconds with index * 0.002 (the hop is really
        // 88 samples = 1.99546 ms), which put events ~0.25 s late by 107 s.
        var x = Synth.Silence(110);
        Synth.AddNoise(x, 107.000, 107.006, 0.02);

        var clicks = ClickDetector.Detect(x.Select(v => (double)v).ToArray(), Sr);

        var click = Assert.Single(clicks);
        Assert.InRange(click.Start, 106.995, 107.004);
        int hop = ClickDetector.EnvelopeHop(Sr);
        Assert.Equal(88, hop);
        Assert.Equal(click.SampleStart / (double)Sr, click.Start, 9);
    }

    private static List<ClickIsland> Detect(float[] x) => ClickDetector.Detect(x.Select(v => (double)v).ToArray(), Sr);

    [Fact]
    public void Voice_band_energy_protects_a_sound_from_removal()
    {
        // Same level (0.02 = -34 dB), same 20 ms length. Broadband noise has little energy in 100-1000 Hz: a click.
        // A 150 Hz tone is all voice band (> -42 dB for 20 ms, limit is 12 ms): speech-like, so it stays.
        var noise = Synth.Silence(3); Synth.AddNoise(noise, 1.0, 1.020, 0.02);
        var voiced = Synth.Silence(3); Synth.AddTone(voiced, 1.0, 1.020, 150, 0.02, edgeSeconds: 0.002);

        Assert.Single(Detect(noise));
        Assert.Empty(Detect(voiced));
    }

    [Fact]
    public void Sounds_longer_than_150ms_are_never_clicks()
    {
        var shortBreath = Synth.Silence(3); Synth.AddNoise(shortBreath, 1.0, 1.020, 0.005, seed: 3);
        var longBreath = Synth.Silence(3);  Synth.AddNoise(longBreath, 1.0, 1.300, 0.005, seed: 3);   // 300 ms steady breath

        Assert.Single(Detect(shortBreath));
        Assert.Empty(Detect(longBreath));
    }

    [Fact]
    public void Loud_events_peaking_above_minus_30_dB_are_never_clicks()
    {
        var quiet = Synth.Silence(3); Synth.AddNoise(quiet, 1.0, 1.010, 0.02, seed: 5);
        var loud = Synth.Silence(3);  Synth.AddNoise(loud, 1.0, 1.010, 0.7, seed: 5);

        Assert.Single(Detect(quiet));
        Assert.Empty(Detect(loud));
    }

    [Fact]
    public void Between_30_and_120ms_only_spiky_high_frequency_bursts_count_as_clicks()
    {
        // 60 ms of steady noise is not spiky (flat envelope): kept. A decaying smack (loud start, fading) is spiky: removed.
        var steady = Synth.Silence(3); Synth.AddNoise(steady, 1.0, 1.060, 0.005, seed: 9);
        var smack = Synth.Silence(3);
        var rng = new Random(9);
        for (int i = 0; i < (int)(0.060 * Sr); i++)
            smack[(int)(1.0 * Sr) + i] = (float)(0.02 * Math.Exp(-i / (0.006 * Sr)) * (rng.NextDouble() * 2 - 1));

        Assert.Empty(Detect(steady));
        Assert.Single(Detect(smack));
    }

    [Fact]
    public void Click_fades_ramp_over_3ms_and_clamp_at_the_file_edges()
    {
        var audio = Synth.Mono(Enumerable.Repeat(1f, Sr).ToArray());
        int fade = ClickDetector.FadeSamples(Sr);
        Assert.Equal(132, fade);

        var click = new ClickIsland(0.5, 0.51, 10, -50, 9999, 9999, 22050, 22500);
        ClickDetector.Apply(audio, [click]);
        var ch = audio.Channels[0];
        Assert.Equal(1f, ch[22050 - fade]);                          // outer edge of the fade-down: full level
        Assert.Equal(0f, ch[22050]);                                 // island: silent
        Assert.Equal(0f, ch[22499]);
        Assert.Equal(0f, ch[22500]);                                 // fade-up starts at 0...
        Assert.Equal(1f, ch[22500 + fade - 1], 3);                   // ...and reaches 1 after `fade` samples
        Assert.Equal(1f, ch[22500 + fade]);

        // An island right at the start of the file must not throw or index out of range.
        var edge = Synth.Mono(Enumerable.Repeat(1f, 1000).ToArray());
        ClickDetector.Apply(edge, [new ClickIsland(0, 0.001, 1, -50, 9999, 9999, 0, 44)]);
        Assert.Equal(0f, edge.Channels[0][0]);
    }

    [Fact]
    public void Click_mask_applies_to_every_channel()
    {
        var ch0 = Enumerable.Repeat(0.5f, 5000).ToArray();
        var ch1 = Enumerable.Repeat(-0.5f, 5000).ToArray();
        var stereo = new AudioBuffer(Sr, [ch0, ch1]);
        ClickDetector.Apply(stereo, [new ClickIsland(0.05, 0.06, 10, -50, 9999, 9999, 2500, 2900)]);
        Assert.Equal(0f, stereo.Channels[0][2600]);
        Assert.Equal(0f, stereo.Channels[1][2600]);
        Assert.Equal(-0.5f, stereo.Channels[1][100]);
    }

    // ---- CHECK -----------------------------------------------------------------------------------------------

    [Fact]
    public void An_isolated_loud_burst_between_long_pauses_is_flagged_but_normal_speech_is_not()
    {
        var x = Synth.Silence(20);
        Synth.AddTone(x, 1.0, 2.5, 220, 0.1);              // sentence start...
        Synth.AddTone(x, 2.6, 4.0, 220, 0.1);              // ...continued: not isolated
        Synth.AddTone(x, 8.0, 8.5, 220, 0.2);              // loud 0.5 s event with > 1 s of silence both sides
        Synth.AddTone(x, 14.0, 14.4, 220, 0.002);          // isolated but quiet: not a cough
        Synth.AddTone(x, 16.0, 19.0, 220, 0.1);            // long: a real utterance
        var mono = x.Select(v => (double)v).ToArray();
        var speech = SpeechAnalyzer.Analyze(mono, Sr).Speech;

        var checks = CheckDetector.Find(speech, 20, mono, Sr);

        var c = Assert.Single(checks);
        Assert.InRange(c.Start, 7.9, 8.1);
        Assert.True(c.GapBefore > 1 && c.GapAfter > 1);
        Assert.True(c.Voicing > CheckDetector.VoicedThreshold, $"a pure tone is strongly voiced, got {c.Voicing:0.00}");
    }

    [Fact]
    public void A_noisy_burst_reads_as_unvoiced()
    {
        var x = Synth.Silence(5);
        Synth.AddNoise(x, 2.0, 2.4, 0.2, seed: 11);
        double v = CheckDetector.Voicing(x.Select(a => (double)a).ToArray(), Sr, 2.0, 2.4);
        Assert.True(v < CheckDetector.VoicedThreshold, $"noise should not look pitched, got {v:0.00}");
    }

    // ---- motion ----------------------------------------------------------------------------------------------

    [Fact]
    public void Changed_percent_counts_pixels_that_moved_by_more_than_12_levels()
    {
        var a = new byte[1000];
        var b = new byte[1000];
        for (int i = 0; i < 3; i++) b[i] = 13;             // 3 of 1000 pixels (0.3 %) differ by 13
        for (int i = 3; i < 10; i++) b[i] = 12;            // 12 is not "more than 12"
        Assert.Equal(0.3f, MotionAnalyzer.ChangedPercent(a, b), 4);
    }

    [Fact]
    public async Task Raw_frame_stream_gives_one_value_per_frame_with_the_first_at_zero()
    {
        const int w = 8, h = 4;
        var ms = new MemoryStream();
        for (int f = 0; f < 5; f++) ms.Write(Enumerable.Repeat((byte)(f == 3 ? 200 : 10), w * h).ToArray());
        ms.Write(new byte[7]);                              // a truncated trailing frame is ignored
        ms.Position = 0;

        var m = await MotionAnalyzer.FromRawFramesAsync(ms, w, h);

        Assert.Equal([0f, 0f, 0f, 100f, 100f], m.Percent);
        Assert.True(m.IsMoving(0.3));                       // frame 3 covers 0.3-0.4 s
        Assert.False(m.IsMoving(0.1));
        Assert.True(m.IsMoving(99));                        // beyond the end clamps to the last frame
    }
}
