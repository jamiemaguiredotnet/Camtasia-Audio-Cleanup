namespace CamtasiaCleanup.Engine.Audio;

/// <summary>
/// Min/max sample values per bucket, computed once so the timeline never has to draw from raw samples. Coarser levels
/// are derived by merging neighbouring buckets.
/// </summary>
public sealed class WaveformPeaks
{
    public WaveformPeaks(int sampleRate, int samplesPerBucket, float[] min, float[] max)
    {
        if (min.Length != max.Length) throw new ArgumentException("min and max must be the same length.");
        SampleRate = sampleRate;
        SamplesPerBucket = samplesPerBucket;
        Min = min;
        Max = max;
    }

    public int SampleRate { get; }
    public int SamplesPerBucket { get; }
    public float[] Min { get; }
    public float[] Max { get; }

    public int Count => Min.Length;
    public double BucketSeconds => (double)SamplesPerBucket / SampleRate;
    public double DurationSeconds => Count * BucketSeconds;

    public static WaveformPeaks Build(AudioBuffer audio, int samplesPerBucket = 64)
    {
        int n = (audio.Length + samplesPerBucket - 1) / samplesPerBucket;
        var min = new float[n];
        var max = new float[n];
        for (int b = 0; b < n; b++)
        {
            int from = b * samplesPerBucket, to = Math.Min(audio.Length, from + samplesPerBucket);
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var ch in audio.Channels)
                for (int i = from; i < to; i++)
                {
                    float v = ch[i];
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
            min[b] = lo; max[b] = hi;
        }
        return new WaveformPeaks(audio.SampleRate, samplesPerBucket, min, max);
    }

    /// <summary>Merges every <paramref name="factor"/> buckets into one (min of mins, max of maxes).</summary>
    public WaveformPeaks Reduce(int factor)
    {
        if (factor <= 1) return this;
        int n = (Count + factor - 1) / factor;
        var min = new float[n];
        var max = new float[n];
        for (int b = 0; b < n; b++)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = b * factor; i < Math.Min(Count, (b + 1) * factor); i++)
            {
                if (Min[i] < lo) lo = Min[i];
                if (Max[i] > hi) hi = Max[i];
            }
            min[b] = lo; max[b] = hi;
        }
        return new WaveformPeaks(SampleRate, SamplesPerBucket * factor, min, max);
    }

    /// <summary>Peak range over [startSeconds, endSeconds), or null if empty.</summary>
    public (float Min, float Max)? Range(double startSeconds, double endSeconds)
    {
        int a = Math.Max(0, (int)Math.Floor(startSeconds / BucketSeconds)), b = Math.Min(Count, (int)Math.Ceiling(endSeconds / BucketSeconds));
        if (b <= a) return null;
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = a; i < b; i++)
        {
            if (Min[i] < lo) lo = Min[i];
            if (Max[i] > hi) hi = Max[i];
        }
        return (lo, hi);
    }

    // ---- compact binary form (16-bit quantised: plenty for drawing) ---------------------------------------------

    public void Write(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(SampleRate); w.Write(SamplesPerBucket); w.Write(Count);
        foreach (var v in Min) w.Write((short)Math.Clamp(Math.Round(v * 32767.0), -32768, 32767));
        foreach (var v in Max) w.Write((short)Math.Clamp(Math.Round(v * 32767.0), -32768, 32767));
    }

    public static WaveformPeaks Read(Stream stream)
    {
        using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        int sr = r.ReadInt32(), spb = r.ReadInt32(), n = r.ReadInt32();
        if (n < 0 || n > 200_000_000) throw new InvalidDataException("Corrupt peaks file.");
        var min = new float[n];
        var max = new float[n];
        for (int i = 0; i < n; i++) min[i] = r.ReadInt16() / 32767f;
        for (int i = 0; i < n; i++) max[i] = r.ReadInt16() / 32767f;
        return new WaveformPeaks(sr, spb, min, max);
    }
}
