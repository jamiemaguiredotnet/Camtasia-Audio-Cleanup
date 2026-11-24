using System.Globalization;
using CamtasiaCleanup.Engine.Planning;

namespace CamtasiaCleanup.Engine.Media;

/// <summary>Raised when the finished preview's video and audio lengths disagree by more than a frame.</summary>
public sealed class PreviewSyncException(string message) : Exception(message);

/// <summary>
/// Renders a quick MP4 of the cleaned result so it can be watched without opening Camtasia.
///
/// Screen recordings (.trec, tscc2) are variable frame rate, and a single ffmpeg filter graph with dozens of trims ran out
/// of memory, so: (1) convert the recording ONCE to constant 30 fps 720p, (2) cut each segment in its own ffmpeg run,
/// (3) join them with the concat demuxer (no re-encode), (4) mux in the cleaned WAV, (5) check the lengths agree.
/// </summary>
public static class PreviewRenderer
{
    public static Task RenderAsync(
        FfmpegTools tools, string recordingPath, EditPlan plan, string cleanedWavPath, string outputPath,
        IProgress<(string Stage, double Fraction)>? progress = null, CancellationToken ct = default) =>
        RenderAsync(tools, recordingPath, [plan], cleanedWavPath, outputPath, progress, ct);

    /// <summary>Renders every clip one after the other. <paramref name="cleanedWavPath"/> holds all the clips' cleaned audio joined in the same order.</summary>
    public static async Task RenderAsync(
        FfmpegTools tools, string recordingPath, IReadOnlyList<EditPlan> plans, string cleanedWavPath, string outputPath,
        IProgress<(string Stage, double Fraction)>? progress = null, CancellationToken ct = default)
    {
        int rate = plans[0].Clip.EditRate;
        var pieces = SourcePieces(plans);
        string work = Path.Combine(Path.GetTempPath(), "CamtasiaCleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            // 1. constant frame rate, 720p
            progress?.Report(("Converting video to constant frame rate…", 0));
            string cfr = Path.Combine(work, "cfr.mp4");
            await FfmpegRunner.RunAsync(tools.FfmpegPath,
                ["-v", "error", "-nostdin", "-y", "-i", recordingPath, "-an",
                 "-vf", $"fps={rate},scale=-2:720,format=yuv420p",
                 "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-g", rate.ToString(CultureInfo.InvariantCulture), "-sc_threshold", "0",
                 cfr], ct: ct);

            // 2. one file per piece
            var listLines = new List<string>();
            for (int i = 0; i < pieces.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(($"Cutting segment {i + 1} of {pieces.Count}…", 0.15 + 0.7 * i / pieces.Count));
                string part = Path.Combine(work, $"part{i:D4}.mp4");
                var (srcFrame, frames) = pieces[i];
                await FfmpegRunner.RunAsync(tools.FfmpegPath,
                    ["-v", "error", "-nostdin", "-y",
                     "-ss", (srcFrame / (double)rate).ToString("0.######", CultureInfo.InvariantCulture), "-i", cfr,
                     "-frames:v", frames.ToString(CultureInfo.InvariantCulture), "-an",
                     "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p", "-r", rate.ToString(CultureInfo.InvariantCulture),
                     "-g", rate.ToString(CultureInfo.InvariantCulture), "-sc_threshold", "0", part], ct: ct);
                listLines.Add($"file '{part.Replace("\\", "/").Replace("'", "'\\''")}'");
            }

            // 3. join
            progress?.Report(("Joining segments…", 0.86));
            string list = Path.Combine(work, "list.txt");
            await File.WriteAllLinesAsync(list, listLines, ct);
            string joined = Path.Combine(work, "joined.mp4");
            await FfmpegRunner.RunAsync(tools.FfmpegPath,
                ["-v", "error", "-nostdin", "-y", "-f", "concat", "-safe", "0", "-i", list, "-c", "copy", joined], ct: ct);

            // 4. add the cleaned audio. No -shortest: a mismatch should be reported, not hidden.
            progress?.Report(("Adding the cleaned audio…", 0.93));
            await FfmpegRunner.RunAsync(tools.FfmpegPath,
                ["-v", "error", "-nostdin", "-y", "-i", joined, "-i", cleanedWavPath, "-map", "0:v:0", "-map", "1:a:0",
                 "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", outputPath], ct: ct);

            // 5. verify
            progress?.Report(("Checking audio and video lengths…", 0.98));
            await VerifySyncAsync(tools, outputPath, rate, ct);
            progress?.Report(("Preview ready", 1));
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The video to render: (first frame in the recording, frame count) per piece, inside the new trim window. Pieces that
    /// are back to back in the recording are merged, so a lightly edited clip needs only a few ffmpeg runs.
    /// </summary>
    public static IReadOnlyList<(int SourceFrame, int Frames)> SourcePieces(EditPlan plan) => SourcePieces([plan]);

    public static IReadOnlyList<(int SourceFrame, int Frames)> SourcePieces(IReadOnlyList<EditPlan> plans)
    {
        var pieces = new List<(int Src, int Frames)>();
        foreach (var plan in plans)
        {
            int winStart = plan.NewMediaStart, winEnd = plan.NewMediaStart + plan.NewMediaDuration;
            foreach (var s in plan.Segments)
            {
                int a = Math.Max(s.NewStart, winStart), b = Math.Min(s.NewStart + s.Length, winEnd);
                if (b <= a) continue;
                int src = s.VideoMediaStart + (a - s.NewStart), n = b - a;
                if (pieces.Count > 0 && pieces[^1].Src + pieces[^1].Frames == src) pieces[^1] = (pieces[^1].Src, pieces[^1].Frames + n);
                else pieces.Add((src, n));
            }
        }
        return pieces;
    }

    /// <summary>Throws <see cref="PreviewSyncException"/> if the video and audio of <paramref name="mp4"/> differ by more than one frame.</summary>
    public static async Task VerifySyncAsync(FfmpegTools tools, string mp4, int frameRate, CancellationToken ct = default)
    {
        var (video, audio) = await StreamDurationsAsync(tools, mp4, ct);
        double frame = 1.0 / frameRate;
        if (Math.Abs(video - audio) > frame + 1e-3)
            throw new PreviewSyncException(
                $"The preview's video ({video:0.000}s) and audio ({audio:0.000}s) lengths differ by more than one frame ({frame * 1000:0} ms).");
    }

    public static async Task<(double Video, double Audio)> StreamDurationsAsync(FfmpegTools tools, string mp4, CancellationToken ct = default)
    {
        string json = await FfmpegRunner.RunForTextAsync(tools.FfprobePath,
            ["-v", "error", "-print_format", "json", "-show_streams", mp4], ct);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        double v = 0, a = 0;
        foreach (var s in doc.RootElement.GetProperty("streams").EnumerateArray())
        {
            string type = s.GetProperty("codec_type").GetString() ?? "";
            if (!s.TryGetProperty("duration", out var d)) continue;
            double dur = double.Parse(d.GetString()!, CultureInfo.InvariantCulture);
            if (type == "video") v = dur; else if (type == "audio") a = dur;
        }
        return (v, a);
    }
}
