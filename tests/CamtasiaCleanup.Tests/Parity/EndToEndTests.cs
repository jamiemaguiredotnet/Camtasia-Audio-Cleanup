using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Media;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Rendering;
using CamtasiaCleanup.Engine.Session;

namespace CamtasiaCleanup.Tests.Parity;

/// <summary>A real export of the sample project (to a temp folder, so samples/ is never written to).</summary>
public sealed class EndToEndFixture : IAsyncLifetime
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "cc-e2e-" + Guid.NewGuid().ToString("N"));
    public string InputPath { get; private set; } = "";
    public CleanupSession Session { get; private set; } = null!;
    public EditPlan Plan { get; private set; } = null!;
    public ExportResult Result { get; private set; } = null!;
    public byte[] InputBytesBefore { get; private set; } = [];

    public async Task InitializeAsync()
    {
        if (ParityEnvironment.WhyUnavailable is not null) return;
        Directory.CreateDirectory(Folder);
        InputPath = Path.Combine(Folder, "M1-Clip-1.tscproj");
        File.Copy(TestPaths.SampleProject, InputPath);
        InputBytesBefore = File.ReadAllBytes(InputPath);

        Session = CleanupSession.Open(InputPath, new AnalysisCache(Path.Combine(Folder, "cache")));
        if (!Session.RecordingFound) Session.LocateRecording(ParityEnvironment.RecordingPath()!);
        await Session.AnalyzeAsync(useCache: false);
        Plan = Session.Plan(PlanSettings.Default);
        Result = await Session.ExportAsync(Plan, new ExportOptions(CutListCsv: true, PreviewMp4: true));
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }
}

public class EndToEndTests(EndToEndFixture fx) : IClassFixture<EndToEndFixture>
{
    [ParityFact]
    public void Export_writes_all_four_files_next_to_the_input_and_leaves_the_input_untouched()
    {
        Assert.Equal(fx.Folder, Path.GetDirectoryName(fx.Result.ProjectPath));
        Assert.EndsWith("M1-Clip-1-cleaned.tscproj", fx.Result.ProjectPath);
        Assert.True(File.Exists(fx.Result.WavPath));
        Assert.True(File.Exists(fx.Result.CutListPath!));
        Assert.True(File.Exists(fx.Result.PreviewPath!));
        Assert.Equal(fx.InputBytesBefore, File.ReadAllBytes(fx.InputPath));
    }

    [ParityFact]
    public void Output_project_passes_the_verifier_and_matches_the_wav()
    {
        var output = CamtasiaProject.Load(fx.Result.ProjectPath);
        var wav = WavIo.Read(fx.Result.WavPath);
        Assert.Empty(OutputVerifier.Check(output, wav.Length, wav.SampleRate));

        var clip = output.GetClip(allowCleanedAudioTrack: true);
        Assert.Equal(fx.Plan.NewMediaDuration, clip.MediaDuration);
        Assert.Equal((double)clip.MediaDuration / clip.EditRate, wav.DurationSeconds, 2);   // within 10 ms
        Assert.Equal(2, wav.ChannelCount);

        var ids = ProjectJson.AllIds(output.Root);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.True(CamtasiaProject.Parse(File.ReadAllText(fx.InputPath)).Root["sourceBin"]!.AsArray().Count == 1);   // input still has one source
        Assert.Equal(2, output.SourceBin.Count);
    }

    [ParityFact]
    public async Task Re_rendering_the_output_project_matches_the_cleaned_wav_except_where_clicks_were_removed()
    {
        var output = CamtasiaProject.Load(fx.Result.ProjectPath);
        var outClip = output.GetClip(allowCleanedAudioTrack: true);

        var tools = FfmpegLocator.Locate();
        var info = await MediaDecoder.ProbeAsync(tools, fx.Session.RecordingPath!);
        var source = await MediaDecoder.DecodeAudioAsync(tools, fx.Session.RecordingPath!, info);
        var rerender = ClipAudioRenderer.RenderWindow(outClip, source).Audio;
        var wav = WavIo.Read(fx.Result.WavPath);

        Assert.Equal(wav.Length, rerender.Length);
        int fade = Engine.Analysis.ClickDetector.FadeSamples(wav.SampleRate);
        var spans = fx.Plan.ActiveClicks.Select(c =>
        {
            int start = (int)(fx.Plan.TimeMap.OriginalToCleaned(c.Start) * wav.SampleRate);
            return (From: start - fade - 2, To: start + (c.SampleEnd - c.SampleStart) + fade + 2);
        }).ToList();

        long outside = 0;
        for (int ch = 0; ch < 2; ch++)
            for (int i = 0; i < wav.Length; i++)
            {
                // 16-bit write/read is exact for int16 sources, so any difference must lie inside a removed click
                if (Math.Abs(wav.Channels[ch][i] - rerender.Channels[ch][i]) > 1e-6f && !spans.Any(s => i >= s.From && i <= s.To)) outside++;
            }
        Assert.Equal(0, outside);
    }

