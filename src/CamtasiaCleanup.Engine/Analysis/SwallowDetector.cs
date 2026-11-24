using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Finds the quiet leftovers between words: swallows, throat noises, the tail of a lip smack. They sit below the
/// -60 dB "active" threshold or just clear of speech, so neither the pause logic, the quiet-noise mutes nor the
/// declicker (clicks up to 150 ms) ever sees them, yet they are audible in the silence of a cleaned recording.
///
/// Run it on audio from which the mutes and clicks have already been removed, so it reports only what would still be
/// heard. It never looks inside speech: a margin around every speech event is off limits, and a bump must be a clear
/// step above the gap's own noise floor, between 50 ms and 2 s long. Each is reported with its level so the plan can apply the user's sensitivity.
/// </summary>
public static class SwallowDetector
{
    public static List<ClickIsland> Detect(double[] mono, int sampleRate, IReadOnlyList<SoundEvent> speech)
    {
        var result = new List<ClickIsland>();
        int hop = (int)(sampleRate * DetectionRules.FrameHopSeconds), win = (int)(sampleRate * DetectionRules.FrameWindowSeconds);
        if (mono.Length < win + hop) return result;

        var hp = SosFilter.HighPass(4, DetectionRules.HighPassHz, sampleRate).Filter(mono);
        var rms = FramedRms.HannFramesDb(hp, hop, win);
        int n = rms.Length;

        // Frames whose 30 ms window touches speech (or its guard) are off limits.
        double window = DetectionRules.FrameWindowSeconds, guard = DetectionRules.SwallowGuardSeconds;
        var off = new bool[n];
        foreach (var e in speech)
        {
            int from = Math.Max(0, (int)Math.Floor((e.Start - guard - window) / DetectionRules.FrameHopSeconds));
            int to = Math.Min(n - 1, (int)Math.Ceiling((e.End + window + guard) / DetectionRules.FrameHopSeconds));
            for (int i = from; i <= to; i++) off[i] = true;
        }

        var gap = new List<double>();
        for (int i = 0; i < n; i++) if (!off[i]) gap.Add(rms[i]);
        if (gap.Count == 0) return result;
        gap.Sort();
        double threshold = Math.Max(DetectionRules.SwallowFloorDb, gap[gap.Count / 2] + DetectionRules.SwallowAboveFloorDb);

        // Runs of loud-enough gap frames; dips shorter than 30 ms do not split a bump.
        var runs = new List<(int A, int B)>();
        for (int i = 0; i < n;)
        {
            if (off[i] || rms[i] <= threshold) { i++; continue; }
            int j = i;
            while (j < n && !off[j] && rms[j] > threshold) j++;
            if (runs.Count > 0 && i - runs[^1].B <= DetectionRules.SwallowJoinFrames && NoneOff(off, runs[^1].B, i))
                runs[^1] = (runs[^1].A, j);
            else runs.Add((i, j));
            i = j;
        }

        foreach (var (a, b) in runs)
        {
            double seconds = (b - a) * DetectionRules.FrameHopSeconds;
            if (seconds < DetectionRules.SwallowMinSeconds || seconds > DetectionRules.SwallowMaxSeconds) continue;
            double peak = double.NegativeInfinity;
            for (int i = a; i < b; i++) peak = Math.Max(peak, rms[i]);
            // Every bump above the floor is kept (with its level); the user's sensitivity setting chooses among them at plan time.

            int sampleStart = a * hop, sampleEnd = Math.Min(mono.Length, (b - 1) * hop + win);
            double before = DistanceMs(speech, (double)sampleStart / sampleRate, before: true);
            double after = DistanceMs(speech, (double)sampleEnd / sampleRate, before: false);
            result.Add(new ClickIsland(
                FramedRms.IndexToSeconds(a, hop, sampleRate), (double)sampleEnd / sampleRate,
                (sampleEnd - sampleStart) * 1000.0 / sampleRate, peak, before, after, sampleStart, sampleEnd));
        }
        return result;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Swallows stuck to the edge of a word
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>A swallow found attached to the start or end of a speech event, with the numbers that qualified it.</summary>
    public sealed record EdgeSwallow(ClickIsland Island, bool AtEnd, double ValleyDb, double BumpDb, double EventPeakDb, double HighMinusLowDb, double Voicing);

    /// <summary>
    /// A swallow right after (or before) a word is separated from it by a dip of only a few tens of milliseconds, which
    /// the 60 ms merge rule treats as part of the word, so neither the gap rule nor the declicker ever sees it. It has a
    /// distinct signature: a clear dip (at least 12 dB) and then a quiet re-rise (at least 10 dB below the word's peak;
    /// the user's setting chooses how far below, default 18 dB), low-frequency (little above 2 kHz), within 300 ms of the
    /// word's edge. Of the possible dips the one nearest the edge is used, so a looser setting never reaches deeper into the word. Word-final bursts and fricatives
    /// (t, s, f, k) are high-frequency and fail the spectral test, and a word's own steady decay has no dip.
    /// Only the part from the dip outwards is removed; the word itself is never touched.
    /// </summary>
    public static List<EdgeSwallow> DetectAtWordEdges(double[] mono, int sampleRate, IReadOnlyList<SoundEvent> speech)
    {
        var found = new List<EdgeSwallow>();
        int h = sampleRate / 200, w = sampleRate / 100;                               // 5 ms steps, 10 ms windows
        if (mono.Length < w * 4) return found;
        var hp = SosFilter.HighPass(4, DetectionRules.HighPassHz, sampleRate).Filter(mono);
        int nb = (mono.Length - w) / h + 1;
        var level = new double[nb];
        for (int k = 0; k < nb; k++)
        {
            double acc = 0;
            for (int i = k * h; i < k * h + w; i++) acc += hp[i] * hp[i];
            level[k] = Math.Max(-120, 20 * Math.Log10(Math.Sqrt(acc / w) + 1e-9));
        }
        int Block(double seconds) => Math.Clamp((int)Math.Round(seconds * sampleRate / h), 0, nb - 1);
        double Seconds(int block) => (double)block * h / sampleRate;

        for (int e = 0; e < speech.Count; e++)
        {
            var ev = speech[e];
            double evStart = ev.Start - 0.01, evEnd = ev.End + 0.02;                  // where the sound really begins and ends
            double prevEnd = e > 0 ? speech[e - 1].End + 0.05 : 0;                      // 30 ms window + 20 ms clear of the previous word
            double nextStart = e + 1 < speech.Count ? speech[e + 1].Start - 0.03 : (double)mono.Length / sampleRate;   // 20 ms clear of the next word
            const double MaxSpan = 0.30, Rise = 12, Audible = -65, Context = 0.10;
            double Quieter = DetectionRules.EdgeLoosestDropDb;

            // ---- tail: the dip nearest the end (within 300 ms) with a quiet bump after it ----
            for (int v = Block(evEnd + 0.02); v >= Block(Math.Max(ev.Start + 0.05, evEnd - MaxSpan)); v--)
            {
                if (!IsLocalMin(level, v)) continue;
                int b0 = Math.Max(0, v - (int)(Context * sampleRate / h));
                double before = Max(level, b0, v - 1);
                double bumpEndT = Math.Min(evEnd + 0.045, nextStart);
                double bump = Max(level, v + 1, Block(bumpEndT));
                if (before < level[v] + Rise || bump < level[v] + Rise || bump > ev.PeakDb - Quieter || bump < Audible) continue;
                int s0 = v * h, s1 = Math.Min(mono.Length, (int)(bumpEndT * sampleRate));
                if (s1 - s0 < sampleRate / 50) continue;
                var (hiLow, voicing) = Describe(mono, sampleRate, s0, s1);
                // A high-frequency bump that begins well inside the word's own event is the end of the word: the "ks" of "six", a
                // final "t" or "s" (a short closure, then a quiet burst). Only one at the very edge of the event, or after it, can be
                // a lip smack. Low-frequency ones (a gulp) are not word endings, so they are handled either way.
                if (hiLow > -10 && s0 < (ev.End - DetectionRules.EdgeWordTailSeconds) * sampleRate) break;
                found.Add(new EdgeSwallow(Island(s0, s1, bump, sampleRate, 0, 0, ev.PeakDb - bump) with { Review = hiLow > -10 }, true, level[v], bump, ev.PeakDb, hiLow, voicing));
                break;                                                                 // the outermost dip: never reaches deeper into the word than it must
            }

            // ---- head: the dip nearest the start (within 300 ms) with a quiet bump before it ----
            for (int v = Block(evStart + 0.02); v <= Block(Math.Min(ev.End - 0.05, evStart + MaxSpan)); v++)
            {
                if (!IsLocalMin(level, v)) continue;
                int b1 = Math.Min(nb - 1, v + (int)(Context * sampleRate / h));
                double after = Max(level, v + 1, b1);
                double bumpStartT = Math.Max(evStart - 0.045, prevEnd);
                double bump = Max(level, Block(bumpStartT), v - 1);
                if (after < level[v] + Rise || bump < level[v] + Rise || bump > ev.PeakDb - Quieter || bump < Audible) continue;
                int s0 = Math.Max(0, (int)(bumpStartT * sampleRate)), s1 = v * h + w;
                if (s1 - s0 < sampleRate / 50) continue;
                var (hiLow, voicing) = Describe(mono, sampleRate, s0, s1);
                found.Add(new EdgeSwallow(Island(s0, s1, bump, sampleRate, 0, 0, ev.PeakDb - bump) with { Review = hiLow > -10 }, false, level[v], bump, ev.PeakDb, hiLow, voicing));
                break;
            }
        }
        return found;
    }

    private static bool IsLocalMin(double[] level, int v)
    {
        for (int d = -2; d <= 2; d++)
        {
            int k = v + d;
            if (d != 0 && k >= 0 && k < level.Length && level[k] < level[v]) return false;
        }
        return true;
    }

    private static double Max(double[] level, int from, int to)
    {
        double m = double.NegativeInfinity;
        for (int k = Math.Max(0, from); k <= Math.Min(level.Length - 1, to); k++) m = Math.Max(m, level[k]);
        return m;
    }

    private static ClickIsland Island(int s0, int s1, double peak, int sr, double before, double after, double? belowWord = null) =>
        new((double)s0 / sr, (double)s1 / sr, (s1 - s0) * 1000.0 / sr, peak, before, after, s0, s1) { BelowWordDb = belowWord };

    /// <summary>Energy above 2 kHz minus energy in 100-1000 Hz (dB), and how pitched the stretch is (0 = noise, 1 = vowel).</summary>
    internal static (double HighMinusLowDb, double Voicing) Describe(double[] mono, int sr, int s0, int s1)
    {
        int n = s1 - s0, fft = 1;
        while (fft < n) fft <<= 1;
        var buf = new System.Numerics.Complex[fft];
        for (int i = 0; i < n; i++) buf[i] = mono[s0 + i];
        FftSharp.FFT.Forward(buf);
        double lo = 1e-18, hi = 1e-18;
        for (int i = 1; i < fft / 2; i++)
        {
            double f = (double)i * sr / fft, p = buf[i].Real * buf[i].Real + buf[i].Imaginary * buf[i].Imaginary;
            if (f >= 100 && f <= 1000) lo += p; else if (f > 2000) hi += p;
        }
        return (10 * Math.Log10(hi / lo), CheckDetector.Voicing(mono, sr, (double)s0 / sr, (double)s1 / sr));
    }

    private static bool NoneOff(bool[] off, int from, int to)
    {
        for (int i = from; i < to; i++) if (off[i]) return false;
        return true;
    }

    /// <summary>Milliseconds from <paramref name="t"/> to the nearest speech event on the given side (9999 if none).</summary>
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
