using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Tests.Project;

public class ProjectTests
{
    // ---- round trip -----------------------------------------------------------------------------------------

    [SampleTheory]
    [MemberData(nameof(SampleFiles))]
    public void Unmodified_project_round_trips_with_identical_content(string path)
    {
        string original = File.ReadAllText(path);
        var project = CamtasiaProject.Parse(original, path);

        string written = project.ToJson();

        Assert.True(ProjectJson.SameContent(original, written, out var diff), diff);
        // The comparison is whitespace-insensitive but exact about number tokens: ints stay ints, 1.0 stays 1.0.
        Assert.DoesNotContain("\"time\": 0.0", written);
        Assert.Contains("\"value\": 1.0", written);
    }

    public static IEnumerable<object[]> SampleFiles() =>
        [[TestPaths.SampleProject], [TestPaths.CleanedV2Sample]];

    [Fact]
    public void SameContent_detects_changed_numbers_strings_and_structure()
    {
        Assert.False(ProjectJson.SameContent("""{"a":1}""", """{"a":1.0}""", out _));
        Assert.False(ProjectJson.SameContent("""{"a":"x"}""", """{"a":"y"}""", out _));
        Assert.False(ProjectJson.SameContent("""{"a":[1,2]}""", """{"a":[1]}""", out _));
        Assert.True(ProjectJson.SameContent("""{"a":[1, 2], "b":"A"}""", "{\n \"a\" : [1,2],\n \"b\":\"A\"}", out _));
    }

    [Fact]
    public void Unknown_fields_survive_a_modification_elsewhere()
    {
        var project = CamtasiaProject.Parse(SyntheticProject.Stitched([(0, 100, 0)], 0, 100));
        project.Root["someFutureField"] = new JsonObject { ["nested"] = new JsonArray(1, "two", 3.5) };
        project.Root["timeline"]!["sceneTrack"]!["scenes"]![0]!["mystery"] = "keep me";

        var reparsed = CamtasiaProject.Parse(project.ToJson());
        Assert.Equal("keep me", (string?)reparsed.Scene["mystery"]);
        Assert.Equal(3.5, (double)reparsed.Root["someFutureField"]!["nested"]![2]!);
    }

    [SampleFact]
    public void Save_refuses_to_overwrite_the_input_project()
    {
        var project = CamtasiaProject.Load(TestPaths.SampleProject);
        Assert.Throws<InvalidOperationException>(() => project.Save(TestPaths.SampleProject));
    }

    // ---- reading the real sample ----------------------------------------------------------------------------

    [SampleFact]
    public void Sample_project_clip_facts_match_what_we_know_about_the_file()
    {
        var project = CamtasiaProject.Load(TestPaths.SampleProject);
        var clip = project.GetClip();

        Assert.True(clip.IsStitched);
        Assert.Equal(30, clip.EditRate);
        Assert.Equal(40, clip.Segments.Count);
        Assert.Equal(1018, clip.MediaStart);
        Assert.Equal(3695, clip.MediaDuration);
        Assert.Equal(5423, clip.TotalFrames);
        Assert.Equal(117, clip.Volume.Count);
        Assert.Equal(1, clip.VideoSourceId);
        Assert.Equal(1, clip.AudioSourceId);
        Assert.EndsWith("Rec 11-02-26.trec", project.GetRecordingPath(clip));
        Assert.Equal(123.1667, clip.DurationSeconds, 3);
        Assert.Equal(123, ProjectJson.MaxId(project.Root));
    }

