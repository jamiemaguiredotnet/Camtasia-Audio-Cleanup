using System.Globalization;
using System.Text.Json;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;

namespace CamtasiaCleanup.Engine.Media;

public sealed record MediaInfo(
    double DurationSeconds,
    int? VideoWidth, int? VideoHeight, double? VideoFps,
    int? AudioSampleRate, int? AudioChannels, int AudioStreamCount)
{
    /// <summary>Sample rate and channel count of every audio stream, in stream order (the first is also in <see cref="AudioSampleRate"/>).</summary>
    public IReadOnlyList<(int Rate, int Channels)> AudioStreams { get; init; } = [];
}

/// <summary>Reads recordings through ffmpeg: raw PCM and raw greyscale frames come straight off the stdout pipe.</summary>
public static class MediaDecoder
{
    public static async Task<MediaInfo> ProbeAsync(FfmpegTools tools, string path, CancellationToken ct = default)
    {
        string json = await FfmpegRunner.RunForTextAsync(tools.FfprobePath,
            ["-v", "error", "-print_format", "json", "-show_streams", "-show_format", path], ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        double duration = 0;
        if (root.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var d)) duration = ParseDouble(d);

        int? w = null, h = null, sr = null, ch = null;
        double? fps = null;
        int audioStreams = 0;
        var streamFormats = new List<(int, int)>();
        bool haveVideo = false, haveAudio = false;
        foreach (var s in root.GetProperty("streams").EnumerateArray())
        {
            string type = s.TryGetProperty("codec_type", out var t) ? t.GetString() ?? "" : "";
            if (type == "video" && !haveVideo)
            {
                haveVideo = true;
                w = s.TryGetProperty("width", out var ww) ? ww.GetInt32() : null;
                h = s.TryGetProperty("height", out var hh) ? hh.GetInt32() : null;
                fps = s.TryGetProperty("avg_frame_rate", out var f) ? ParseRatio(f.GetString()) : null;
                if (duration <= 0 && s.TryGetProperty("duration", out var vd)) duration = ParseDouble(vd);
            }
            else if (type == "audio")
            {
                audioStreams++;
                streamFormats.Add((
                    s.TryGetProperty("sample_rate", out var sr0) && int.TryParse(sr0.GetString(), CultureInfo.InvariantCulture, out var rate0) ? rate0 : 44100,
                    s.TryGetProperty("channels", out var ch0) ? ch0.GetInt32() : 2));
                if (!haveAudio)
                {
                    haveAudio = true;
                    sr = s.TryGetProperty("sample_rate", out var r) ? int.Parse(r.GetString()!, CultureInfo.InvariantCulture) : null;
                    ch = s.TryGetProperty("channels", out var c) ? c.GetInt32() : null;
                }
            }
        }
        return new MediaInfo(duration, w, h, fps, sr, ch, audioStreams) { AudioStreams = streamFormats };
    }

    /// <summary>
    /// Decodes an audio stream (the first unless <paramref name="audioStream"/> says otherwise) to float samples at its native rate
    /// and channel count. A stream number the recording does not have falls back to the first.
    /// </summary>
    public static async Task<AudioBuffer> DecodeAudioAsync(
        FfmpegTools tools, string path, MediaInfo info, IProgress<double>? progress = null, CancellationToken ct = default, int audioStream = 0)
    {
        if (audioStream < 0 || audioStream >= Math.Max(1, info.AudioStreamCount)) audioStream = 0;
        int sr = info.AudioSampleRate ?? throw new InvalidOperationException("The recording has no audio track.");
        int channels = info.AudioChannels ?? 2;
        if (audioStream < info.AudioStreams.Count) (sr, channels) = info.AudioStreams[audioStream];

        var ms = new MemoryStream(capacity: (int)Math.Min(int.MaxValue / 2, (long)(info.DurationSeconds * sr * channels * 2) + 1_000_000));
        long expected = (long)(info.DurationSeconds * sr * channels * 2);
        await FfmpegRunner.RunAsync(tools.FfmpegPath,
            ["-v", "error", "-nostdin", "-i", path, "-vn", "-map", $"0:a:{audioStream}", "-f", "s16le", "-acodec", "pcm_s16le", "-"],
            async stdout =>
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = await stdout.ReadAsync(buffer, ct)) > 0)
                {
                    ms.Write(buffer, 0, n);
                    if (expected > 0) progress?.Report(Math.Min(1.0, (double)ms.Length / expected));
                }
            }, ct);
        progress?.Report(1.0);
        return WavIo.FromS16Interleaved(ms.GetBuffer().AsSpan(0, (int)ms.Length), sr, channels);
    }

    /// <summary>The video size used for motion detection: 480 px wide, height from the aspect ratio, rounded to even.</summary>
    public static (int Width, int Height) MotionFrameSize(int videoWidth, int videoHeight)
    {
        int h = (int)Math.Round(DetectionRules.MotionWidth * (double)videoHeight / videoWidth / 2.0) * 2;
        return (DetectionRules.MotionWidth, Math.Max(2, h));
    }

    /// <summary>
    /// Decodes the video at 10 fps, 480 px wide, greyscale, and measures how much of the screen changes between frames.
    /// Variable-frame-rate recordings are resampled by the fps filter, so each value covers a fixed 0.1 s.
    /// </summary>
    public static async Task<MotionAnalysis> AnalyzeMotionAsync(
        FfmpegTools tools, string path, MediaInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (info.VideoWidth is null || info.VideoHeight is null) throw new InvalidOperationException("The recording has no video track.");
        var (w, h) = MotionFrameSize(info.VideoWidth.Value, info.VideoHeight.Value);

        MotionAnalysis? result = null;
        await FfmpegRunner.RunAsync(tools.FfmpegPath,
            ["-v", "error", "-nostdin", "-i", path, "-an",
             "-vf", $"fps={MotionAnalysis.Fps},scale={w}:{h},format=gray",
             "-f", "rawvideo", "-pix_fmt", "gray", "-"],
            async stdout => result = await MotionAnalyzer.FromRawFramesAsync(stdout, w, h, progress, info.DurationSeconds * MotionAnalysis.Fps, ct),
            ct);
        return result ?? new MotionAnalysis();
    }

    private static double ParseDouble(JsonElement e) =>
        e.ValueKind == JsonValueKind.Number ? e.GetDouble() : double.Parse(e.GetString() ?? "0", CultureInfo.InvariantCulture);

    private static double? ParseRatio(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        var parts = s.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var n) &&
            double.TryParse(parts[1], CultureInfo.InvariantCulture, out var d) && d != 0) return n / d;
        return double.TryParse(s, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
