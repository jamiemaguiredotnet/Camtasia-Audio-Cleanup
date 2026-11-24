using System.Diagnostics;
using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Media;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Session;
using Xunit.Abstractions;

namespace CamtasiaCleanup.Tests.Parity;

/// <summary>
/// Runs samples/Sample-2.tscproj as it is: nine clips on track 1 from six recordings (three of them audio-only) and seven
/// clips of b-roll on track 2. It reads about a dozen recordings from the user's Camtasia folder and takes minutes, so it
/// only runs when CAMTASIA_CLEANUP_FULL_PROJECT=1.
/// </summary>
public sealed class FullProjectFactAttribute : FactAttribute
{
    public FullProjectFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CAMTASIA_CLEANUP_FULL_PROJECT") != "1")
            Skip = "Set CAMTASIA_CLEANUP_FULL_PROJECT=1 to run the whole-project export (slow, needs the recordings from the sample project).";
        else if (!File.Exists(Path.Combine(TestPaths.Samples, "Sample-2.tscproj")) || FfmpegLocator.TryLocate() is null)
            Skip = "The sample project or ffmpeg is missing.";
    }
}

public class FullProjectTests(ITestOutputHelper log)
{
    [FullProjectFact]
    public async Task The_whole_sample_project_is_cleaned_with_its_b_roll_following_the_cuts()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cc-full-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string input = Path.Combine(folder, "Whole.tscproj");
        File.Copy(Path.Combine(TestPaths.Samples, "Sample-2.tscproj"), input);
        var before = File.ReadAllBytes(input);
        var watch = Stopwatch.StartNew();
        try
        {
            var session = CleanupSession.Open(input, new AnalysisCache(Path.Combine(folder, "cache")));
            Assert.Equal(8, session.Clips.Count);
            Assert.Equal(8, session.Overlays.Count);
            Assert.True(session.RecordingFound, string.Join("; ", session.MissingRecordings));

            await session.AnalyzeAsync(new Progress<Progress>(p => { }), useCache: false);
            log.WriteLine($"analysed in {watch.Elapsed.TotalSeconds:0} s");

            var plan = session.PlanProject(PlanSettings.Default);
            for (int i = 0; i < plan.Clips.Count; i++)
            {
                var p = plan.Clips[i];
                log.WriteLine($"clip {i + 1} ({(p.Clip.HasVideo ? "video" : "audio only")}, rec {p.Clip.AudioSourceId}): {p.OriginalSeconds,7:0.0} s -> {p.CleanedSeconds,7:0.0} s  start {p.Clip.TimelineStart} -> {plan.NewStarts[i]}  " +
                              $"cuts {p.Actions.Count(a => a.Kind == ActionKind.Cut && a.Included)}  clicks {p.ClicksRemoved}  unchanged={p.Unchanged}");
            }
            foreach (var o in plan.Overlays)
                log.WriteLine($"overlay {o.Overlay.Type} track {o.Overlay.TrackIndex + 1} {o.Overlay.Start}-{o.Overlay.End}: " +
                              (o.Dropped ? "dropped" : string.Join(" + ", o.Pieces.Select(x => $"[{x.OldStart}-{x.OldEnd} -> {x.NewStart} +{x.NewLength}]"))));
            log.WriteLine($"total {plan.OriginalSeconds:0.0} s -> {plan.CleanedSeconds:0.0} s; project end {plan.NewEnd} frames");

            var result = await session.ExportAsync(plan, new ExportOptions(CutListCsv: true, PreviewMp4: true));
            log.WriteLine($"exported in {watch.Elapsed.TotalSeconds:0} s: {result.ProjectPath}; preview note: {result.PreviewNote}");
            Assert.Null(result.PreviewPath);
            Assert.NotNull(result.PreviewNote);
            Assert.Equal(before, File.ReadAllBytes(input));

            var output = CamtasiaProject.Load(result.ProjectPath);
            var wavs = result.WavPaths!.Select(WavIo.Read).ToList();
            Assert.Empty(OutputVerifier.Check(output, wavs.Select(w => ((long)w.Length, w.SampleRate)).ToList()));

            // every clip sits where the plan says, and the overlays follow
            var outClips = output.GetClips();
            Assert.Equal(plan.NewStarts, outClips.Select(c => c.TimelineStart));
            // Alignment, checked independently of the plan: at every sampled moment that survives, whatever was visible on
            // each track before must still be showing the same part of the same recording at the moved position.
            bool Removed(int f) => plan.Removed.Any(r => f >= r.Start && f < r.End);
            int checkedFrames = 0;
            var inClips = session.Clips.Select(c => c.Clip).ToList();
            for (int i = 0; i < inClips.Count; i++)
                for (int f = inClips[i].TimelineStart; f < inClips[i].TimelineStart + inClips[i].MediaDuration; f += 5)
                {
                    if (Removed(f)) continue;
                    double sourceBefore = inClips[i].TimelineToSourceSeconds((double)(f - inClips[i].TimelineStart) / 30) ?? double.NaN;
                    double sourceAfter = outClips[i].TimelineToSourceSeconds((double)(plan.Map(f) - outClips[i].TimelineStart) / 30) ?? double.NaN;
                    if (double.IsNaN(sourceBefore)) { Assert.True(double.IsNaN(sourceAfter)); continue; }
                    Assert.True(Math.Abs(sourceBefore - sourceAfter) < 1e-6, $"clip {i + 1} at frame {f}: source {sourceBefore} became {sourceAfter}");
                    checkedFrames++;
                }
            var outOverlayList = output.GetOverlays().ToList();           // the cleaned audio took track 2, so everything above track 1 moved up one
            foreach (var o in session.Overlays)
            {
                var pieces = outOverlayList.Where(x => x.TrackIndex == (o.TrackIndex >= 1 ? o.TrackIndex + 1 : o.TrackIndex) && x.Type == o.Type).ToList();
                for (int f = o.Start; f < o.End; f += 3)
                {
                    if (Removed(f)) continue;
                    int g = plan.Map(f);
                    var hit = pieces.FirstOrDefault(x => x.Start <= g && g < x.End);
                    Assert.NotNull(hit);                                               // still on screen
                    if (!o.MediaBacked) continue;
                    long inPos = ProjectJson.IntOr(o.Node["mediaStart"], 0) + (f - o.Start);
                    long outPos = ProjectJson.IntOr(hit!.Node["mediaStart"], 0) + (g - hit.Start);
                    Assert.True(inPos == outPos, $"{o.Type} on track {o.TrackIndex + 1} at frame {f}: recording position {inPos} became {outPos}");
                    checkedFrames++;
                }
            }
            log.WriteLine($"alignment checked at {checkedFrames} moments");
            Assert.True(checkedFrames > 1000);

            log.WriteLine($"output: {outClips.Count} clips, {output.GetOverlays().Count} clips above them (cleaned audio included), scene {output.Scene["duration"]} s");
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("CAMTASIA_CLEANUP_KEEP") != "1")
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
            else log.WriteLine("kept: " + folder);
        }
    }
}
