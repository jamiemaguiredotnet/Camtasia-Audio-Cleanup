namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Joins a word's own final fricative to the word. NOT in the reference.
///
/// The reference calls any event that peaks below -45 dB "noise" and silences it with a volume dip. The "x" of "six" (a
/// closure, then 100-200 ms of quiet "s" hiss at about -47 dB) is such an event once the closure is longer than the 60 ms merge
/// rule, so the end of the word was muted, and the pause cut that follows the word started 0.2 s after the word's last
/// <em>speech</em> event, which cut through the hiss as well (found on the user's "this is clip six").
///
/// Every other noise event that follows speech closely in the user's recordings is a click of 10-40 ms. A quiet event that is
/// long enough to be a sound someone makes (80-300 ms), hissy (more energy above 2 kHz than in 100-1000 Hz), and starts at most
/// 200 ms after a word is taken as the end of that word: the word's event is extended to cover it, so it is neither muted, nor cut,
/// nor taken for a swallow. A low-frequency one (a gulp) is not a word ending and stays noise.
/// </summary>
public static class WordTailDetector
{
    /// <summary>
    /// The reference's click list also holds the occasional final "ch", "sh" or "s": it is not voiced, so the declicker calls it a
    /// click if it is short enough (up to 150 ms) and quieter than -30 dB (found on "text to speech": the "ch" was a 106 ms island at
    /// -39 dB and was removed). An entry that lasts at least 60 ms, begins inside a word's event within 150 ms of its end and is
    /// clearly hissy is flagged as the end of the word (<see cref="ClickIsland.WordEnd"/>). The list itself is not changed.
    /// </summary>
    public static List<ClickIsland> MarkWordEndClicks(double[] mono, int sampleRate, IReadOnlyList<SoundEvent> speech, IReadOnlyList<ClickIsland> clicks)
    {
        var result = new List<ClickIsland>(clicks.Count);
        foreach (var c in clicks)
        {
            bool candidate = c.LengthMs >= DetectionRules.WordEndClickMinMs
                && speech.Any(e => c.Start >= e.Start && c.Start < e.End && c.Start >= e.End - DetectionRules.WordEndClickWithinSeconds);
            if (candidate)
                candidate = c.SampleEnd - c.SampleStart >= sampleRate / 50
                    && SwallowDetector.Describe(mono, sampleRate, c.SampleStart, Math.Min(mono.Length, c.SampleEnd)).HighMinusLowDb > DetectionRules.WordEndClickHiLowDb;
            result.Add(candidate ? c with { WordEnd = true } : c);
        }
        return result;
    }

    /// <summary>
    /// Returns the speech events with the tails joined on, and the noise events without them. Neither input list is changed.
    /// </summary>
    public static (List<SoundEvent> Speech, List<SoundEvent> Noise) Attach(double[] mono, int sampleRate, IReadOnlyList<SoundEvent> speech, IReadOnlyList<SoundEvent> noise)
    {
        var outSpeech = speech.ToList();
        var outNoise = new List<SoundEvent>();
        foreach (var n in noise.OrderBy(e => e.Start))
        {
            double length = n.End - n.Start;
            int prev = -1;
            for (int i = 0; i < outSpeech.Count; i++)
                if (outSpeech[i].End <= n.Start + 0.02 && (prev < 0 || outSpeech[i].End > outSpeech[prev].End)) prev = i;

            bool candidate = prev >= 0
                && length >= DetectionRules.WordTailMinSeconds && length <= DetectionRules.WordTailMaxSeconds
                && n.Start - outSpeech[prev].End <= DetectionRules.WordTailMaxGapSeconds
                && !outSpeech.Any(s => s.Start < n.End && s.End > n.Start);              // never over another word
            if (candidate)
            {
                int s0 = Math.Max(0, (int)(n.Start * sampleRate)), s1 = Math.Min(mono.Length, (int)(n.End * sampleRate));
                candidate = s1 - s0 >= sampleRate / 50 && SwallowDetector.Describe(mono, sampleRate, s0, s1).HighMinusLowDb > -10;
            }
            if (!candidate) { outNoise.Add(n); continue; }
            outSpeech[prev] = outSpeech[prev] with { End = n.End };
        }
        return (outSpeech, outNoise);
    }
}
