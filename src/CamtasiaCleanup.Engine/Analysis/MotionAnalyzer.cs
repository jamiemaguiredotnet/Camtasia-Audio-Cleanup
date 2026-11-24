namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Screen-change detection from greyscale frames (10 fps, 480 px wide). A frame is "moving" when more than 0.3 % of its
/// pixels changed by more than 12 grey levels since the previous frame.
/// </summary>
public static class MotionAnalyzer
{
    /// <summary>Percentage (0-100) of pixels whose value differs by more than <paramref name="levels"/>.</summary>
    public static float ChangedPercent(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, int levels = DetectionRules.MotionLevels)
    {
        if (previous.Length != current.Length) throw new ArgumentException("Frames must be the same size.");
        int changed = 0;
        for (int i = 0; i < current.Length; i++)
            if (Math.Abs(current[i] - previous[i]) > levels) changed++;
        return (float)(changed * 100.0 / current.Length);
    }

    /// <summary>Reads back-to-back raw greyscale frames from a stream (e.g. ffmpeg's stdout). Frame 0 reads as 0 % change.</summary>
    public static async Task<MotionAnalysis> FromRawFramesAsync(
        Stream raw, int width, int height, IProgress<double>? progress = null, double? expectedFrames = null, CancellationToken ct = default)
    {
        int size = width * height;
        var prev = new byte[size];
        var cur = new byte[size];
        var percents = new List<float>();
        bool first = true;

        while (await ReadFullAsync(raw, cur, ct))
        {
            percents.Add(first ? 0f : ChangedPercent(prev, cur));
            first = false;
            (prev, cur) = (cur, prev);
            if (expectedFrames is > 0 && percents.Count % 50 == 0) progress?.Report(Math.Min(1.0, percents.Count / expectedFrames.Value));
        }
        progress?.Report(1.0);
        return new MotionAnalysis { Percent = percents.ToArray() };
    }

    private static async Task<bool> ReadFullAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        int got = 0;
        while (got < buffer.Length)
        {
            int n = await s.ReadAsync(buffer.AsMemory(got), ct);
            if (n == 0) return false;               // a partial trailing frame is dropped
            got += n;
        }
        return true;
    }
}
