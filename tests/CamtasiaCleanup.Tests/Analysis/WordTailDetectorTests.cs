using CamtasiaCleanup.Engine.Analysis;

namespace CamtasiaCleanup.Tests.Analysis;

/// <summary>
/// "Six" at the end of a phrase: the vowel stops, a closure of about 100 ms, then about 150 ms of "s" hiss at -47 dB. The reference
/// calls that hiss a noise event (it peaks below -45 dB) and mutes it, and the pause cut after the word began 0.2 s after the word's
/// last speech event, which was the vowel. The end of the word was lost (the user's "this is clip six").
/// </summary>
public class WordTailDetectorTests
{
    private const int Sr = Synth.SampleRate;

    private static (double[] Audio, SpeechAnalyzer.Result Events) Analyse(Action<float[]> add)
    {
        var x = Synth.Silence(8);
        Synth.AddTone(x, 1.0, 2.0, 220, 0.1);          // the word
        Synth.AddTone(x, 6.0, 7.0, 220, 0.1);          // the next one
        add(x);
        var audio = x.Select(v => (double)v).ToArray();
        return (audio, SpeechAnalyzer.Analyze(audio, Sr));
    }

    [Fact]
    public void A_hissy_150_ms_event_just_after_a_word_becomes_the_end_of_the_word()
    {
        var (audio, ev) = Analyse(x => Synth.AddNoise(x, 2.10, 2.25, 0.0075));
        Assert.Contains(ev.Noise, n => n.Start > 2.05 && n.End < 2.3);               // set-up: the reference calls it noise

        var (speech, noise) = WordTailDetector.Attach(audio, Sr, ev.Speech, ev.Noise);

        Assert.Equal(2, speech.Count);
        Assert.InRange(speech[0].End, 2.22, 2.32);                                    // the word now ends with the hiss
        Assert.Equal(1.0, speech[0].Start, 1);
        Assert.DoesNotContain(noise, n => n.Start > 2.05 && n.End < 2.3);
    }

    [Fact]
    public void A_click_is_still_noise()
    {
        var (audio, ev) = Analyse(x => Synth.AddNoise(x, 2.10, 2.13, 0.0075));        // 30 ms

        var (speech, noise) = WordTailDetector.Attach(audio, Sr, ev.Speech, ev.Noise);

        Assert.Equal(ev.Speech[0].End, speech[0].End);
        Assert.NotEmpty(noise);
    }

    [Fact]
    public void A_low_frequency_gulp_is_still_noise()
    {
        var (audio, ev) = Analyse(x => Synth.AddTone(x, 2.10, 2.25, 150, 0.0063, 0.02));

        var (speech, noise) = WordTailDetector.Attach(audio, Sr, ev.Speech, ev.Noise);

        Assert.Equal(ev.Speech[0].End, speech[0].End);
        Assert.Contains(noise, n => n.Start > 2.05 && n.End < 2.3);
    }

    [Fact]
    public void Hiss_a_long_time_after_a_word_is_not_its_ending()
    {
        var (audio, ev) = Analyse(x => Synth.AddNoise(x, 2.40, 2.55, 0.0075));        // 0.4 s after the word

        var (speech, noise) = WordTailDetector.Attach(audio, Sr, ev.Speech, ev.Noise);

        Assert.Equal(ev.Speech[0].End, speech[0].End);
        Assert.Contains(noise, n => n.Start > 2.3);
    }

    // ---- a final "ch" the declicker calls a click ------------------------------------------------------------------

    private static ClickIsland Island(double start, double end) =>
        new(start, end, (end - start) * 1000, -39, 0, 0, (int)(start * Sr), (int)(end * Sr));

    private static List<ClickIsland> Mark(Action<float[]> add, double start, double end)
    {
        var x = Synth.Silence(4);
        Synth.AddTone(x, 1.0, 1.9, 220, 0.1);          // the vowel; its event ends at 2.0 s because the hiss that follows belongs to it
        add(x);
        var speech = new List<SoundEvent> { new(1.0, 2.0, -23) };
        return WordTailDetector.MarkWordEndClicks(x.Select(v => (double)v).ToArray(), Sr, speech, [Island(start, end)]);
    }

    [Fact]
    public void A_long_hissy_island_in_the_last_part_of_a_word_is_flagged_as_the_end_of_the_word_but_stays_in_the_list()
    {
        // the "ch" of "speech": 106 ms of hiss starting 84 ms before the word's event ends
        var marked = Mark(x => Synth.AddNoise(x, 1.916, 2.022, 0.02), 1.916, 2.022);

        var c = Assert.Single(marked);
        Assert.True(c.WordEnd);
        Assert.Equal(1.916, c.Start, 3);                                             // the entry itself is unchanged
    }

    [Fact]
    public void A_short_island_is_still_a_click()
    {
        Assert.False(Assert.Single(Mark(x => Synth.AddNoise(x, 1.95, 1.99, 0.02), 1.95, 1.99)).WordEnd);          // 40 ms
    }

    [Fact]
    public void A_low_frequency_island_at_the_end_of_a_word_is_still_a_click()
    {
        Assert.False(Assert.Single(Mark(x => Synth.AddTone(x, 1.916, 2.022, 150, 0.02, 0.01), 1.916, 2.022)).WordEnd);
    }

    [Fact]
    public void A_hissy_island_far_from_the_end_of_the_word_or_after_it_is_still_a_click()
    {
        Assert.False(Assert.Single(Mark(x => Synth.AddNoise(x, 1.30, 1.40, 0.02), 1.30, 1.40)).WordEnd);          // in the middle of the word
        Assert.False(Assert.Single(Mark(x => Synth.AddNoise(x, 2.10, 2.20, 0.02), 2.10, 2.20)).WordEnd);          // after the word's event
    }

    [Fact]
    public void The_inputs_are_not_changed()
    {
        var (audio, ev) = Analyse(x => Synth.AddNoise(x, 2.10, 2.25, 0.0075));
        double before = ev.Speech[0].End; int noises = ev.Noise.Count;

        WordTailDetector.Attach(audio, Sr, ev.Speech, ev.Noise);

        Assert.Equal(before, ev.Speech[0].End);
        Assert.Equal(noises, ev.Noise.Count);
    }
}
