using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Media;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Session;

namespace CamtasiaCleanup.Tests.Parity;

/// <summary>
/// A real export of samples/Sample-2 after splitting its one clip in two with a 1.5 s gap between the halves,
/// like a recording split in Camtasia to skip over a stretch spent navigating. Written to a temp folder.
/// </summary>
public sealed class MultiClipFixture : IAsyncLifetime
{
    public const int GapFrames = 45;
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "cc-multi-" + Guid.NewGuid().ToString("N"));
    public string InputPath { get; private set; } = "";
    public byte[] InputBytesBefore { get; private set; } = [];
    public CleanupSession Session { get; private set; } = null!;
    public ProjectPlan Plan { get; private set; } = null!;
    public ExportResult Result { get; private set; } = null!;
    public int FirstLength { get; private set; }

    public static string Clip2 => Path.Combine(TestPaths.Samples, "Sample-2.tscproj");

    public async Task InitializeAsync()
    {
        if (ParityEnvironment.WhyUnavailable is not null || !File.Exists(Clip2)) return;
        Directory.CreateDirectory(Folder);
        InputPath = Path.Combine(Folder, "Split.tscproj");

        var root = SampleClips.FirstClipOnly(Clip2);
        var medias = (JsonArray)root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!["medias"]!;
        var first = (JsonObject)medias[0]!;
        var second = (JsonObject)first.DeepClone();
        int start = first["start"]!.GetValue<int>(), mediaStart = first["mediaStart"]!.GetValue<int>(), length = first["mediaDuration"]!.GetValue<int>();
        FirstLength = length / 2;
        long next = ProjectJson.MaxId(root) + 1;
        ProjectJson.ReassignIds(second, () => next++);
        first["duration"] = FirstLength; first["mediaDuration"] = FirstLength;
        second["start"] = start + FirstLength + GapFrames;
        second["mediaStart"] = mediaStart + FirstLength;
        second["duration"] = length - FirstLength; second["mediaDuration"] = length - FirstLength;
        medias.Add(second);
        File.WriteAllText(InputPath, root.ToJsonString());
        InputBytesBefore = File.ReadAllBytes(InputPath);

        Session = CleanupSession.Open(InputPath, new AnalysisCache(Path.Combine(Folder, "cache")));
        if (!Session.RecordingFound) Session.LocateRecording(ParityEnvironment.RecordingPath()!);
        await Session.AnalyzeAsync(useCache: false);
        Plan = Session.PlanProject(PlanSettings.Default);
        Result = await Session.ExportAsync(Plan, new ExportOptions(CutListCsv: true, PreviewMp4: true));
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }
}

public class MultiClipEndToEndTests(MultiClipFixture fx) : IClassFixture<MultiClipFixture>
{
    private bool Available => ParityEnvironment.WhyUnavailable is null && File.Exists(MultiClipFixture.Clip2);

    [ParityFact]
    public void Both_clips_are_analysed_and_exported_with_a_cleaned_audio_file_each()
    {
        if (!Available) return;
        Assert.Equal(2, fx.Session.Clips.Count);
        Assert.All(fx.Session.Clips, c => Assert.NotNull(c.Analysis));
        Assert.Equal(2, fx.Result.WavPaths!.Count);
        Assert.EndsWith("Split-cleaned-audio-1.wav", fx.Result.WavPaths[0]);
        Assert.EndsWith("Split-cleaned-audio-2.wav", fx.Result.WavPaths[1]);
        Assert.True(File.Exists(fx.Result.PreviewPath!));
        Assert.True(File.Exists(fx.Result.CutListPath!));
        Assert.Equal(fx.InputBytesBefore, File.ReadAllBytes(fx.InputPath));
    }

    [ParityFact]
    public void The_exported_project_passes_its_checks_and_keeps_the_gap_between_the_clips()
    {
        if (!Available) return;
        var output = CamtasiaProject.Load(fx.Result.ProjectPath);
        var wavs = fx.Result.WavPaths!.Select(WavIo.Read).ToList();
        Assert.Empty(OutputVerifier.Check(output, wavs.Select(w => ((long)w.Length, w.SampleRate)).ToList()));

        var clips = output.GetClips(allowCleanedAudioTrack: true);
        Assert.Equal(2, clips.Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(fx.Plan.Clips[i].NewMediaDuration, clips[i].MediaDuration);
            Assert.Equal((double)clips[i].MediaDuration / clips[i].EditRate, wavs[i].DurationSeconds, 2);
        }
        Assert.Equal(clips[0].TimelineStart + clips[0].MediaDuration + MultiClipFixture.GapFrames, clips[1].TimelineStart);
        Assert.Equal(fx.Plan.NewStarts, clips.Select(c => c.TimelineStart));
    }

    [ParityFact]
    public async Task The_preview_is_one_video_with_the_two_clips_back_to_back_and_in_sync()
    {
        if (!Available) return;
        var (video, audio) = await PreviewRenderer.StreamDurationsAsync(FfmpegLocator.Locate(), fx.Result.PreviewPath!);
        double expected = fx.Plan.Clips.Sum(p => p.CleanedSeconds);
        Assert.Equal(expected, video, 0);                           // within half a second
        Assert.True(Math.Abs(video - audio) < 1.0 / 30 + 1e-3);
    }

    [ParityFact]
    public async Task Opening_the_project_again_reuses_each_clips_saved_analysis()
    {
        if (!Available) return;
        var again = CleanupSession.Open(fx.InputPath, new AnalysisCache(Path.Combine(fx.Folder, "cache")));
        if (!again.RecordingFound) again.LocateRecording(ParityEnvironment.RecordingPath()!);
        await again.AnalyzeAsync(useCache: true);
        Assert.All(again.Clips, c => Assert.True(c.Analysis!.FromCache));
        Assert.All(again.Clips, c => Assert.Null(c.Heard));
        for (int i = 0; i < 2; i++)
            Assert.Equal(fx.Session.Clips[i].Analysis!.Audio.Speech.Count, again.Clips[i].Analysis!.Audio.Speech.Count);
    }
}
