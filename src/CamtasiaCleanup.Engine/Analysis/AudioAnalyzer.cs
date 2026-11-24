using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Rendering;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Runs every audio detector on the heard render. The result does not depend on the user's settings, so it can be
/// cached and re-planned instantly.
/// </summary>
public static class AudioAnalyzer
{
    public static AudioAnalysis Analyze(HeardAudio heard, ClipModel clip, CancellationToken ct = default)
    {
        int sr = heard.Audio.SampleRate, rate = clip.EditRate, s0 = clip.MediaStart, total = clip.TotalFrames;
        var mono = heard.Audio.MonoMix();

        ct.ThrowIfCancellationRequested();
        var events = SpeechAnalyzer.Analyze(mono, sr);
        if (events.Speech.Count == 0) throw new Planning.NoSpeechException();

        // A word's own final "s" / "ks" after a closure is not noise: it joins the word (not in the reference: see WordTailDetector).
        var (speechWithTails, noiseWithoutTails) = WordTailDetector.Attach(mono, sr, events.Speech, events.Noise);
        events = events with { Speech = speechWithTails, Noise = noiseWithoutTails };

        int FLo(double t) => (int)Math.Floor(t * rate + 1e-6);
        int FHi(double t) => (int)Math.Ceiling(t * rate - 1e-6);

        // Frames that hold speech (with a small guard) must not be muted.
        var speechFrames = new bool[total];
        foreach (var ev in events.Speech)
            for (int f = Math.Max(0, s0 + FLo(ev.Start - DetectionRules.SpeechGuardSeconds));
                 f < Math.Min(total, s0 + FHi(ev.End + DetectionRules.SpeechGuardSeconds)); f++)
                speechFrames[f] = true;

        // Short quiet noises get a volume dip, unless the one-frame ramps would touch speech.
        var mutes = new List<NoiseMute>();
        foreach (var n in events.Noise)
        {
            int fa = s0 + FLo(n.Start - DetectionRules.MuteLeadSeconds), fb = s0 + FHi(n.End + DetectionRules.MuteTailSeconds);
            bool touchesSpeech = false;
            for (int f = Math.Max(fa - 1, 0); f < Math.Min(fb + 1, total); f++) if (speechFrames[f]) { touchesSpeech = true; break; }
            if (touchesSpeech) continue;
            mutes.Add(new NoiseMute(n.Start, n.End, n.PeakDb, fa, fb));
        }

        // Click detection runs on the audio AS IT WILL SOUND once those mutes are in, so a sound is never counted twice.
        ct.ThrowIfCancellationRequested();
        var afterMutes = (double[])mono.Clone();
        foreach (var m in mutes)
        {
            int from = heard.SampleAtFrame(Math.Max(m.FrameStart, 0)), to = heard.SampleAtFrame(m.FrameEnd);
            Array.Clear(afterMutes, from, Math.Max(0, Math.Min(to, afterMutes.Length) - from));
        }
        var clicks = WordTailDetector.MarkWordEndClicks(afterMutes, sr, events.Speech, ClickDetector.Detect(afterMutes, sr));

        // Swallows: whatever quiet sound is still sitting in the gaps once the mutes and clicks above are removed.
        ct.ThrowIfCancellationRequested();
        var residue = afterMutes;                                              // not needed again, so edited in place
        int fadeSamples = ClickDetector.FadeSamples(sr);
        foreach (var c in clicks.Where(c => !c.WordEnd))                        // the end of a word stays in the residue: it is not removed
            Array.Clear(residue, Math.Max(0, c.SampleStart - fadeSamples), Math.Min(residue.Length, c.SampleEnd + fadeSamples) - Math.Max(0, c.SampleStart - fadeSamples));

        // Mouse clicks and keyboard taps: loud and sharp, so the rules above call them speech. Found after the mouth clicks so
        // the reference's click list is untouched, and cleared from the residue so the swallow rules do not see their tails.
        var taps = TapDetector.Detect(residue, sr);
        foreach (var t in taps)
            Array.Clear(residue, Math.Max(0, t.SampleStart - fadeSamples), Math.Min(residue.Length, t.SampleEnd + fadeSamples) - Math.Max(0, t.SampleStart - fadeSamples));
        var swallows = SwallowDetector.Detect(residue, sr, events.Speech);
        swallows.AddRange(SwallowDetector.DetectAtWordEdges(residue, sr, events.Speech).Select(e => e.Island));
        swallows.Sort((x, y) => x.SampleStart.CompareTo(y.SampleStart));

        ct.ThrowIfCancellationRequested();
        var checks =CheckDetector.Find(events.Speech, events.LengthSeconds, mono, sr);
        var breaths = BreathDetector.Detect(mono, sr, events.Speech);
        // Measured on what is left once the mutes, clicks and taps above are out, so a click the tool removes anyway does not make a gap "not quiet".
        var gaps = GapDetector.Find(residue, sr, events.Speech);

        return new AudioAnalysis
        {
            SampleRate = sr,
            Length = events.LengthSeconds,
            Speech = events.Speech,
            Noise = events.Noise,
            Mutes = mutes,
            Clicks = clicks,
            Swallows = swallows,
            Taps = taps,
            Checks = checks,
            Breaths = breaths,
            Gaps = gaps,
            Bleed = BleedDetector.Find(heard),
        };
    }
}
