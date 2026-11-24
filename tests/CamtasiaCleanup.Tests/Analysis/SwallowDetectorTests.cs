using CamtasiaCleanup.Engine.Analysis;

namespace CamtasiaCleanup.Tests.Analysis;

public class SwallowDetectorTests
{
    private const int Sr = Synth.SampleRate;

    private static (double[] Audio, List<SoundEvent> Speech) Prepare(float[] x)
    {
        var d = x.Select(v => (double)v).ToArray();
        return (d, SpeechAnalyzer.Analyze(d, Sr).Speech);
    }

    private static float[] TwoWordsWith(Action<float[]> add)
    {
        var x = Synth.Silence(8);
        Synth.AddTone(x, 1.0, 2.0, 220, 0.1);          // word
        Synth.AddTone(x, 6.0, 7.0, 220, 0.1);          // word
        add(x);
        return x;
    }

    [Fact]
    public void A_quiet_250ms_swallow_between_words_is_found_where_it_is()
    {
        var (audio, speech) = Prepare(TwoWordsWith(x => Synth.AddTone(x, 3.0, 3.25, 150, 0.002, 0.04)));   // about -57 dB
        var found = SwallowDetector.Detect(audio, Sr, speech);

        var s = Assert.Single(found);
        Assert.InRange(s.Start, 2.95, 3.05);
        Assert.InRange(s.End, 3.22, 3.35);
        Assert.InRange(s.PeakDb, -62, -52);
        Assert.True(s.SampleStart < 3.0 * Sr + Sr / 20 && s.SampleEnd > 3.25 * Sr - Sr / 20);
    }

    [Fact]
    public void Real_speech_is_never_reported()
    {
        var (audio, speech) = Prepare(TwoWordsWith(_ => { }));
        Assert.Empty(SwallowDetector.Detect(audio, Sr, speech));
    }

    [Fact]
    public void A_bump_right_beside_a_word_is_left_alone_because_it_may_be_the_words_own_tail()
    {
        // Entirely inside the margin after the first word: nothing is reported.
        var (audio, speech) = Prepare(TwoWordsWith(x => Synth.AddTone(x, 2.02, 2.07, 150, 0.002, 0.01)));
        Assert.Empty(SwallowDetector.Detect(audio, Sr, speech));

        // Starting inside the margin and running on: only the part beyond the margin is reported.
        var (audio2, speech2) = Prepare(TwoWordsWith(x => Synth.AddTone(x, 2.03, 2.35, 150, 0.002, 0.04)));
        var found = Assert.Single(SwallowDetector.Detect(audio2, Sr, speech2));
        double wordEnd = speech2[0].End;
        Assert.True(found.SampleStart >= (wordEnd + DetectionRules.FrameWindowSeconds + DetectionRules.SwallowGuardSeconds) * Sr - 1,
            $"removal starts at {found.SampleStart / (double)Sr:0.000}s, too close to the word ending at {wordEnd:0.000}s");
    }

    [Fact]
    public void Too_short_too_long_or_too_quiet_bumps_are_left_alone()
    {
        var x = TwoWordsWith(b =>
        {
            Synth.AddTone(b, 2.5, 2.53, 150, 0.002, 0.005);      // 30 ms: the declicker's business
            Synth.AddTone(b, 2.2, 5.8, 150, 0.002, 0.1);         // 3.6 s: a room change, not a mouth noise
            Synth.AddTone(b, 5.9, 5.95, 150, 0.00001, 0.01);     // about -100 dB: below the floor
        });
        var (audio, speech) = Prepare(x);
        Assert.Empty(SwallowDetector.Detect(audio, Sr, speech));
    }

    [Fact]
    public void Steady_room_tone_is_not_a_swallow()
    {
        var x = TwoWordsWith(b => Synth.AddNoise(b, 0, 8, 0.0002));            // hiss at about -80 dB
        var (audio, speech) = Prepare(x);
        Assert.Empty(SwallowDetector.Detect(audio, Sr, speech));
    }

