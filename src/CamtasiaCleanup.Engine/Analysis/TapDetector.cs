using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Finds mouse clicks and keyboard taps: sharp, loud, short sounds that sit alone in quiet, such as a mouse button or a
/// run of mechanical-keyboard keystrokes during a pause. NOT in the reference, which only looked for quiet mouth noise (a
/// click of -19 dB is "speech" to it, so it stayed in the cleaned file).
///
/// What separates a tap from a word: it jumps by 20 dB or more within about 10 ms and dies away again within 80 ms (a
/// vowel stays up for 100 ms or more), it is not pitched, and it is surrounded by quiet. A run of keystrokes less than
/// 150 ms apart is treated as one group, which must be isolated as a whole. Anything that does not meet every test is left alone.
/// </summary>
public static class TapDetector
{
    public static List<ClickIsland> Detect(double[] mono, int sampleRate, double maxVoicing = DetectionRules.TapMaxVoicing, Action<string>? trace = null)
    {
        int hop = ClickDetector.EnvelopeHop(sampleRate);
        var result = new List<ClickIsland>();
        if (mono.Length < 40 * hop) return result;

        var env = FramedRms.BlocksDb(mono, hop);
        int n = env.Length;
        double blockSeconds = (double)hop / sampleRate;
        int decayBlocks = (int)Math.Round(DetectionRules.TapDecaySeconds / blockSeconds);
        int groupBlocks = (int)Math.Round(DetectionRules.TapGroupGapSeconds / blockSeconds);
        int quietBlocks = (int)Math.Round(DetectionRules.TapQuietSeconds / blockSeconds);
        int maxBlocks = (int)Math.Round(DetectionRules.TapMaxGroupSeconds / blockSeconds);

        // ---- single keystrokes / clicks: a sharp rise and a quick fall -----------------------------------------
        var impulses = new List<int>();
        for (int p = 5; p < n - 1; p++)
        {
            if (env[p] < DetectionRules.TapMinPeakDb) continue;
            bool top = true;
            for (int q = Math.Max(0, p - 3); q <= Math.Min(n - 1, p + 3) && top; q++)
                if (env[q] > env[p] || (env[q] == env[p] && q < p)) top = false;
            if (!top) continue;

            double floor = double.MaxValue;
            for (int q = p - 5; q < p; q++) floor = Math.Min(floor, env[q]);
            if (env[p] - floor < DetectionRules.TapMinRiseDb) continue;

            double lowest = double.MaxValue;
            for (int q = p + 1; q <= Math.Min(n - 1, p + decayBlocks); q++) lowest = Math.Min(lowest, env[q]);
            if (lowest > env[p] - DetectionRules.TapDecayDb) continue;                 // does not die away: a sustained sound
            impulses.Add(p);
        }

        // ---- groups of impulses, each judged as a whole ------------------------------------------------------------
        // Typing is often 150-250 ms between keys, so impulses up to TapGroupGapSeconds apart are tried as one group first.
        // If that group is not isolated (a word starts right after the last key, say), the keys are tried again in tighter
        // groups (TapTightGapSeconds apart) so a lone click next to something else is still judged on its own.
        int tightBlocks = (int)Math.Round(DetectionRules.TapTightGapSeconds / blockSeconds);
        for (int i = 0; i < impulses.Count;)
        {
            int j = i;
            while (j + 1 < impulses.Count && impulses[j + 1] - impulses[j] <= groupBlocks) j++;
            int lo = i, hi = j;
            i = j + 1;

            if (Judge(impulses[lo], impulses[hi], hi - lo + 1)) continue;
            for (int k = lo; k <= hi;)                                              // fall back to tight groups
            {
                int m = k;
                while (m + 1 <= hi && impulses[m + 1] - impulses[m] <= tightBlocks) m++;
                bool wholeAgain = k == lo && m == hi;
                if (!wholeAgain) Judge(impulses[k], impulses[m], m - k + 1);
                k = m + 1;
            }
        }

        bool Judge(int first, int last, int keys)
        {
            double peak = double.MinValue;
            for (int k = first; k <= last; k++) peak = Math.Max(peak, env[k]);

            // "Quiet" for this group: below the tail of a keystroke, above room noise. The group ends where it falls to quiet.
            double quiet = Math.Max(Math.Min(peak - 25, -50), DetectionRules.TapQuietFloorDb);

            int a = first;
            while (a > 0 && env[a - 1] > env[first] - DetectionRules.TapMinRiseDb && first - a < 10) a--;   // back to where the rise began
            int b = last;
            while (b < n - 1 && env[b] > quiet && b - last < 100) b++;                 // out to the end of the decay
            string Where() => $"{a * blockSeconds:0.00}-{b * blockSeconds:0.00}s peak {peak:0.0}";
            if (b - a > maxBlocks) { trace?.Invoke($"{Where()} too long {(b - a) * blockSeconds * 1000:0} ms"); return false; }

            // The quiet either side may wobble a few dB around the threshold, so count it with a little give.
            double calm = quiet + DetectionRules.TapQuietGiveDb;
            int before = 0; for (int k = a - 1; k >= 0 && env[k] <= calm; k--) before++;
            int after = 0; for (int k = b; k < n && env[k] <= calm; k++) after++;
            if ((a - before > 0 && before < quietBlocks) || (b + after < n && after < quietBlocks)) { trace?.Invoke($"{Where()} not alone: quiet before {before * blockSeconds * 1000:0} ms after {after * blockSeconds * 1000:0} ms (quiet = {quiet:0} dB)"); return false; }

            double voicing = CheckDetector.Voicing(mono, sampleRate, a * blockSeconds, b * blockSeconds);
            // Several separate hits with quiet between them is typing, not a word, so a little more pitch is allowed.
            double allowed = keys >= 3 ? Math.Max(maxVoicing, DetectionRules.TapMaxVoicingTyping) : maxVoicing;
            if (voicing >= allowed) { trace?.Invoke($"{Where()} pitched {voicing:0.00}"); return false; }                // a word, not a tap
            trace?.Invoke($"{Where()} ACCEPTED voicing {voicing:0.00}");

            result.Add(new ClickIsland(
                FramedRms.IndexToSeconds(a, hop, sampleRate), FramedRms.IndexToSeconds(b, hop, sampleRate),
                (b - a) * blockSeconds * 1000, peak, before * blockSeconds * 1000, after * blockSeconds * 1000, a * hop, b * hop));
            return true;
        }
        return result;
    }
}
