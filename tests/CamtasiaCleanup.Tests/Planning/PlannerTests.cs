using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Tests.Project;

namespace CamtasiaCleanup.Tests.Planning;

public class PlannerTests
{
    // A 20 s single-segment clip (600 frames) with four "words": 1-2, 5-6, 6.2-7, 12-13.
    private static (ClipModel clip, AudioAnalysis audio) Scenario(Action<AudioAnalysis>? tweak = null)
    {
        var clip = CamtasiaProject.Parse(SyntheticProject.Stitched([(0, 600, 0)], 0, 600)).GetClip();
        var audio = new AudioAnalysis
        {
            SampleRate = 44100,
            Length = 20,
            Speech =
            [
                new(1.0, 2.0, -20), new(5.0, 6.0, -20), new(6.2, 7.0, -20), new(12.0, 13.0, -20),
            ],
        };
        tweak?.Invoke(audio);
        return (clip, audio);
    }

    // ---- the basic arithmetic --------------------------------------------------------------------------------

    [Fact]
    public void Long_pauses_are_shortened_to_keep_before_and_after_and_short_ones_left_alone()
    {
        var (clip, audio) = Scenario();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);

        var cuts = plan.Actions.Where(a => a.Kind == ActionKind.Cut).ToList();
        Assert.Equal(2, cuts.Count);                            // 6.0 -> 6.2 is only 0.2 s: untouched
        Assert.Equal(2.2, cuts[0].Start, 6);
        Assert.Equal(4.8, cuts[0].End, 6);
        Assert.Equal(7.2, cuts[1].Start, 6);
        Assert.Equal(11.8, cuts[1].End, 6);
        Assert.Equal(2, plan.PausesShortened);
    }

    [Fact]
    public void Kept_ranges_are_whole_frames_with_head_and_tail_kept_as_trims()
    {
        var (clip, audio) = Scenario();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);

        // keep = (0.8, 2.2) (4.8, 7.2) (11.8, 13.5), then the tail trim extends the last range to the end of the media.
        Assert.Equal([(0, 66, 0), (144, 216, 66), (354, 600, 138)], plan.Kept.Select(k => (k.OldStart, k.OldEnd, k.NewStart)).ToArray());
        Assert.Equal(24, plan.NewMediaStart);                   // 0.8 s of head trim, still inside the stitched media
        Assert.Equal(165, plan.NewMediaDuration);               // frames 24..66, 144..216, 354..405
        Assert.Equal(384, plan.NewTotalFrames);
        Assert.Equal(20.0, plan.OriginalSeconds, 6);
        Assert.Equal(5.5, plan.CleanedSeconds, 6);
    }

    [Fact]
    public void Trim_actions_describe_the_head_and_tail()
    {
        var (clip, audio) = Scenario();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var trims = plan.Actions.Where(a => a.Kind == ActionKind.Trim).ToList();
        Assert.Equal(2, trims.Count);
        Assert.Equal((0.0, 0.8), (trims[0].Start, Math.Round(trims[0].End, 6)));
        Assert.Equal((13.5, 20.0), (trims[1].Start, trims[1].End));
    }

    [Fact]
    public void Turning_off_trimming_keeps_the_whole_head_and_tail_in_the_window()
    {
        var (clip, audio) = Scenario();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default with { TrimStartEnd = false });
        Assert.Equal(0, plan.NewMediaStart);
        Assert.DoesNotContain(plan.Actions, a => a.Kind == ActionKind.Trim);
        // keep = (0, 2.2) (4.8, 7.2) (11.8, 20): 66 + 72 + 246 frames
        Assert.Equal(384, plan.NewMediaDuration);
    }

    [Fact]
    public void Pause_threshold_and_keep_settings_change_the_cuts()
    {
        var (clip, audio) = Scenario();
        var wide = EditPlanner.Plan(clip, audio, null, PlanSettings.Default with { PauseThreshold = 0.1, KeepAfter = 0.1, KeepBefore = 0.1 });
        var cuts = wide.Actions.Where(a => a.Kind == ActionKind.Cut).ToList();
        // The 0.2 s gap (6.0 -> 6.2) now counts as a pause, but 0.1 s kept each side leaves no hole, so it is not cut.
        Assert.Equal(2, cuts.Count);
        Assert.Equal(2.1, cuts[0].Start, 6);
        Assert.Equal(4.9, cuts[0].End, 6);
        Assert.Equal(7.1, cuts[1].Start, 6);
        Assert.Equal(11.9, cuts[1].End, 6);
    }

    [Fact]
    public void A_pause_the_size_of_the_threshold_is_not_cut()
    {
        var (clip, audio) = Scenario();
        audio.Speech[1] = new(2.8, 6.0, -20);                  // gap 2.0 -> 2.8 = exactly 0.8
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        Assert.DoesNotContain(plan.Actions, a => a.Kind == ActionKind.Cut && a.Start < 3);
    }

    [Fact]
    public void No_speech_is_a_clear_error()
    {
        var (clip, audio) = Scenario(a => a.Speech.Clear());
        Assert.Throws<NoSpeechException>(() => EditPlanner.Plan(clip, audio, null, PlanSettings.Default));
    }

    // ---- screen motion ---------------------------------------------------------------------------------------

    [Fact]
    public void Screen_changes_inside_a_pause_are_never_cut()
    {
        var (clip, audio) = Scenario();
        var motion = new MotionAnalysis { Percent = new float[200] };
        for (int i = 30; i <= 34; i++) motion.Percent[i] = 5f;       // something moves on screen 3.0 - 3.5 s

        var plan = EditPlanner.Plan(clip, audio, motion, PlanSettings.Default);
        var cuts = plan.Actions.Where(a => a.Kind == ActionKind.Cut && a.Start < 5).OrderBy(a => a.Start).ToList();

        Assert.Equal(2, cuts.Count);                            // the pause is cut before AND after the change
        Assert.InRange(cuts[0].End, 2.7, 3.0);                  // 0.2 s lead-in before the movement
        Assert.InRange(cuts[1].Start, 3.9, 4.2);                // 0.5 s kept after it
        Assert.Contains("screen change kept", cuts[0].Reason);
        // And nothing moving was removed:
        Assert.DoesNotContain(cuts, c => c.Start < 3.4 && c.End > 3.1);
    }

    [Fact]
    public void Turning_off_screen_protection_cuts_straight_through()
    {
        var (clip, audio) = Scenario();
        var motion = new MotionAnalysis { Percent = Enumerable.Repeat(5f, 200).ToArray() };
        var plan = EditPlanner.Plan(clip, audio, motion, PlanSettings.Default with { ProtectScreenChanges = false });
        Assert.Equal(2, plan.Actions.Count(a => a.Kind == ActionKind.Cut));
    }

    // ---- user overrides --------------------------------------------------------------------------------------

    [Fact]
    public void Unticking_a_cut_keeps_that_pause_and_updates_the_summary()
    {
        var (clip, audio) = Scenario();
        var full = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var key = full.Actions.First(a => a.Kind == ActionKind.Cut).Key;

        var overrides = new PlanOverrides();
        overrides.Set(key, false);
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default, overrides);

        Assert.Equal(1, plan.PausesShortened);
        Assert.False(plan.Actions.First(a => a.Key == key).Included);
        Assert.Equal(full.NewMediaDuration + (int)Math.Round((4.8 - 2.2) * 30), plan.NewMediaDuration);
    }

    [Fact]
    public void Check_items_default_to_kept_and_removing_one_turns_it_into_a_cut()
    {
        var (clip, audio) = Scenario(a => a.Checks.Add(new CheckCandidate(5.0, 6.0, -20, 3.0, 0.2, 0.9)));
        var kept = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var check = kept.Actions.Single(a => a.Kind == ActionKind.Check);
        Assert.False(check.Included);
        Assert.Equal(1, kept.ChecksToReview);
        Assert.Contains("voiced", check.Reason);

        var overrides = new PlanOverrides();
        overrides.Set(check.Key, true);
        var removed = EditPlanner.Plan(clip, audio, null, PlanSettings.Default, overrides);
        Assert.True(removed.NewMediaDuration < kept.NewMediaDuration, "the flagged event should now be cut out");
        Assert.Equal(0, removed.ChecksToReview);
    }

    [Fact]
    public void Turning_off_check_flagging_hides_the_checks()
    {
        var (clip, audio) = Scenario(a => a.Checks.Add(new CheckCandidate(5.0, 6.0, -20, 3.0, 0.2, 0.9)));
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default with { FlagChecks = false });
        Assert.DoesNotContain(plan.Actions, a => a.Kind == ActionKind.Check);
    }

    // ---- clicks and mutes ------------------------------------------------------------------------------------

    [Fact]
    public void Mutes_inside_a_removed_pause_are_not_reported_but_ones_in_kept_audio_are()
    {
        var (clip, audio) = Scenario(a =>
        {
            a.Mutes.Add(new NoiseMute(3.0, 3.05, -50, 90, 93));         // inside the 2.2-4.8 cut
            a.Mutes.Add(new NoiseMute(4.85, 4.9, -50, 145, 148));       // in the 0.2 s lead-in we keep
        });
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var clicks = plan.Actions.Where(a => a.Kind == ActionKind.Click).ToList();

        Assert.Single(clicks);
        Assert.Equal(4.85, clicks[0].Start);
        Assert.Equal(0.0, plan.Volume[146]);
        Assert.Equal(1.0, plan.Volume[91]);                     // the muted-but-cut event was not applied
        Assert.Single(plan.ActiveMutes);
    }

    [Fact]
    public void Turning_off_click_removal_removes_mutes_and_clicks_entirely()
    {
        var (clip, audio) = Scenario(a =>
        {
            a.Mutes.Add(new NoiseMute(4.85, 4.9, -50, 145, 148));
            a.Clicks.Add(new ClickIsland(5.5, 5.52, 10, -50, 100, 100, 100, 200));
        });
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default with { RemoveClicks = false });
        Assert.DoesNotContain(plan.Actions, a => a.Kind == ActionKind.Click);
        Assert.Empty(plan.ActiveMutes);
        Assert.Empty(plan.ActiveClicks);
    }

    // ---- time map --------------------------------------------------------------------------------------------

    [Fact]
    public void Time_map_converts_both_ways_and_snaps_cut_moments_to_what_follows()
    {
        var (clip, audio) = Scenario();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var map = plan.TimeMap;

        Assert.Equal(0.0, map.OriginalToCleaned(0.8), 6);                       // first kept moment
        Assert.Equal(1.0, map.OriginalToCleaned(1.8), 6);
        Assert.Equal(2.2 - 0.8, map.OriginalToCleaned(2.2), 6);                 // start of the first cut
        Assert.Equal(2.2 - 0.8, map.OriginalToCleaned(3.0), 6);                 // inside the cut: lands at what follows
        Assert.Equal(2.2 - 0.8, map.OriginalToCleaned(4.8), 6);                 // end of the cut
        foreach (double t in new[] { 0.9, 1.5, 5.3, 6.9, 12.0, 13.2 })
            Assert.Equal(t, map.CleanedToOriginal(map.OriginalToCleaned(t)), 6);
    }

    // ---- invariants on the real sample's 40-segment structure ------------------------------------------------

    [SampleFact]
    public void Every_kept_frame_keeps_its_source_frame_on_the_real_sample()
    {
        var clip = CamtasiaProject.Load(TestPaths.SampleProject).GetClip();
        // Speech every few seconds with long pauses between, across the 123 s window.
        var speech = new List<SoundEvent>();
        for (double t = 1; t < clip.DurationSeconds - 3; t += 6) speech.Add(new(t, t + 2, -20));
        var audio = new AudioAnalysis { SampleRate = 44100, Length = clip.DurationSeconds, Speech = speech };

        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);

        int SourceOf(IReadOnlyList<SegmentInfo> segs, int frame, bool video)
        {
            var s = segs.Single(x => x.Start <= frame && frame < x.End);
            return (video ? s.VideoMediaStart : s.AudioMediaStart) + frame - s.Start;
        }
        var newSegs = plan.Segments.Select(n => new SegmentInfo(n.NewStart, n.Length, n.VideoMediaStart, n.AudioMediaStart, n.Source.Node)).ToList();

        foreach (var r in plan.Kept)
            for (int f = r.OldStart; f < r.OldEnd; f++)
            {
                int g = r.NewStart + (f - r.OldStart);
                Assert.Equal(SourceOf(clip.Segments, f, true), SourceOf(newSegs, g, true));
                Assert.Equal(SourceOf(clip.Segments, f, false), SourceOf(newSegs, g, false));
            }

        // Segments tile the new stitched media exactly.
        Assert.Equal(0, newSegs[0].Start);
        for (int i = 1; i < newSegs.Count; i++) Assert.Equal(newSegs[i - 1].End, newSegs[i].Start);
        Assert.Equal(plan.NewTotalFrames, newSegs[^1].End);
        Assert.True(plan.NewMediaDuration < clip.MediaDuration);
        Assert.True(plan.PausesShortened > 5);
    }
}