    [Fact]
    public void A_swallow_stands_out_from_room_tone_and_removing_it_leaves_nothing_behind()
    {
        var x = TwoWordsWith(b =>
        {
            Synth.AddNoise(b, 0, 8, 0.0002);
            Synth.AddTone(b, 3.0, 3.3, 150, 0.003, 0.05);
        });
        var (audio, speech) = Prepare(x);
        var found = SwallowDetector.Detect(audio, Sr, speech);
        Assert.Single(found);

        // Silence it the way the export does, then look again.
        var buffer = Synth.Mono(x);
        ClickDetector.Apply(buffer, found);
        var again = SwallowDetector.Detect(buffer.Channels[0].Select(v => (double)v).ToArray(), Sr, speech);
        Assert.Empty(again);
    }

    // ---- swallows stuck to a word ------------------------------------------------------------------------------

    [Fact]
    public void A_low_frequency_bump_after_a_short_dip_at_the_end_of_a_word_is_found_and_the_word_is_not_touched()
    {
        // The word ends at 2.0 s; 40 ms of silence; then a 100 ms gulp at about -47 dB. The 60 ms merge rule makes it
        // part of the word, so the gap rule cannot see it.
        var x = TwoWordsWith(b => Synth.AddTone(b, 2.04, 2.14, 150, 0.006, 0.02));
        var (audio, speech) = Prepare(x);
        Assert.Equal(2, speech.Count);
        Assert.True(speech[0].End > 2.1, "test set-up: the bump should have merged into the word");
        Assert.Empty(SwallowDetector.Detect(audio, Sr, speech));

        var edge = Assert.Single(SwallowDetector.DetectAtWordEdges(audio, Sr, speech));
        Assert.True(edge.AtEnd);
        Assert.InRange(edge.Island.Start, 1.99, 2.06);          // starts in the dip, not inside the word
        Assert.True(edge.Island.End > 2.12);
        Assert.InRange(edge.Island.BelowWordDb!.Value, 15, 30);
        Assert.True(edge.HighMinusLowDb < -10);
    }

    [Fact]
    public void A_head_bump_before_a_word_is_found_too()
    {
        var x = TwoWordsWith(b => Synth.AddTone(b, 5.86, 5.96, 150, 0.006, 0.02));
        var (audio, speech) = Prepare(x);
        Assert.Equal(2, speech.Count);

        var edge = Assert.Single(SwallowDetector.DetectAtWordEdges(audio, Sr, speech));
        Assert.False(edge.AtEnd);
        Assert.True(edge.Island.End < 6.0, "must stop before the word begins");
    }

    [Fact]
    public void A_high_frequency_burst_that_belongs_to_the_words_own_event_is_the_end_of_the_word_and_is_left_alone()
    {
        // The "ks" of "six": the vowel stops, a 40 ms closure, then 100 ms of hiss about 20 dB down. It is one speech event with
        // the word (the dip is shorter than the 60 ms merge rule), and cutting it clips the end of the word (found on the user's
        // "clip six"). Only a gulp (low-frequency) is removed from inside a word's event.
        var x = TwoWordsWith(b => Synth.AddNoise(b, 2.04, 2.14, 0.012));
        var (audio, speech) = Prepare(x);
        Assert.True(speech[0].End > 2.1, "test set-up: the hiss should have merged into the word");

        Assert.Empty(SwallowDetector.DetectAtWordEdges(audio, Sr, speech));
    }

