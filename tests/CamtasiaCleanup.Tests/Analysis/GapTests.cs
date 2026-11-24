using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Tests.Project;

namespace CamtasiaCleanup.Tests.Analysis;

/// <summary>
/// "Silence long gaps between words": learned from the user's manual edits of a slide-deck clip (every gap of 0.7 s or more that the
/// tool left in was muted). Opt-in, because an IDE recording's long gaps hold typing and clicking, so a gap is only silenced
/// if its middle is really quiet.
/// </summary>
public class GapTests
{
    private const int Sr = Synth.SampleRate;
    private static readonly SoundEvent[] Words = [new(0.5, 1.0, -20), new(2.5, 3.0, -20)];

    private static List<QuietGap> Find(float[] x, SoundEvent[]? words = null) =>
        GapDetector.Find(x.Select(v => (double)v).ToArray(), Sr, words ?? Words);

    [Fact]
    public void A_long_gap_with_only_room_tone_is_recorded_as_quiet()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 1.0, 2.5, 0.0005);                // about -70 dB
        var gap = Assert.Single(Find(x));
        Assert.Equal(1.0, gap.Start, 3);
        Assert.Equal(2.5, gap.End, 3);
        Assert.True(gap.PeakDb <= DetectionRules.GapMaxPeakDb, $"{gap.PeakDb}");
    }

    [Fact]
    public void Typing_in_the_middle_of_a_gap_makes_it_not_quiet()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 1.0, 2.5, 0.0005); Synth.AddNoise(x, 1.6, 1.62, 0.02);   // a keystroke, about -39 dB
        var gap = Assert.Single(Find(x));
        Assert.True(gap.PeakDb > DetectionRules.GapMaxPeakDb, $"{gap.PeakDb}");
    }

    [Fact]
    public void The_tail_of_the_previous_word_does_not_count_against_the_gap()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 1.0, 1.05, 0.02); Synth.AddNoise(x, 1.05, 2.5, 0.0005);   // loud right after the word, quiet after
        Assert.True(Assert.Single(Find(x)).PeakDb <= DetectionRules.GapMaxPeakDb);
    }

    [Fact]
    public void A_gap_shorter_than_0_7s_is_not_recorded()
    {
        var x = Synth.Silence(4);
        Assert.Empty(Find(x, [new(0.5, 1.0, -20), new(1.5, 2.0, -20)]));
    }

    // ---- planning ----------------------------------------------------------------------------------------------

    private static readonly PlanSettings NoPauseCuts = PlanSettings.Default with { PauseThreshold = 100, TrimStartEnd = false, SilenceGaps = true };

    private static (ClipModel Clip, AudioAnalysis Audio, QuietGap Quiet, QuietGap Loud, ClickIsland Breath) Inputs()
    {
        var project = CamtasiaProject.Parse(ProjectTests.LoneUnified(timelineStart: 0, length: 300, firstSourceFrame: 0, wholeRecording: 700));
        var quiet = new QuietGap(1.0, 3.0, -70);
        var loud = new QuietGap(3.5, 6.0, -50);                                      // typing in it: left alone
        var breath = new ClickIsland(1.5, 1.8, 300, -60, 500, 1200, (int)(1.5 * Sr), (int)(1.8 * Sr));
        var audio = new AudioAnalysis
        {
            SampleRate = Sr, Length = 10,
            Speech = [new(0.5, 1.0, -20), new(3.0, 3.5, -20), new(6.0, 7.0, -20)],
            Gaps = [quiet, loud], Breaths = [breath],
        };
        return (project.GetClip(), audio, quiet, loud, breath);
    }

    [Fact]
    public void It_does_nothing_unless_the_setting_is_on()
    {
        var (clip, audio, quiet, _, _) = Inputs();
        var plan = EditPlanner.Plan(clip, audio, null, NoPauseCuts with { SilenceGaps = false });
        Assert.DoesNotContain(plan.Actions, a => a.Key == EditPlanner.GapKey(quiet));
        Assert.Empty(plan.ActiveClicks);
    }

    [Fact]
    public void A_quiet_long_gap_is_a_row_that_is_on_and_silences_it_around_a_breath()
    {
        var (clip, audio, quiet, _, breath) = Inputs();
        var plan = EditPlanner.Plan(clip, audio, null, NoPauseCuts);

        var row = Assert.Single(plan.Actions, a => a.Key == EditPlanner.GapKey(quiet));
        Assert.Equal(ActionKind.Click, row.Kind);
        Assert.True(row.Included);
        // two pieces, one each side of the breath, 50 ms after the word and 20 ms before the next, and the breath itself untouched
        Assert.Equal(2, plan.ActiveClicks.Count);
        var a = plan.ActiveClicks[0]; var b = plan.ActiveClicks[1];
        Assert.Equal(1.05, a.Start, 3);
        Assert.Equal(breath.Start - DetectionRules.BreathSlopSeconds, a.End, 3);
        Assert.Equal(breath.End + DetectionRules.BreathSlopSeconds, b.Start, 3);
        Assert.Equal(2.98, b.End, 3);
        Assert.Equal((int)Math.Round(1.05 * Sr), a.SampleStart);
    }

    [Fact]
    public void A_gap_that_is_not_quiet_is_left_alone()
    {
        var (clip, audio, _, loud, _) = Inputs();
        var plan = EditPlanner.Plan(clip, audio, null, NoPauseCuts);
        Assert.DoesNotContain(plan.Actions, a => a.Key == EditPlanner.GapKey(loud));
        Assert.DoesNotContain(plan.ActiveClicks, c => c.Start >= 3.5);
    }

    [Fact]
    public void Unticking_the_row_keeps_the_gap_as_it_was()
    {
        var (clip, audio, quiet, _, _) = Inputs();
        var overrides = new PlanOverrides(); overrides.Set(EditPlanner.GapKey(quiet), false);
        var plan = EditPlanner.Plan(clip, audio, null, NoPauseCuts, overrides);
        Assert.False(plan.Actions.Single(a => a.Key == EditPlanner.GapKey(quiet)).Included);
        Assert.Empty(plan.ActiveClicks);
    }

    [Fact]
    public void A_pause_that_was_shortened_is_no_longer_a_long_gap()
    {
        // default pause rule: the 2 s pause is cut down to about 0.4 s, so less than 0.7 s of it is kept and there is nothing to silence
        var (clip, audio, quiet, _, _) = Inputs();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default with { TrimStartEnd = false, SilenceGaps = true });
        Assert.DoesNotContain(plan.Actions, a => a.Key == EditPlanner.GapKey(quiet));
    }
}
