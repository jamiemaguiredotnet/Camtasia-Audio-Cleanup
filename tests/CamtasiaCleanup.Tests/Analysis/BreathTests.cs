using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Tests.Project;

namespace CamtasiaCleanup.Tests.Analysis;

/// <summary>
/// Inhales: found on purpose, never removed by the click, mute or swallow rules, listed as CHECK rows that stay in unless ticked.
/// Asked for after an inhale sat in a recording and was chopped into six "lip smack" pieces.
/// </summary>
public class BreathTests
{
    private const int Sr = Synth.SampleRate;
    private static readonly SoundEvent[] Words = [new(0.5, 1.0, -20), new(3.0, 3.5, -20)];

    private static List<ClickIsland> Detect(float[] x) =>
        BreathDetector.Detect(x.Select(v => (double)v).ToArray(), Sr, Words);

    [Fact]
    public void A_steady_quiet_noise_just_before_a_word_is_a_breath()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 2.6, 2.9, 0.003);                 // 300 ms, about -50 dB, ends 100 ms before the word at 3.0 s
        var breath = Assert.Single(Detect(x));
        Assert.InRange(breath.Start, 2.55, 2.65);
        Assert.InRange(breath.End, 2.85, 3.0);
        Assert.InRange(breath.PeakDb, -72, -40);
        Assert.Equal(breath.SampleStart / (double)Sr, breath.Start, 2);
        Assert.InRange(breath.GapAfterMs, 0, 250);
    }

    [Fact]
    public void A_pitched_looking_faint_sound_is_still_a_breath_because_pitch_is_not_tested()
    {
        // A faint 120 Hz hum scores high on a voicing test, as the real inhale did (0.7); it must not be rejected for that.
        var x = Synth.Silence(4); Synth.AddTone(x, 2.6, 2.9, 120, 0.003, edgeSeconds: 0.01);
        Assert.Single(Detect(x));
    }

    [Fact]
    public void A_quiet_noise_in_the_middle_of_a_long_gap_is_not_a_breath()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 1.8, 2.1, 0.003);                 // 0.9 s before the next word
        Assert.Empty(Detect(x));
    }

    [Fact]
    public void A_sound_shorter_than_200ms_is_not_a_breath()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 2.75, 2.9, 0.003);                // 150 ms: a lip smack or a tongue click
        Assert.Empty(Detect(x));
    }

    [Fact]
    public void A_sound_longer_than_1_2s_is_not_a_breath()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 1.2, 2.9, 0.003);
        Assert.Empty(Detect(x));
    }

    [Fact]
    public void A_loud_sound_is_left_to_the_cough_rule_not_called_a_breath()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 2.6, 2.9, 0.2);                   // about -17 dB
        Assert.Empty(Detect(x));
    }

    [Fact]
    public void Room_tone_below_the_floor_is_not_a_breath()
    {
        var x = Synth.Silence(4); Synth.AddNoise(x, 2.6, 2.9, 0.0001);                // about -80 dB
        Assert.Empty(Detect(x));
    }

    // ---- planning ----------------------------------------------------------------------------------------------

    /// <summary>Pause shortening off, so the breath is not in a stretch the plan cuts out (a breath inside a cut pause goes with it and is not listed).</summary>
    private static readonly PlanSettings NoPauseCuts = PlanSettings.Default with { PauseThreshold = 100, TrimStartEnd = false };

    private static (ClipModel Clip, AudioAnalysis Audio, ClickIsland Breath) PlanInputs()
    {
        var project = CamtasiaProject.Parse(ProjectTests.LoneUnified(timelineStart: 0, length: 300, firstSourceFrame: 0, wholeRecording: 700));
        var breath = new ClickIsland(2.0, 2.3, 300, -55, 400, 700, (int)(2.0 * Sr), (int)(2.3 * Sr));
        var audio = new AudioAnalysis
        {
            SampleRate = Sr, Length = 10,
            Speech = [new(0.5, 1.0, -20), new(3.0, 3.5, -20), new(6.0, 7.0, -20)],
            Breaths = [breath],
            // what the click rules used to find inside it, and silence
            Clicks = [new ClickIsland(2.05, 2.07, 20, -58, 50, 200, (int)(2.05 * Sr), (int)(2.07 * Sr))],
            Mutes = [new NoiseMute(2.1, 2.15, -60, 63, 64)],
        };
        return (project.GetClip(), audio, breath);
    }

    [Fact]
    public void A_breath_is_a_CHECK_row_that_is_kept_and_the_click_rules_leave_it_alone()
    {
        var (clip, audio, breath) = PlanInputs();
        var plan = EditPlanner.Plan(clip, audio, null, NoPauseCuts);

        var row = Assert.Single(plan.Actions, a => a.Key == EditPlanner.BreathKey(breath));
        Assert.Equal(ActionKind.Check, row.Kind);
        Assert.False(row.Included);
        Assert.Contains("inhale", row.Reason);
        Assert.DoesNotContain(plan.Actions, a => a.Kind == ActionKind.Click && a.Start >= 2.0 && a.End <= 2.3);   // no lip-smack row inside it
        Assert.Empty(plan.ActiveClicks);
        Assert.Empty(plan.ActiveMutes);
        Assert.Equal(1, plan.ChecksToReview);
    }

    [Fact]
    public void Ticking_a_breath_silences_it()
    {
        var (clip, audio, breath) = PlanInputs();
        var overrides = new PlanOverrides(); overrides.Set(EditPlanner.BreathKey(breath), true);
        var plan = EditPlanner.Plan(clip, audio, null, NoPauseCuts, overrides);

        Assert.True(plan.Actions.Single(a => a.Key == EditPlanner.BreathKey(breath)).Included);
        Assert.Same(breath, Assert.Single(plan.ActiveClicks));
    }

    [Fact]
    public void Breaths_are_not_listed_when_CHECK_flags_are_off_but_are_still_never_removed()
    {
        var (clip, audio, breath) = PlanInputs();
        var plan = EditPlanner.Plan(clip, audio, null, NoPauseCuts with { FlagChecks = false });

        Assert.DoesNotContain(plan.Actions, a => a.Key == EditPlanner.BreathKey(breath));
        Assert.Empty(plan.ActiveClicks);
        Assert.Empty(plan.ActiveMutes);
    }
}
