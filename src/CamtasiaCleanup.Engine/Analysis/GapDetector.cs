using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Measures the stretches between two words that are at least <see cref="DetectionRules.GapMinSeconds"/> long: how loud their
/// middle gets, 70 ms clear of each word so a word's tail does not count. Run it on the audio with the mutes, clicks and taps
/// already removed, so a sound the tool takes out anyway does not count. The planner uses it, when the user turns on
/// "silence long gaps", to silence a gap that is really quiet (room noise, a faint breath) and to leave alone one that is not
/// (typing, a mouse click, a quiet remark, a played file), which only a person can judge.
/// </summary>
public static class GapDetector
{
    public static List<QuietGap> Find(double[] mono, int sampleRate, IReadOnlyList<SoundEvent> speech)
    {
        var result = new List<QuietGap>();
        int hop = (int)(sampleRate * DetectionRules.FrameHopSeconds), win = (int)(sampleRate * DetectionRules.FrameWindowSeconds);
        if (mono.Length < win + hop || speech.Count < 2) return result;

        var hp = SosFilter.HighPass(4, DetectionRules.HighPassHz, sampleRate).Filter(mono);
        var rms = FramedRms.HannFramesDb(hp, hop, win);
        double margin = DetectionRules.GapMeasureMarginSeconds;

        for (int k = 0; k + 1 < speech.Count; k++)
        {
            double start = speech[k].End, end = speech[k + 1].Start;
            if (end - start < DetectionRules.GapMinSeconds) continue;
            int a = (int)Math.Ceiling((start + margin) / DetectionRules.FrameHopSeconds);
            int b = (int)Math.Floor((end - margin - DetectionRules.FrameWindowSeconds) / DetectionRules.FrameHopSeconds);
            if (b < a) continue;
            double peak = double.NegativeInfinity;
            for (int i = Math.Max(a, 0); i <= Math.Min(b, rms.Length - 1); i++) peak = Math.Max(peak, rms[i]);
            if (double.IsNegativeInfinity(peak)) continue;
            result.Add(new QuietGap(start, end, Math.Max(peak, -120)));        // the cache cannot store infinity
        }
        return result;
    }
}