    [SampleFact]
    public void Sample_project_ids_are_unique()
    {
        var ids = ProjectJson.AllIds(CamtasiaProject.Load(TestPaths.SampleProject).Root);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [SampleFact]
    public void Per_frame_volume_follows_the_keyframe_pairs()
    {
        var clip = CamtasiaProject.Load(TestPaths.SampleProject).GetClip();
        var vol = clip.PerFrameVolume();
        Assert.Equal(clip.TotalFrames, vol.Length);
        // Keyframes: (1017, 1.0), (1018, 0.0) ... (1036, 0.0), (1037, 1.0)
        Assert.Equal(1.0, vol[1017]);
        Assert.Equal(0.0, vol[1018]);
        Assert.Equal(0.0, vol[1036]);
        Assert.Equal(1.0, vol[1037]);
        Assert.Equal(1.0, vol[0]);
    }

    [SampleFact]
    public void Timeline_to_source_mapping_follows_segment_media_starts()
    {
        var clip = CamtasiaProject.Load(TestPaths.SampleProject).GetClip();
        // t = 0 is stitched frame 1018, inside segment (923, 368, mediaStart 991): source frame 991 + (1018 - 923) = 1086.
        Assert.Equal(1086 / 30.0, clip.TimelineToSourceSeconds(0)!.Value, 9);
        Assert.Null(clip.TimelineToSourceSeconds(1000));   // past the end of every segment
    }

    // ---- validation ----------------------------------------------------------------------------------------

    /// <summary>A project whose only clip is a bare UnifiedMedia, laid out as in a file Camtasia 2019 wrote.</summary>
    internal static string LoneUnified(int timelineStart, int length, int firstSourceFrame, int wholeRecording)
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, length, firstSourceFrame)], 0, length));
        var track = root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!;
        var unified = track["medias"]![0]!["medias"]![0]!.DeepClone();
        unified["start"] = timelineStart; unified["duration"] = length; unified["mediaStart"] = 0; unified["mediaDuration"] = wholeRecording;
        foreach (var name in new[] { "video", "audio" })
        {
            unified[name]!["start"] = timelineStart; unified[name]!["duration"] = length;
            unified[name]!["mediaStart"] = firstSourceFrame; unified[name]!["mediaDuration"] = length;
        }
        track["medias"] = new JsonArray(unified);
        return root.ToJsonString();
    }

    [Fact]
    public void Lone_UnifiedMedia_is_treated_as_a_one_segment_clip()
    {
        // The layout Camtasia writes: the clip sits at frame 545 of the timeline and shows 164 frames of its recording
        // starting at frame 207; its own mediaStart/mediaDuration (0 and 601) describe the whole recording.
        var clip = CamtasiaProject.Parse(LoneUnified(timelineStart: 545, length: 164, firstSourceFrame: 207, wholeRecording: 601)).GetClip();

        Assert.False(clip.IsStitched);
        Assert.Single(clip.Segments);
        Assert.Equal(545, clip.TimelineStart);
        Assert.Equal(0, clip.MediaStart);
        Assert.Equal(164, clip.MediaDuration);
        Assert.Equal(0, clip.Segments[0].Start);
        Assert.Equal(207, clip.Segments[0].VideoMediaStart);
        Assert.Equal(164, clip.TotalFrames);
        Assert.Equal(207 / 30.0, clip.TimelineToSourceSeconds(0)!.Value, 9);
    }

    [Fact]
    public void Clips_stacked_on_top_of_each_other_on_the_first_track_are_rejected_as_overlapping()
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 100, 0)], 0, 100));
        var medias = (JsonArray)root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!["medias"]!;
        medias.Add(medias[0]!.DeepClone());                         // same start, same length: they overlap completely
        var ex = Assert.Throws<UnsupportedProjectException>(() => CamtasiaProject.Parse(root.ToJsonString()).GetClips());
        Assert.Contains("overlap", ex.Message);
    }

    [Fact]
    public void A_clip_on_another_track_is_read_as_an_overlay_not_as_a_clip_to_clean()
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 100, 0)], 0, 100));
        var tracks = root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]!;
        ((JsonArray)tracks[1]!["medias"]!).Add(new JsonObject { ["id"] = 99, ["_type"] = "ScreenVMFile", ["src"] = 1, ["start"] = 20, ["duration"] = 30, ["mediaStart"] = 5, ["mediaDuration"] = 30, ["scalar"] = 1 });
        var project = CamtasiaProject.Parse(root.ToJsonString());

        Assert.Single(project.GetClips());
        var overlay = Assert.Single(project.GetOverlays());
        Assert.Equal((1, 20, 30, true), (overlay.TrackIndex, overlay.Start, overlay.Duration, overlay.MediaBacked));
    }

    [Fact]
    public void Speed_changes_are_rejected()
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 100, 0)], 0, 100));
        root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!["medias"]![0]!["scalar"] = 2;
        var ex = Assert.Throws<UnsupportedProjectException>(() => CamtasiaProject.Parse(root.ToJsonString()).GetClip());
        Assert.Contains("Speed", ex.Message);

        var root2 = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 100, 0)], 0, 100));
        root2["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!["medias"]![0]!["medias"]![0]!["audio"]!["scalar"] = 0.5;
        Assert.Throws<UnsupportedProjectException>(() => CamtasiaProject.Parse(root2.ToJsonString()).GetClip());
    }

    [Fact]
    public void Gaps_between_segments_are_rejected()
    {
        var json = SyntheticProject.Stitched([(0, 100, 0), (150, 100, 400)], 0, 250);
        Assert.Throws<UnsupportedProjectException>(() => CamtasiaProject.Parse(json).GetClip());
    }

    [Fact]
    public void Multiple_scenes_are_rejected()
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 100, 0)], 0, 100));
        var scenes = (JsonArray)root["timeline"]!["sceneTrack"]!["scenes"]!;
        scenes.Add(scenes[0]!.DeepClone());
        Assert.Throws<UnsupportedProjectException>(() => CamtasiaProject.Parse(root.ToJsonString()).GetClip());
    }

    [Fact]
    public void Not_a_project_gives_a_friendly_error()
    {
        Assert.Throws<ProjectFormatException>(() => CamtasiaProject.Parse("{ not json"));
        Assert.Throws<ProjectFormatException>(() => CamtasiaProject.Parse("""{ "hello": 1 }"""));
    }

    // ---- ids and numbers ------------------------------------------------------------------------------------

    [Fact]
    public void Reassigning_ids_gives_every_id_a_new_unique_value()
    {
        var node = JsonNode.Parse("""{ "id": 5, "video": { "id": 6, "x": 1 }, "list": [ { "id": 7 } ], "ident": "id" }""")!;
        long next = 100;
        ProjectJson.ReassignIds(node, () => next++);
        Assert.Equal([100L, 101L, 102L], ProjectJson.AllIds(node).OrderBy(i => i).ToArray());
        Assert.Equal(1, (int)node["video"]!["x"]!);
    }

    [Fact]
    public void Doubles_keep_a_decimal_point_and_ints_do_not()
    {
        Assert.Equal("1.0", ProjectJson.FormatDouble(1));
        Assert.Equal("0.0", ProjectJson.FormatDouble(0));
        Assert.Equal("235.9", ProjectJson.FormatDouble(235.9));
        Assert.Equal("0.5559", ProjectJson.FormatDouble(0.5559));

        var node = new JsonObject { ["v"] = ProjectJson.Double(1), ["t"] = ProjectJson.Int(1017) };
        Assert.Equal("""{"v":1.0,"t":1017}""", node.ToJsonString());
    }
}
