using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Tests.Project;

/// <summary>Projects whose first track holds several clips split from one recording, with gaps between them.</summary>
public class MultiClipTests
{
    private const int Sr = 44100, F = 1470;

    // Clip 1 fills timeline frames 0..300; clip 2 leaves a one second (30 frame) gap and fills 330..630.
    private static string TwoClips() => SyntheticSplitProject.Clips((0, 0, 300), (330, 300, 300));

    private static AudioAnalysis TenSecondsWithOnePause() => new()
    {
        SampleRate = Sr, Length = 10,
        Speech = [new(1.0, 2.0, -20), new(6.0, 7.0, -20)],          // a 4 s pause between the words
    };

    private static WavInfo FakeWav(EditPlan plan, string name) =>
        new($@"C:\out\{name}.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);

    private static List<EditPlan> PlanBoth(IReadOnlyList<ClipModel> clips) =>
        clips.Select(c => EditPlanner.Plan(c, TenSecondsWithOnePause(), null, PlanSettings.Default)).ToList();

    [Fact]
    public void Clips_come_back_in_timeline_order_and_a_single_clip_request_refuses_several()
    {
        var project = CamtasiaProject.Parse(TwoClips());
        var clips = project.GetClips();

        Assert.Equal(2, clips.Count);
        Assert.Equal([0, 1], clips.Select(c => c.Index));
        Assert.Equal([0, 330], clips.Select(c => c.TimelineStart));
        Assert.Equal([0, 300], clips.Select(c => c.MediaStart));
        Assert.Throws<UnsupportedProjectException>(() => project.GetClip());
    }

    [Fact]
    public void Clips_are_sorted_even_when_the_file_lists_them_out_of_order()
    {
        var clips = CamtasiaProject.Parse(SyntheticSplitProject.Clips((330, 300, 300), (0, 0, 300))).GetClips();
        Assert.Equal([0, 330], clips.Select(c => c.TimelineStart));
    }

    [Fact]
    public void Overlapping_clips_are_refused_with_a_plain_reason()
    {
        var ex = Assert.Throws<UnsupportedProjectException>(() =>
            CamtasiaProject.Parse(SyntheticSplitProject.Clips((0, 0, 300), (299, 300, 300))).GetClips());
        Assert.Contains("overlap", ex.Message);
    }

    [Fact]
    public void Clips_from_different_recordings_are_allowed_and_each_knows_its_recording()
    {
        var root = SyntheticProject.Parse(TwoClips());
        var second = (JsonObject)root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!["medias"]![1]!;
        var segment = (JsonObject)second["medias"]![0]!;
        ((JsonObject)segment["video"]!)["src"] = 2;
        ((JsonObject)segment["audio"]!)["src"] = 2;

        var clips = CamtasiaProject.Parse(root.ToJsonString()).GetClips();
        Assert.Equal([1, 2], clips.Select(c => c.AudioSourceId));
    }

    [Fact]
    public void A_problem_in_one_clip_names_the_clip()
    {
        var root = SyntheticProject.Parse(TwoClips());
        var second = (JsonObject)root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!["medias"]![1]!;
        second["scalar"] = 2;                                       // a speed change on the second clip only

        var ex = Assert.Throws<UnsupportedProjectException>(() => CamtasiaProject.Parse(root.ToJsonString()).GetClips());
        Assert.StartsWith("Clip 2 of 2", ex.Message);
    }

    [Fact]
    public void Later_clips_move_up_by_what_earlier_clips_lost_and_the_gap_between_them_stays()
    {
        var plans = PlanBoth(CamtasiaProject.Parse(TwoClips()).GetClips());
        var layout = new ProjectPlan(plans);

        Assert.True(plans[0].NewMediaDuration < 300);                                   // the 4 s pause was shortened
        Assert.Equal(0, layout.NewStarts[0]);
        Assert.Equal(plans[0].NewMediaDuration + 30, layout.NewStarts[1]);              // the one second gap is kept
        Assert.Equal(layout.NewStarts[1] + plans[1].NewMediaDuration, layout.NewEnd);
    }

    [Fact]
    public void The_written_project_has_every_clip_and_its_cleaned_audio_in_place()
    {
        var project = CamtasiaProject.Parse(TwoClips());
        var plans = PlanBoth(project.GetClips());
        var layout = new ProjectPlan(plans);
        var wavs = new[] { FakeWav(plans[0], "a-1"), FakeWav(plans[1], "a-2") };

        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, layout, wavs).ToJson());   // read back from text, like Camtasia would
        var outClips = output.GetClips(allowCleanedAudioTrack: true);