public class TapPlanningTests
{
    private const int Sr = 44100;

    private static ClickIsland Tap(double start, double end) =>
        new(start, end, (end - start) * 1000, -30, 2000, 2000, (int)(start * Sr), (int)(end * Sr));

    // A 20 s clip with words at 1-2 s and 6-7 s, and a click that the speech analysis sees as a sound of its own.
    private static (ClipModel clip, AudioAnalysis audio) Scenario(double tapStart, double tapEnd)
    {
        var clip = CamtasiaProject.Parse(SyntheticProject.Stitched([(0, 600, 0)], 0, 600)).GetClip();
        var audio = new AudioAnalysis
        {
            SampleRate = Sr, Length = 20,
            Speech = [new(1.0, 2.0, -20), new(tapStart, tapEnd, -30), new(6.0, 7.0, -20)],
            Taps = [Tap(tapStart, tapEnd)],
        };
        return (clip, audio);
    }

    [Fact]
    public void A_click_in_the_middle_of_a_pause_does_not_stop_the_pause_being_cut()
    {
        var (clip, audio) = Scenario(3.5, 3.6);

        var on = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var off = EditPlanner.Plan(clip, audio, null, PlanSettings.Default with { RemoveTaps = false });

        Assert.Single(on.Actions, a => a.Kind == ActionKind.Cut);                       // 2.2 .. 5.8 in one go
        Assert.Equal(2.2, on.Actions.Single(a => a.Kind == ActionKind.Cut).Start, 6);
        Assert.Equal(5.8, on.Actions.Single(a => a.Kind == ActionKind.Cut).End, 6);
        Assert.DoesNotContain(on.Actions, a => a.Key.StartsWith("tap:"));               // it went with the pause
        Assert.Equal(2, off.Actions.Count(a => a.Kind == ActionKind.Cut));              // switched off: the click counts as speech again
    }

