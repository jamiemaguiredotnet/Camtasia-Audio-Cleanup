using CamtasiaCleanup.Engine.Rendering;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Stretches where the narration (microphone) stream holds a quieter copy of the sound the clip itself plays (a file played
/// through the speakers while recording): the microphone picked it up, so it is heard twice, a fraction of a second apart. NOT in
/// the reference. Only possible when the clip has both streams (<see cref="HeardAudio.Stems"/>).
///
/// A stretch qualifies when the system stream is audible, its loudness envelope matches the narration's at some lag within one
/// second (a copy, not a coincidence), and, block by block, the narration is well below the system stream (if the narrator speaks
/// over the file the narration is about as loud as it, so that block is left alone).
/// </summary>
public static class BleedDetector
{
    private const int Step = 100;                     // envelope steps per second (10 ms)
    private const int BlockSteps = 10;                // 100 ms blocks
    private const int MaxLagSteps = 100;              // +-1 s

    public static List<BleedSpan> Find(HeardAudio heard)
    {
        var spans = new List<BleedSpan>();
        if (heard.Stems is not { Count: > 1 } stems) return spans;
        var systemStem = stems.FirstOrDefault(s => s.Name == HeardStem.SystemName);
        var narrationStem = stems.FirstOrDefault(s => s.Name == HeardStem.NarrationName);
        if (systemStem is null || narrationStem is null) return spans;

        int sr = heard.Audio.SampleRate;
        var sys = Envelope(systemStem.Audio.MonoMix(), sr);
        var nar = Envelope(narrationStem.Audio.MonoMix(), sr);
        int n = Math.Min(sys.Length, nar.Length);
        double Db(double rms) => 20 * Math.Log10(rms + 1e-9);

        // Runs of audible system sound (a file that is playing has gaps of up to half a second), at least a second long.
        var runs = new List<(int A, int B)>();
        int i = 0;
        while (i < n)
        {
            if (Db(sys[i]) <= DetectionRules.BleedSystemAudibleDb) { i++; continue; }
            int a = i, last = i;
            for (int j = i; j < n && j - last <= DetectionRules.BleedRunGapSteps; j++)
                if (Db(sys[j]) > DetectionRules.BleedSystemAudibleDb) last = j;
            runs.Add((a, last + 1));
            i = last + 1;
        }

        foreach (var (a, b) in runs)
        {
            if (b - a < DetectionRules.BleedMinRunSteps) continue;
            var (lag, corr) = BestLag(sys, nar, a, b, n);
            if (corr < DetectionRules.BleedMinCorrelation) continue;

            var blocks = new List<(int Start, double SysDb, double NarDb)>();
            for (int k = a; k + BlockSteps <= b; k += BlockSteps)
            {
                double s = Db(Rms(sys, k, k + BlockSteps)), v = Db(Rms(nar, k + lag, k + lag + BlockSteps));
                if (s > DetectionRules.BleedSystemAudibleDb && v <= s - DetectionRules.BleedBelowDb) blocks.Add((k, s, v));
            }

            // Join blocks that are close together; ignore anything shorter than half a second.
            for (int p = 0; p < blocks.Count;)
            {
                int q = p;
                while (q + 1 < blocks.Count && blocks[q + 1].Start - (blocks[q].Start + BlockSteps) <= DetectionRules.BleedJoinSteps) q++;
                int steps = blocks[q].Start + BlockSteps - blocks[p].Start;
                if (steps >= DetectionRules.BleedMinSpanSteps)
                {
                    var used = blocks.Skip(p).Take(q - p + 1).ToList();
                    double start = Math.Max(0, (blocks[p].Start + lag) / (double)Step);
                    double end = (blocks[q].Start + BlockSteps + lag) / (double)Step;
                    spans.Add(new BleedSpan(start, end, used.Average(x => x.SysDb), used.Average(x => x.NarDb), corr, lag * 1000.0 / Step));
                }
                p = q + 1;
            }
        }
        return spans;
    }

    private static double[] Envelope(double[] x, int sr)
    {
        int step = sr / Step, count = x.Length / step;
        var e = new double[count];
        for (int k = 0; k < count; k++)
        {
            double acc = 0;
            for (int j = k * step; j < (k + 1) * step; j++) acc += x[j] * x[j];
            e[k] = Math.Sqrt(acc / step);
        }
        return e;
    }

    private static double Rms(double[] e, int from, int to)
    {
        double acc = 0; int c = 0;
        for (int k = Math.Max(0, from); k < Math.Min(e.Length, to); k++) { acc += e[k] * e[k]; c++; }
        return c == 0 ? 0 : Math.Sqrt(acc / c);
    }

    /// <summary>The shift (in 10 ms steps, within one second) at which the narration's loudness envelope follows the system's best, and how well (-1..1).</summary>
    private static (int Lag, double Corr) BestLag(double[] sys, double[] nar, int a, int b, int n)
    {
        int best = 0; double bestCorr = -1;
        for (int lag = -MaxLagSteps; lag <= MaxLagSteps; lag++)
        {
            int from = Math.Max(a, -lag), to = Math.Min(b, n - lag);
            if (to - from < 50) continue;
            double ms = 0, mn = 0; int c = to - from;
            for (int k = from; k < to; k++) { ms += sys[k]; mn += nar[k + lag]; }
            ms /= c; mn /= c;
            double sxy = 0, sxx = 0, syy = 0;
            for (int k = from; k < to; k++) { double x = sys[k] - ms, y = nar[k + lag] - mn; sxy += x * y; sxx += x * x; syy += y * y; }
            double corr = sxy / Math.Sqrt(sxx * syy + 1e-30);
            if (corr > bestCorr) { bestCorr = corr; best = lag; }
        }
        return (best, bestCorr);
    }
}