        Assert.Equal(2, outClips.Count);
        Assert.Equal(layout.NewStarts, outClips.Select(c => c.TimelineStart));
        Assert.Equal(plans.Select(p => p.NewMediaDuration), outClips.Select(c => c.MediaDuration));
        Assert.Empty(OutputVerifier.Check(output, wavs.Select(w => (w.Samples, w.SampleRate)).ToList()));

        var audio = output.Tracks.OfType<JsonObject>().First(t => ProjectJson.IntOr(t["trackIndex"], -1) == 1)["medias"]!.AsArray()
            .OfType<JsonObject>().Where(m => m["_type"]!.GetValue<string>() == "AMFile").OrderBy(m => ProjectJson.IntOr(m["start"], 0)).ToList();
        Assert.Equal(layout.NewStarts, audio.Select(a => ProjectJson.IntOr(a["start"], -1)));
        Assert.All(outClips, c => Assert.True(ProjectWriter.OriginalClipIsSilenced(c.Node)));
        Assert.Equal((double)layout.NewEnd / 30, output.Scene["duration"]!.GetValue<double>(), 6);
        var ids = ProjectJson.AllIds(output.Root).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void A_clip_without_speech_is_passed_through_untouched()
    {
        var project = CamtasiaProject.Parse(TwoClips());
        var clips = project.GetClips();
        var first = EditPlanner.Plan(clips[0], TenSecondsWithOnePause(), null, PlanSettings.Default);
        var second = EditPlanner.Unchanged(clips[1]);
        var layout = new ProjectPlan([first, second]);

        Assert.True(second.Unchanged);
        Assert.Equal(300, second.NewMediaDuration);
        Assert.Equal(first.NewMediaDuration + 30, layout.NewStarts[1]);

        var wavs = new[] { FakeWav(first, "a-1"), FakeWav(second, "a-2") };
        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, layout, wavs).ToJson());
        var outSecond = output.GetClips(allowCleanedAudioTrack: true)[1];

        Assert.Equal(clips[1].MediaStart, outSecond.MediaStart);
        Assert.Equal(clips[1].MediaDuration, outSecond.MediaDuration);
        Assert.Equal(clips[1].Segments.Select(s => (s.Start, s.Duration, s.VideoMediaStart)), outSecond.Segments.Select(s => (s.Start, s.Duration, s.VideoMediaStart)));
        Assert.Empty(OutputVerifier.Check(output, wavs.Select(w => (w.Samples, w.SampleRate)).ToList()));
    }

    [Fact]
    public void The_cut_list_of_several_clips_names_the_clip_and_uses_project_times()
    {
        var plans = PlanBoth(CamtasiaProject.Parse(TwoClips()).GetClips());

        var lines = CutListCsv.Build(new ProjectPlan(plans)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();

        Assert.Equal("clip,start (orig),end (orig),length s,action,reason", lines[0]);
        var first = lines.First(l => l.StartsWith("1,") && l.Contains(",cut,"));
        var second = lines.First(l => l.StartsWith("2,") && l.Contains(",cut,"));
        // the same pause, 11 s (frame 330) further along the project timeline in clip 2
        Assert.Equal("0:02.20", first.Split(',')[1]);
        Assert.Equal("0:13.20", second.Split(',')[1]);
    }

    [Fact]
    public void A_project_of_one_clip_gets_the_same_cut_list_as_before()
    {
        var clip = CamtasiaProject.Parse(SyntheticProject.Stitched([(0, 600, 0)], 0, 600)).GetClip();
        var plan = EditPlanner.Plan(clip, new AudioAnalysis { SampleRate = Sr, Length = 20, Speech = [new(1, 2, -20), new(12, 13, -20)] }, null, PlanSettings.Default);
        Assert.Equal(CutListCsv.Build(plan), CutListCsv.Build(new ProjectPlan([plan])));
    }
}
