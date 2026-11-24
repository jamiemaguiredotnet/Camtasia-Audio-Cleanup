using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Tests.Project;

/// <summary>Clips above the first track (b-roll, callouts) follow the cuts made to the first track.</summary>
public class OverlayTests
{
    private const int Sr = 44100, F = 1470;

    // One 10 s clip (300 frames) with words at 1-2 s and 6-7 s. With the default settings the plan removes
    // frames 0-24 (lead-in), 66-174 (the pause) and 225-300 (the tail).
    private static AudioAnalysis Words() => new() { SampleRate = Sr, Length = 10, Speech = [new(1.0, 2.0, -20), new(6.0, 7.0, -20)] };

    private static (CamtasiaProject project, EditPlan plan) Project(params JsonObject[] overlays)
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 300, 0)], 0, 300));
        var track = (JsonArray)root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![1]!["medias"]!;
        foreach (var o in overlays) track.Add(o);
        var project = CamtasiaProject.Parse(root.ToJsonString());
        return (project, EditPlanner.Plan(project.GetClip(), Words(), null, PlanSettings.Default));
    }

    private static JsonObject BRoll(int id, int start, int duration, int mediaStart = 1000) => new()
    {
        ["id"] = id, ["_type"] = "ScreenVMFile", ["src"] = 1, ["trackNumber"] = 0, ["attributes"] = new JsonObject { ["ident"] = "b-roll" },
        ["parameters"] = new JsonObject(), ["effects"] = new JsonArray(), ["start"] = start, ["duration"] = duration,
        ["mediaStart"] = mediaStart, ["mediaDuration"] = duration, ["scalar"] = 1, ["animationTracks"] = new JsonObject(),
    };

    private static JsonObject Callout(int id, int start, int duration) => new()
    {
        ["id"] = id, ["_type"] = "Callout", ["start"] = start, ["duration"] = duration, ["effects"] = new JsonArray(), ["animationTracks"] = new JsonObject(),
    };

    [Fact]
    public void The_plan_removes_what_this_test_assumes()
    {
        var (_, plan) = Project();
        var layout = new ProjectPlan([plan]);
        Assert.Equal([(0, 24), (66, 174), (225, 300)], layout.Removed);
        Assert.Equal(300 - 24 - 108 - 75, plan.NewMediaDuration);
    }

    [Fact]
    public void A_clip_that_plays_a_recording_is_split_where_a_cut_falls_inside_it()
    {
        var (project, plan) = Project(BRoll(500, 40, 160));                   // frames 40-200 straddle the cut at 66-174
        var layout = new ProjectPlan([plan], project.GetOverlays());

        var pieces = Assert.Single(layout.Overlays).Pieces;
        Assert.Equal(2, pieces.Count);
        Assert.Equal((40, 66), (pieces[0].OldStart, pieces[0].OldEnd));
        Assert.Equal((174, 200), (pieces[1].OldStart, pieces[1].OldEnd));
        Assert.Equal(layout.Map(40), pieces[0].NewStart);
        Assert.Equal(26, pieces[0].NewLength);
        Assert.Equal(pieces[0].NewStart + 26, pieces[1].NewStart);             // the cut is closed up
        Assert.Equal(26, pieces[1].NewLength);
    }

    [Fact]
    public void A_clip_inside_a_cut_is_dropped_and_one_clear_of_all_cuts_just_moves()
    {
        var (project, plan) = Project(BRoll(500, 100, 50), BRoll(501, 180, 40));   // 100-150 is inside the pause; 180-220 is clear of every cut
        var layout = new ProjectPlan([plan], project.GetOverlays());

        Assert.True(layout.Overlays[0].Dropped);
        var moved = Assert.Single(layout.Overlays[1].Pieces);
        Assert.Equal((180, 220, 40), (moved.OldStart, moved.OldEnd, moved.NewLength));
        Assert.Equal(180 - 24 - 108, moved.NewStart);
    }

    [Fact]
    public void A_callout_is_moved_and_shortened_as_one_piece_not_split()
    {
        var (project, plan) = Project(Callout(500, 40, 160));
        var layout = new ProjectPlan([plan], project.GetOverlays());

        var piece = Assert.Single(Assert.Single(layout.Overlays).Pieces);
        Assert.Equal(layout.Map(40), piece.NewStart);
        Assert.Equal(160 - 108, piece.NewLength);
    }

    [Fact]
    public void The_written_project_has_the_pieces_with_the_right_part_of_the_recording()
    {
        var (project, plan) = Project(BRoll(500, 40, 160, mediaStart: 1000));
        var layout = new ProjectPlan([plan], project.GetOverlays());
        var wav = new WavInfo(@"C:\out\clip-cleaned-audio.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);

        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, layout, [wav]).ToJson());

        var overlays = output.GetOverlays().Where(o => o.Type == "ScreenVMFile").OrderBy(o => o.Start).ToList();
        Assert.Equal(2, overlays.Count);
        Assert.Equal((2, layout.Overlays[0].Pieces[0].NewStart, 26), (overlays[0].TrackIndex, overlays[0].Start, overlays[0].Duration));   // track 2 now holds the cleaned audio, so b-roll is on track 3
        Assert.Equal(1000, ProjectJson.IntOr(overlays[0].Node["mediaStart"], -1));
        Assert.Equal(1000 + (174 - 40), ProjectJson.IntOr(overlays[1].Node["mediaStart"], -1));      // resumes where the recording was cut back in
        Assert.Equal(26, ProjectJson.IntOr(overlays[1].Node["mediaDuration"], -1));

        var ids = ProjectJson.AllIds(output.Root).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Empty(OutputVerifier.Check(output, [((long)wav.Samples, wav.SampleRate)]));
    }

    [Fact]
    public void The_cleaned_audio_goes_on_track_2_and_the_b_roll_moves_up_one_track()
    {
        // Camtasia 2019 stayed silent when the cleaned audio was the top track above b-roll; on track 2 it plays.
        var (project, plan) = Project(BRoll(500, 40, 160));                       // track 2 is taken by the b-roll
        var layout = new ProjectPlan([plan], project.GetOverlays());
        var wav = new WavInfo(@"C:\out\clip-cleaned-audio.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);

        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, layout, [wav]).ToJson());

        var tracks = output.Tracks.OfType<JsonObject>().ToList();
        Assert.Equal([0, 1, 2], tracks.Select(t => ProjectJson.IntOr(t["trackIndex"], -1)));      // in order, no gaps
        var audio = Assert.Single(tracks[1]["medias"]!.AsArray());
        Assert.Equal("AMFile", audio!["_type"]!.GetValue<string>());
        Assert.All(tracks[2]["medias"]!.AsArray(), m => Assert.Equal("ScreenVMFile", m!["_type"]!.GetValue<string>()));
        Assert.Equal(3, output.TrackAttributes!.Count);
        Assert.True(ProjectJson.Obj(output.TrackAttributes[0], "a")["audioMuted"]!.GetValue<bool>());     // the original clips' track stays muted
        Assert.False(ProjectJson.Obj(output.TrackAttributes[1], "a")["audioMuted"]!.GetValue<bool>());    // the cleaned audio is audible

        // the b-roll is still found as an overlay, now on track 3
        var moved = output.GetOverlays().Where(o => o.Type == "ScreenVMFile" && o.TrackIndex == 2).ToList();   // two pieces: the cut falls inside it
        Assert.Equal(2, moved.Count);
        Assert.All(moved, o => Assert.True(o.MediaBacked));
        Assert.Empty(OutputVerifier.Check(output, [((long)wav.Samples, wav.SampleRate)]));
    }

    [Fact]
    public void With_nothing_above_the_first_track_the_cleaned_audio_still_goes_on_track_2()
    {
        var (project, plan) = Project();
        var wav = new WavInfo(@"C:\out\clip-cleaned-audio.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);

        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, plan, wav).ToJson());

        var track2 = output.Tracks.OfType<JsonObject>().Single(t => ProjectJson.IntOr(t["trackIndex"], -1) == 1);
        Assert.Single(track2["medias"]!.AsArray());
    }

    [Fact]
    public void A_first_track_clip_without_audio_is_carried_along_and_not_cleaned()
    {
        // A second clip on the first track that is a screen recording made without sound.
        var root = SyntheticProject.Parse(SyntheticSplitProject.Clips((0, 0, 300)));
        var medias = (JsonArray)root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!["medias"]!;
        medias.Add(new JsonObject
        {
            ["id"] = 900, ["_type"] = "StitchedMedia", ["start"] = 300, ["duration"] = 60, ["mediaStart"] = 0, ["mediaDuration"] = 60, ["scalar"] = 1,
            ["medias"] = new JsonArray(new JsonObject { ["id"] = 901, ["_type"] = "ScreenVMFile", ["src"] = 1, ["start"] = 0, ["duration"] = 60, ["mediaStart"] = 0, ["mediaDuration"] = 60, ["scalar"] = 1 }),
        });
        var project = CamtasiaProject.Parse(root.ToJsonString());

        Assert.Single(project.GetClips());
        var carried = Assert.Single(project.GetOverlays());
        Assert.Equal((0, 300, 60), (carried.TrackIndex, carried.Start, carried.Duration));

        var plan = EditPlanner.Plan(project.GetClips()[0], Words(), null, PlanSettings.Default);
        var layout = new ProjectPlan([plan], project.GetOverlays());
        Assert.Equal(plan.NewMediaDuration, Assert.Single(Assert.Single(layout.Overlays).Pieces).NewStart);   // right after the shortened clip
    }
}