    [ParityFact]
    public async Task Preview_video_and_audio_lengths_match_within_one_frame()
    {
        var tools = FfmpegLocator.Locate();
        var (video, audio) = await PreviewRenderer.StreamDurationsAsync(tools, fx.Result.PreviewPath!);
        double clipSeconds = fx.Plan.CleanedSeconds;

        Assert.True(Math.Abs(video - audio) <= 1.0 / 30 + 1e-3, $"video {video:0.000}s vs audio {audio:0.000}s");
        Assert.True(Math.Abs(video - clipSeconds) <= 1.0 / 30 + 1e-3, $"video {video:0.000}s vs clip {clipSeconds:0.000}s");
    }

    [ParityFact]
    public void Changing_a_setting_replans_in_well_under_500_ms_without_decoding()
    {
        var variants = new[]
        {
            PlanSettings.Default with { PauseThreshold = 0.4 },
            PlanSettings.Default with { PauseThreshold = 1.5, KeepAfter = 0.5 },
            PlanSettings.Default with { ProtectScreenChanges = false },
            PlanSettings.Default with { RemoveClicks = false, TrimStartEnd = false },
        };
        fx.Session.Plan(PlanSettings.Default);                       // warm up the JIT
        foreach (var settings in variants)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var plan = fx.Session.Plan(settings);
            sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 500, $"re-plan took {sw.ElapsedMilliseconds} ms");
            Assert.True(plan.NewMediaDuration > 0);
        }
    }

    [ParityFact]
    public void The_swallow_setting_and_sensitivity_change_what_is_removed_without_touching_the_click_list()
    {
        int Swallows(PlanSettings s) => fx.Session.Plan(s).Actions.Count(a => a.Key.StartsWith("swallow:") && a.Included);
        int Clicks(PlanSettings s) => fx.Session.Plan(s).Actions.Count(a => a.Key.StartsWith("click:") && a.Included);

        var off = PlanSettings.Default with { RemoveSwallows = false };
        var sensitive = PlanSettings.Default with { SwallowThresholdDb = -75 };
        var blunt = PlanSettings.Default with { SwallowThresholdDb = -45 };

        Assert.Equal(0, Swallows(off));
        Assert.True(Swallows(sensitive) >= Swallows(PlanSettings.Default));
        Assert.True(Swallows(PlanSettings.Default) >= Swallows(blunt));
        Assert.Equal(Clicks(PlanSettings.Default), Clicks(off));          // the reference click list is not affected

        // Every swallow stays clear of speech by at least the guard (the reference's own events are never touched).
        foreach (var w in fx.Session.Analysis!.Audio.Swallows.Where(w => w.BelowWordDb is null))   // word-edge ones touch a word by design
            Assert.True(w.GapBeforeMs >= DetectionRules.SwallowGuardSeconds * 1000 && w.GapAfterMs >= DetectionRules.SwallowGuardSeconds * 1000,
                $"swallow at {w.Start:0.00}s is only {w.GapBeforeMs:0}/{w.GapAfterMs:0} ms from speech");
    }

    [ParityFact]
    public async Task A_second_analysis_of_the_same_project_comes_from_the_cache()
    {
        var again = CleanupSession.Open(fx.InputPath, new AnalysisCache(Path.Combine(fx.Folder, "cache")));
        if (!again.RecordingFound) again.LocateRecording(ParityEnvironment.RecordingPath()!);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await again.AnalyzeAsync(useCache: true);
        sw.Stop();

        Assert.True(again.Analysis!.FromCache);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"loading the cache took {sw.Elapsed.TotalSeconds:0.0}s");
        Assert.Null(again.Heard);                                    // nothing was decoded
        Assert.Equal(fx.Session.Analysis!.Audio.Clicks.Count, again.Analysis.Audio.Clicks.Count);
        Assert.Equal(fx.Session.Analysis.Motion.Percent.Length, again.Analysis.Motion.Percent.Length);
        // and the plan from the cached data is identical
        Assert.Equal(fx.Plan.NewMediaDuration, again.Plan(PlanSettings.Default).NewMediaDuration);
    }

    [ParityFact]
    public void Cut_list_csv_lists_the_actions_with_original_timeline_times()
    {
        var lines = File.ReadAllLines(fx.Result.CutListPath!).Skip(1).ToList();
        Assert.True(lines.Count(l => l.Contains(",cut,")) == fx.Plan.Actions.Count(a => a.Kind == ActionKind.Cut && a.Included));
        Assert.True(lines.Count(l => l.Contains(",click,")) == fx.Plan.ClicksRemoved);
        Assert.All(lines, l => Assert.Matches(@"^\d+:\d\d\.\d\d,\d+:\d\d\.\d\d,", l));
    }
}
