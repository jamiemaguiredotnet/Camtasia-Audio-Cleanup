using CamtasiaCleanup.Engine.Audio;

namespace CamtasiaCleanup.Tests;

/// <summary>Deterministic synthetic audio for detector and renderer tests.</summary>
internal static class Synth
{
    public const int SampleRate = 44100;

    public static float[] Silence(double seconds, int sr = SampleRate) => new float[(int)Math.Round(seconds * sr)];

    /// <summary>Adds a sine burst with raised-cosine edges (so it has a clean onset like a voiced sound).</summary>
    public static void AddTone(float[] buf, double start, double end, double freq, double amp, double edgeSeconds = 0.01, int sr = SampleRate)
    {
        int a = (int)(start * sr), b = Math.Min(buf.Length, (int)(end * sr)), edge = Math.Max(1, (int)(edgeSeconds * sr));
        for (int i = a; i < b; i++)
        {
            double env = Math.Min(1.0, Math.Min((i - a + 1.0) / edge, (b - i) / (double)edge));
            env = 0.5 - 0.5 * Math.Cos(Math.PI * env);
            buf[i] += (float)(amp * env * Math.Sin(2 * Math.PI * freq * i / sr));
        }
    }

    /// <summary>Adds white noise (seeded) with the given peak amplitude, hard-edged like a click.</summary>
    public static void AddNoise(float[] buf, double start, double end, double amp, int seed = 7, int sr = SampleRate)
    {
        var rng = new Random(seed);
        int a = (int)(start * sr), b = Math.Min(buf.Length, (int)(end * sr));
        for (int i = a; i < b; i++) buf[i] += (float)(amp * (rng.NextDouble() * 2 - 1));
    }

    public static AudioBuffer Mono(float[] samples, int sr = SampleRate) => new(sr, [samples]);

    /// <summary>A ramp whose value is its own sample index (scaled), so a wrongly placed sample is obvious.</summary>
    public static AudioBuffer Ramp(int length, int channels = 1, int sr = SampleRate)
    {
        var ch = new float[channels][];
        for (int c = 0; c < channels; c++)
        {
            ch[c] = new float[length];
            for (int i = 0; i < length; i++) ch[c][i] = (float)((i + 1) / (double)length * (c == 0 ? 1.0 : -1.0));
        }
        return new AudioBuffer(sr, ch);
    }

    public static double RmsDb(ReadOnlySpan<float> x)
    {
        double acc = 0;
        foreach (var v in x) acc += (double)v * v;
        return 20 * Math.Log10(Math.Sqrt(acc / Math.Max(1, x.Length)) + 1e-12);
    }
}
