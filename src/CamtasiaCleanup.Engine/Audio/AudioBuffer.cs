namespace CamtasiaCleanup.Engine.Audio;

/// <summary>
/// Decoded PCM audio held as float samples in [-1, 1] (int16 / 32768, so 16-bit sources are represented exactly).
/// </summary>
public sealed class AudioBuffer
{
    public AudioBuffer(int sampleRate, float[][] channels)
    {
        if (channels.Length == 0) throw new ArgumentException("At least one channel is required.");
        if (channels.Any(c => c.Length != channels[0].Length)) throw new ArgumentException("All channels must have the same length.");
        SampleRate = sampleRate;
        Channels = channels;
    }

    public int SampleRate { get; }
    public float[][] Channels { get; }
    public int ChannelCount => Channels.Length;
    public int Length => Channels[0].Length;
    public double DurationSeconds => (double)Length / SampleRate;

    public static AudioBuffer Silence(int sampleRate, int channels, int length) =>
        new(sampleRate, Enumerable.Range(0, channels).Select(_ => new float[length]).ToArray());

    /// <summary>Average of all channels, as double (what the reference's <c>x.mean(1)</c> does).</summary>
    public double[] MonoMix()
    {
        var mono = new double[Length];
        foreach (var ch in Channels)
            for (int i = 0; i < mono.Length; i++) mono[i] += ch[i];
        if (ChannelCount > 1)
            for (int i = 0; i < mono.Length; i++) mono[i] /= ChannelCount;
        return mono;
    }

    public AudioBuffer Clone() => new(SampleRate, Channels.Select(c => (float[])c.Clone()).ToArray());

    /// <summary>The buffers joined end to end. They must share a sample rate and channel count.</summary>
    public static AudioBuffer Concat(IReadOnlyList<AudioBuffer> parts)
    {
        if (parts.Count == 0) throw new ArgumentException("Nothing to join.", nameof(parts));
        if (parts.Any(p => p.SampleRate != parts[0].SampleRate || p.ChannelCount != parts[0].ChannelCount))
            throw new ArgumentException("The audio pieces have different formats.", nameof(parts));
        var channels = new float[parts[0].ChannelCount][];
        for (int c = 0; c < channels.Length; c++)
        {
            var dst = new float[parts.Sum(p => p.Length)];
            int o = 0;
            foreach (var p in parts) { Array.Copy(p.Channels[c], 0, dst, o, p.Length); o += p.Length; }
            channels[c] = dst;
        }
        return new AudioBuffer(parts[0].SampleRate, channels);
    }

    /// <summary>Largest absolute sample value over all channels (linear, 0..1).</summary>
    public double PeakLinear()
    {
        float peak = 0;
        foreach (var ch in Channels)
            foreach (var v in ch)
            {
                float a = Math.Abs(v);
                if (a > peak) peak = a;
            }
        return peak;
    }
}
