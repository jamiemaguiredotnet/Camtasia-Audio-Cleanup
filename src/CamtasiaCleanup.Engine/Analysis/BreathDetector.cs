using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Finds inhales: a steady, quiet sound of 200 ms to 1.2 s sitting in a gap between words and ending within 250 ms of the next one. The reference had no
/// rule for them, so their fate was chance: one below -45 dB was muted as noise, a few hundred ms of one was cut up by the
/// click detector, and a louder one was kept as speech. A breath is sometimes wanted (it keeps the narration human) and
/// sometimes not, and only a person can tell, so they are found here on the untouched audio, protected from every automatic
/// removal and listed as CHECK rows that stay in unless the user ticks them.
///
/// Like <see cref="SwallowDetector"/> it never looks inside speech: a margin around every speech event is off limits.
/// </summary>
public static class BreathDetector
{
    public static List<ClickIsland> Detect(double[] mono, int sampleRate, IReadOnlyList<SoundEvent> speech)
    {
        var result = new List<ClickIsland>();
        int hop = (int)(sampleRate * DetectionRules.FrameHopSeconds), win = (int)(sampleRate * DetectionRules.FrameWindowSeconds);
        if (mono.Length < win + hop) return result;

        var hp = SosFilter.HighPass(4, DetectionRules.HighPassHz, sampleRate).Filter(mono);
        var rms = FramedRms.HannFramesDb(hp, hop, win);
        int n = rms.Length;

        double window = DetectionRules.FrameWindowSeconds, guard = DetectionRules.SwallowGuardSeconds;
        var off = new bool[n];
        foreach (var e in speech)
        {
            int from = Math.Max(0, (int)Math.Floor((e.Start - guard - window) / DetectionRules.FrameHopSeconds));
            int to = Math.Min(n - 1, (int)Math.Ceiling((e.End + window + guard) / DetectionRules.FrameHopSeconds));
            for (int i = from; i <= to; i++) off[i] = true;
        }

        // Runs of gap frames above the floor; dips shorter than 30 ms do not split a breath.
        var runs = new List<(int A, int B)>();
        for (int i = 0; i < n;)
        {
            if (off[i] || rms[i] <= DetectionRules.BreathFloorDb) { i++; continue; }
            int j = i;
            while (j < n && !off[j] && rms[j] > DetectionRules.BreathFloorDb) j++;
            if (runs.Count > 0 && i - runs[^1].B <= DetectionRules.SwallowJoinFrames && !AnyOff(off, runs[^1].B, i))
                runs[^1] = (runs[^1].A, j);
            else runs.Add((i, j));
            i = j;
        }

        foreach (var (a, b) in runs)
        {
            int sampleStart = a * hop, sampleEnd = Math.Min(mono.Length, (b - 1) * hop + win);
            double seconds = (double)(sampleEnd - sampleStart) / sampleRate;
            if (seconds < DetectionRules.BreathMinSeconds || seconds > DetectionRules.BreathMaxSeconds) continue;
            double peak = double.NegativeInfinity;
            for (int i = a; i < b; i++) peak = Math.Max(peak, rms[i]);
            if (peak > DetectionRules.BreathMaxPeakDb) continue;
            double start = FramedRms.IndexToSeconds(a, hop, sampleRate), end = (double)sampleEnd / sampleRate;
            double after = DistanceMs(speech, end, before: false);
            if (after > DetectionRules.BreathMaxLeadSeconds * 1000.0) continue;         // not just before a word (9999: no next word at all)

            result.Add(new ClickIsland(start, end, seconds * 1000.0, peak,
                DistanceMs(speech, start, before: true), after, sampleStart, sampleEnd));
        }
        return result;
    }

    private static bool AnyOff(bool[] off, int from, int to)
    {
        for (int i = from; i < to; i++) if (off[i]) return true;
        return false;
    }

    /// <summary>Milliseconds from <paramref name="t"/> back to the end of the previous word, or on to the start of the next (9999 if none: the cache cannot store NaN or infinity).</summary>
    private static double DistanceMs(IReadOnlyList<SoundEvent> speech, double t, bool before)
    {
        double best = 9999;
        foreach (var e in speech)
        {
            double d = before ? t - e.End : e.Start - t;
            if (d >= 0 && d * 1000 < best) best = d * 1000;
        }
        return best;
    }
}
