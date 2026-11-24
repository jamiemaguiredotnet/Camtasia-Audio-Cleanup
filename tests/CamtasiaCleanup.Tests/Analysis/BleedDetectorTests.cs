using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Rendering;

namespace CamtasiaCleanup.Tests.Analysis;

/// <summary>
/// A file played through the speakers while recording ends up on the system stream (clean) and, quieter and about half a second
/// off, on the microphone stream, so it is heard twice. The user's clip 8 of the 10-clip project: the narration is 16-17 dB below the file
/// and 0.5 s early on the timeline, and the two loudness envelopes correlate at 0.76-0.87.
/// </summary>
public class BleedDetectorTests
{
    private const int Sr = Synth.SampleRate;

    /// <summary>A "played file": tone bursts with a gap, so its loudness varies like speech or music does.</summary>
    private static void AddPlayed(float[] x, double amp, double shiftSeconds = 0)
    {
        for (double t = 2.0; t < 14.0; t += 1.0)
            Synth.AddTone(x, t + shiftSeconds, t + 0.7 + shiftSeconds, 300 + 40 * ((int)t % 5), amp * (0.4 + 0.6 * ((int)t % 3) / 2.0), 0.05);
    }

    private static HeardAudio Heard(float[] system, float[] narration)
    {
        var sys = Synth.Mono(system); var nar = Synth.Mono(narration);
        var mix = new float[system.Length];
        for (int i = 0; i < mix.Length; i++) mix[i] = system[i] + narration[i];
        return new HeardAudio(Synth.Mono(mix), [0, mix.Length], 0, [new HeardStem(HeardStem.SystemName, sys), new HeardStem(HeardStem.NarrationName, nar)]);
    }

    [Fact]
    public void A_quieter_copy_half_a_second_early_in_the_narration_is_found_where_the_copy_is()
    {
        var system = Synth.Silence(16); AddPlayed(system, 0.2);                    // about -17 dB
        var mic = Synth.Silence(16); AddPlayed(mic, 0.02, -0.5);                   // 20 dB lower, 0.5 s earlier

        var spans = BleedDetector.Find(Heard(system, mic));

        Assert.NotEmpty(spans);
        Assert.All(spans, s => Assert.InRange(s.LagMs, -560, -440));
        Assert.All(spans, s => Assert.True(s.Correlation > 0.5));
        Assert.True(spans.Min(s => s.Start) < 2.0, "the copy starts before the played file does");
        Assert.InRange(spans.Min(s => s.Start), 1.3, 1.7);                          // 2.0 s - 0.5 s
        Assert.InRange(spans.Max(s => s.End), 13.0, 13.9);
    }

    [Fact]
    public void Narration_that_is_as_loud_as_the_played_file_is_speech_and_is_left_alone()
    {
        var system = Synth.Silence(16); AddPlayed(system, 0.2);
        var mic = Synth.Silence(16); AddPlayed(mic, 0.18, -0.5);                   // only 1 dB lower: the narrator talking over it

        Assert.Empty(BleedDetector.Find(Heard(system, mic)));
    }

    [Fact]
    public void Narration_that_does_not_follow_the_played_file_is_not_a_copy_of_it()
    {
        var system = Synth.Silence(16); AddPlayed(system, 0.2);
        var mic = Synth.Silence(16);
        Synth.AddNoise(mic, 0, 16, 0.004);                                         // steady room noise, 34 dB below
        Synth.AddTone(mic, 4.3, 4.45, 200, 0.01); Synth.AddTone(mic, 9.1, 9.2, 200, 0.01);

        Assert.Empty(BleedDetector.Find(Heard(system, mic)));
    }

    [Fact]
    public void A_clip_with_no_played_file_or_no_second_stream_has_none()
    {
        var silentSystem = Synth.Silence(16);
        var mic = Synth.Silence(16); AddPlayed(mic, 0.1);
        Assert.Empty(BleedDetector.Find(Heard(silentSystem, mic)));

        var single = new HeardAudio(Synth.Mono(mic), [0, mic.Length], 0);
        Assert.Empty(BleedDetector.Find(single));
    }
}
