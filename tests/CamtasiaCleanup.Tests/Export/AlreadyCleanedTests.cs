using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Session;
using CamtasiaCleanup.Tests.Project;

namespace CamtasiaCleanup.Tests.Export;

/// <summary>
/// Opening a project this tool already wrote used to work and then play the narration twice: the earlier cleaned audio stayed on
/// its track and the new cleaned audio was added beside it, both at full gain. Such a project is now refused with a plain message.
/// </summary>
public class AlreadyCleanedTests : IDisposable
{
    private const int Sr = 44100, F = 1470;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cc-already-" + Guid.NewGuid().ToString("N")[..8]);

    public AlreadyCleanedTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    /// <summary>A project as this tool writes it: the input cleaned, with its cleaned audio on track 2.</summary>
    private JsonNode CleanedProject(string wavPath)
    {
        var project = CamtasiaProject.Parse(ProjectTests.LoneUnified(timelineStart: 0, length: 300, firstSourceFrame: 0, wholeRecording: 700));
        var analysis = new AudioAnalysis { SampleRate = Sr, Length = 10, Speech = [new(1.0, 2.0, -20), new(6.0, 7.0, -20)] };
        var plan = EditPlanner.Plan(project.GetClip(), analysis, null, PlanSettings.Default);
        var wav = new WavInfo(wavPath, Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);
        return JsonNode.Parse(ProjectWriter.Build(project, plan, wav).ToJson())!;
    }

    private string Save(JsonNode project, string name)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, project.ToJsonString());
        return path;
    }

    private static JsonObject AudioClipAbove(JsonNode project) =>
        project["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]!.AsArray().OfType<JsonObject>()
            .Where(t => ProjectJson.IntOr(t["trackIndex"], -1) > 0).SelectMany(t => t["medias"]!.AsArray().OfType<JsonObject>())
            .Single(m => m["_type"]!.GetValue<string>() == "AMFile");

    [Fact]
    public void A_project_this_tool_wrote_is_refused_with_a_message_that_says_why()
    {
        string path = Save(CleanedProject(Path.Combine(_dir, "talk-cleaned-audio.wav")), "talk-cleaned.tscproj");

        var ex = Assert.Throws<UnsupportedProjectException>(() => CleanupSession.Open(path));

        Assert.Contains("already been cleaned", ex.Message);
        Assert.Contains("talk-cleaned-audio", ex.Message);
        Assert.Contains("original project", ex.Message);
    }

    [Fact]
    public void It_is_still_recognised_when_camtasia_has_dropped_the_clips_name_and_only_the_source_file_remains()
    {
        var project = CleanedProject(Path.Combine(_dir, "talk-cleaned-audio-2.wav"));
        AudioClipAbove(project)["attributes"]!.AsObject().Remove("ident");
        string path = Save(project, "talk-cleaned.tscproj");

        var ex = Assert.Throws<UnsupportedProjectException>(() => CleanupSession.Open(path));

        Assert.Contains("talk-cleaned-audio-2", ex.Message);
    }

    [Fact]
    public void The_same_check_finds_it_on_a_project_that_was_cleaned_twice()
    {
        var project = CamtasiaProject.Parse(CleanedProject(Path.Combine(_dir, "talk-cleaned-cleaned-audio.wav")).ToJsonString());

        Assert.Equal("talk-cleaned-cleaned-audio", project.FindEarlierCleanedAudio());
    }

    [Fact]
    public void Ordinary_audio_on_another_track_is_not_mistaken_for_it()
    {
        // the same layout, but the audio is background music, so cleaning this project is fine
        var project = CleanedProject(Path.Combine(_dir, "background-music.wav"));
        AudioClipAbove(project)["attributes"]!["ident"] = "background-music";

        Assert.Null(CamtasiaProject.Parse(project.ToJsonString()).FindEarlierCleanedAudio());
    }

    [Fact]
    public void A_project_that_has_not_been_cleaned_has_no_earlier_cleaned_audio()
    {
        var project = CamtasiaProject.Parse(ProjectTests.LoneUnified(timelineStart: 0, length: 300, firstSourceFrame: 0, wholeRecording: 700));

        Assert.Null(project.FindEarlierCleanedAudio());
    }
}