    [Fact]
    public void A_high_frequency_blip_after_the_words_event_is_a_possible_smack_flagged_for_review()
    {
        // A separate 30 ms blip that starts after the word's event has ended (a lip smack, as on the sample clip at 12.85 s).
        var x = TwoWordsWith(b => Synth.AddNoise(b, 2.035, 2.065, 0.012));
        var speech = new List<SoundEvent> { new(1.0, 2.0, -23), new(6.0, 7.0, -23) };

        var edge = Assert.Single(SwallowDetector.DetectAtWordEdges(x.Select(v => (double)v).ToArray(), Sr, speech));
        Assert.True(edge.AtEnd);
        Assert.True(edge.Island.Review);
        Assert.True(edge.HighMinusLowDb > -10);
        Assert.True(edge.Island.Start * Sr >= 2.0 * Sr, "it must not reach back into the word");
    }

    [Fact]
    public void A_high_frequency_blip_at_the_very_edge_of_the_words_event_is_still_a_possible_smack()
    {
        // The confirmed smack on the sample clip begins 9 ms before its word's event ends (the event's end is only as exact as
        // an analysis frame), against 46 ms for the "ks" of "six". Here the blip's dip is about 10 ms inside the event.
        var x = TwoWordsWith(b => Synth.AddNoise(b, 2.035, 2.065, 0.012));
        var speech = new List<SoundEvent> { new(1.0, 2.03, -23), new(6.0, 7.0, -23) };

        var edge = Assert.Single(SwallowDetector.DetectAtWordEdges(x.Select(v => (double)v).ToArray(), Sr, speech));
        Assert.True(edge.Island.Review);
    }

    [Fact]
    public void A_high_frequency_burst_at_the_start_of_a_word_is_still_flagged_for_review()
    {
        var x = TwoWordsWith(b => Synth.AddNoise(b, 5.86, 5.96, 0.012));
        var (audio, speech) = Prepare(x);
        var edge = Assert.Single(SwallowDetector.DetectAtWordEdges(audio, Sr, speech));
        Assert.False(edge.AtEnd);
        Assert.True(edge.Island.Review);
    }

    [Fact]
    public void A_word_that_simply_decays_has_no_dip_and_so_no_swallow()
    {
        var x = Synth.Silence(8);
        Synth.AddTone(x, 1.0, 2.0, 220, 0.1);
        Synth.AddTone(x, 2.0, 2.2, 220, 0.006, 0.01);                          // quiet continuation, no gap
        Synth.AddTone(x, 6.0, 7.0, 220, 0.1);
        var (audio, speech) = Prepare(x);
        Assert.Empty(SwallowDetector.DetectAtWordEdges(audio, Sr, speech));
    }

    [Fact]
    public void A_bump_nearly_as_loud_as_the_word_is_reported_only_with_a_small_drop_so_the_setting_can_exclude_it()
    {
        var x = TwoWordsWith(b => Synth.AddTone(b, 2.04, 2.14, 150, 0.03, 0.02));    // about -30 dB against a -23 dB word: only ~7 dB down
        var (audio, speech) = Prepare(x);
        Assert.Empty(SwallowDetector.DetectAtWordEdges(audio, Sr, speech));            // closer than 10 dB: never a candidate

        var mid = TwoWordsWith(b => Synth.AddTone(b, 2.04, 2.14, 150, 0.012, 0.02));  // about 15-18 dB down
        var (a2, s2) = Prepare(mid);
        var edge = Assert.Single(SwallowDetector.DetectAtWordEdges(a2, Sr, s2));
        Assert.InRange(edge.Island.BelowWordDb!.Value, 10, 20);                        // the default (18 dB) would skip it; a sensitive setting would not
    }

    [Fact]
    public void Two_swallows_are_two_findings_and_a_dip_inside_one_does_not_split_it()
    {
        var (audio, speech) = Prepare(TwoWordsWith(x =>
        {
            Synth.AddTone(x, 3.0, 3.12, 150, 0.002, 0.02);
            Synth.AddTone(x, 3.14, 3.30, 150, 0.002, 0.02);      // 20 ms dip: still one bump
            Synth.AddTone(x, 4.5, 4.75, 150, 0.002, 0.04);
        }));
        Assert.Equal(2, SwallowDetector.Detect(audio, Sr, speech).Count);
    }
}
