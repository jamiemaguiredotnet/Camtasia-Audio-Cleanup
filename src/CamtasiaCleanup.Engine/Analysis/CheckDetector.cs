using System.Numerics;
using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Flags isolated loud events: a short burst of sound sitting between two pauses longer than a second. It might be a
/// cough or throat clear (remove it) or a single wanted word (keep it), and only a person can tell. The tool therefore
/// flags it and never removes it unless the user ticks it. Replaces the reference's hand-written
/// <c>MANUAL_REMOVE</c> and <c>FLAG_ONLY</c> lists for one specific clip.
/// </summary>
public static class CheckDetector
{
    public static List<CheckCandidate> Find(IReadOnlyList<SoundEvent> speech, double clipLength, double[] mono, int sampleRate)
    {
        var found = new List<CheckCandidate>();
        for (int k = 0; k < speech.Count; k++)
        {
            var ev = speech[k];
            // The start and end of the clip count as pauses (a cough before the first word is the classic case).
            double before = k == 0 ? ev.Start : ev.Start - speech[k - 1].End;
            double after = k == speech.Count - 1 ? clipLength - ev.End : speech[k + 1].Start - ev.End;
            if (before <= DetectionRules.CheckMinGapSeconds || after <= DetectionRules.CheckMinGapSeconds) continue;
            if (ev.Length > DetectionRules.CheckMaxLengthSeconds) continue;
            if (ev.PeakDb < DetectionRules.CheckMinPeakDb) continue;
            found.Add(new CheckCandidate(ev.Start, ev.End, ev.PeakDb, before, after, Voicing(mono, sampleRate, ev.Start, ev.End)));
        }
        return found;
    }

    /// <summary>Voicing above this reads as a pitched (vowel-like) sound; below it as noise (cough, clack, breath).</summary>
    public const double VoicedThreshold = 0.5;

    /// <summary>
    /// Strongest normalised autocorrelation peak in the 70-400 Hz pitch range over 30 ms Hann frames inside the event
    /// (the <c>voic</c> measure from the reference's <c>feat.py</c>). Close to 1 for a sustained vowel, low for noise.
    /// </summary>
    public static double Voicing(double[] mono, int sampleRate, double start, double end)
    {
        int win = (int)(sampleRate * DetectionRules.FrameWindowSeconds), hop = (int)(sampleRate * DetectionRules.FrameHopSeconds);
        int s0 = Math.Max(0, (int)(start * sampleRate)), s1 = Math.Min(mono.Length, (int)(end * sampleRate));
        int fft = 1;
        while (fft < 2 * win) fft <<= 1;                                       // zero-pad so the autocorrelation is linear
        int lagLo = Math.Max(1, sampleRate / 400), lagHi = Math.Min(win - 1, sampleRate / 70);
        var hann = FramedRms.Hann(win);

        double best = 0;
        for (int f = s0; f + win <= s1; f += hop)
        {
            var buf = new Complex[fft];
            for (int i = 0; i < win; i++) buf[i] = mono[f + i] * hann[i];
            FftSharp.FFT.Forward(buf);
            for (int i = 0; i < fft; i++) buf[i] = new Complex(buf[i].Real * buf[i].Real + buf[i].Imaginary * buf[i].Imaginary, 0);
            FftSharp.FFT.Inverse(buf);
            double zero = buf[0].Real;
            if (zero <= 1e-12) continue;
            for (int lag = lagLo; lag <= lagHi; lag++) best = Math.Max(best, buf[lag].Real / zero);
        }
        return best;
    }
}