    [Fact]
    public void A_click_that_stays_in_the_cleaned_audio_is_listed_and_silenced_and_can_be_unticked()
    {
        var (clip, audio) = Scenario(2.05, 2.12);                                      // inside the 0.2 s kept after the word

        var on = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var action = Assert.Single(on.Actions, a => a.Key.StartsWith("tap:"));
        Assert.True(action.Included);
        Assert.Equal(ActionKind.Click, action.Kind);
        Assert.Contains("keyboard tap", action.Reason);
        Assert.Single(on.ActiveClicks);

        var overrides = new PlanOverrides();
        overrides.Set(action.Key, false);
        var unticked = EditPlanner.Plan(clip, audio, null, PlanSettings.Default, overrides);
        Assert.False(unticked.Actions.Single(a => a.Key.StartsWith("tap:")).Included);
        Assert.Empty(unticked.ActiveClicks);

        var off = EditPlanner.Plan(clip, audio, null, PlanSettings.Default with { RemoveTaps = false });
        Assert.DoesNotContain(off.Actions, a => a.Key.StartsWith("tap:"));
        Assert.Empty(off.ActiveClicks);
    }

    [Fact]
    public void A_removed_click_is_silent_in_the_cleaned_audio()
    {
        var (clip, audio) = Scenario(2.05, 2.12);
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var island = Assert.Single(plan.ActiveClicks);

        var samples = new float[(int)(20 * Sr)];
        Array.Fill(samples, 0.1f);
        var buffer = Synth.Mono(samples);
        ClickDetector.Apply(buffer, plan.ActiveClicks);

        Assert.All(buffer.Channels[0].Skip(island.SampleStart).Take(island.SampleEnd - island.SampleStart), s => Assert.Equal(0f, s));
        Assert.Equal(0.1f, buffer.Channels[0][island.SampleStart - 2 * Sr / 100]);       // well before the fade: untouched
    }
}
