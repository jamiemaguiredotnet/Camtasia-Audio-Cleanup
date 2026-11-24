using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Tests.Project;

namespace CamtasiaCleanup.Tests.Export;

/// <summary>
/// A clip that Camtasia stores as a lone UnifiedMedia (never split) comes out as a StitchedMedia. Camtasia 2019 silently drops a
/// stitched clip, and every clip after it, unless its first piece starts at frame 0 of the recording and the head of the clip is
/// hidden by the stitched clip's own mediaStart. Found by opening exports in Camtasia; the layout is what the files it writes use.
/// </summary>
public class LoneClipLayoutTests
{
    private const int Sr = 44100, F = 1470;

    [Fact]
    public void A_lone_clip_trimmed_at_its_head_is_written_with_its_first_piece_starting_at_the_start_of_the_recording()
    {
        // 300 frames of a recording, shown from source frame 207; words at 1-2 s and 6-7 s so the plan cuts the pause
        var project = CamtasiaProject.Parse(ProjectTests.LoneUnified(timelineStart: 100, length: 300, firstSourceFrame: 207, wholeRecording: 700));
        var clip = project.GetClip();
        var analysis = new AudioAnalysis { SampleRate = Sr, Length = 10, Speech = [new(1.0, 2.0, -20), new(6.0, 7.0, -20)] };
        var plan = EditPlanner.Plan(clip, analysis, null, PlanSettings.Default);
        Assert.True(plan.Segments.Count >= 2);                                  // the pause is cut, so there are two pieces
        var wav = new WavInfo(@"C:\out\clip-cleaned-audio.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);

        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, plan, wav).ToJson());
        var written = output.GetClip();

        Assert.True(written.IsStitched);
        var pieces = written.Node["medias"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(0, ProjectJson.IntOr(pieces[0]["start"], -1));
        Assert.Equal(0, ProjectJson.IntOr(pieces[0]["video"]!["mediaStart"], -1));     // the recording's own first frame
        Assert.Equal(0, ProjectJson.IntOr(pieces[0]["audio"]!["mediaStart"], -1));

        // the pieces are back to back, with no gaps
        int end = 0;
        foreach (var piece in pieces)
        {
            Assert.Equal(end, ProjectJson.IntOr(piece["start"], -1));
            Assert.Equal(end, ProjectJson.IntOr(piece["video"]!["start"], -1));
            Assert.Equal(end, ProjectJson.IntOr(piece["audio"]!["start"], -1));
            end += ProjectJson.IntOr(piece["duration"], -1);
        }
        Assert.True(ProjectJson.IntOr(written.Node["mediaStart"], -1) + plan.NewMediaDuration <= end);

        // and every kept frame still shows the same part of the recording as before
        foreach (var kept in plan.Kept)
            for (int k = 0; k < kept.OldEnd - kept.OldStart; k += 7)
            {
                int shown = kept.NewStart + k - plan.NewMediaStart;                      // frames before the window are trimmed off
                if (shown < 0 || shown >= plan.NewMediaDuration) continue;
                double before = clip.TimelineToSourceSeconds((double)(kept.OldStart + k - clip.MediaStart) / 30)!.Value;
                double after = written.TimelineToSourceSeconds((double)shown / 30)!.Value;
                Assert.True(Math.Abs(before - after) < 1e-9, $"old frame {kept.OldStart + k}: {before} became {after}");
            }
        Assert.Empty(OutputVerifier.Check(output, [((long)wav.Samples, wav.SampleRate)]));
    }

    /// <summary>
    /// Reported on a slide-deck clip: the cursor opacity could not be set in Camtasia on a wrapped clip. A clip Camtasia split itself keeps
    /// cursorOpacity 0 and default-cursor-opacity on the stitched clip and nothing cursor-related in its pieces; the wrapper wrote
    /// cursorOpacity 1, left the metadata on every piece, and put a cursorScale default of 1 in them.
    /// </summary>
    [Fact]
    public void A_wrapped_lone_clip_keeps_its_cursor_settings_on_the_stitched_clip_as_camtasia_does()
    {
        var root = JsonNode.Parse(ProjectTests.LoneUnified(timelineStart: 0, length: 300, firstSourceFrame: 0, wholeRecording: 700))!;
        var unified = root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!["medias"]![0]!;
        unified["metadata"] = new JsonObject { ["AutoAppliedSmartFocus"] = "False", ["clipSpeedAttribute"] = false, ["default-cursor-opacity"] = 0.6 };
        unified["video"]!["parameters"] = new JsonObject
        {
            ["cursorScale"] = new JsonObject { ["type"] = "double", ["defaultValue"] = 1.0, ["interp"] = "linr" },
            ["cursorOpacity"] = new JsonObject { ["type"] = "double", ["defaultValue"] = 0.0, ["interp"] = "linr" },
        };
        var project = CamtasiaProject.Parse(root.ToJsonString());
        var analysis = new AudioAnalysis { SampleRate = Sr, Length = 10, Speech = [new(1.0, 2.0, -20), new(6.0, 7.0, -20)] };
        var plan = EditPlanner.Plan(project.GetClip(), analysis, null, PlanSettings.Default);
        Assert.True(plan.Segments.Count >= 2);
        var wav = new WavInfo(@"C:\out\clip-cleaned-audio.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);

        var written = CamtasiaProject.Parse(ProjectWriter.Build(project, plan, wav).ToJson()).GetClip();

        Assert.Equal(0.0, written.Node["parameters"]!["cursorOpacity"]!.GetValue<double>());
        Assert.Equal(1.0, written.Node["parameters"]!["cursorScale"]!.GetValue<double>());
        Assert.Equal(0.6, written.Node["metadata"]!["default-cursor-opacity"]!.GetValue<double>());
        foreach (var piece in written.Node["medias"]!.AsArray().OfType<JsonObject>())
        {
            Assert.Null(piece["metadata"]!["default-cursor-opacity"]);
            Assert.Equal(0.0, piece["video"]!["parameters"]!["cursorScale"]!["defaultValue"]!.GetValue<double>());
        }
    }
}
