using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>Finds speech and noise events in the heard audio. Port of <c>feat.py</c> + the event logic of <c>edit.py</c>.</summary>
public static class SpeechAnalyzer
{
    public sealed record Result(List<SoundEvent> Speech, List<SoundEvent> Noise, double LengthSeconds);

    public static Result Analyze(double[] mono, int sampleRate)
    {
        int hop = (int)(sampleRate * DetectionRules.FrameHopSeconds);
        int win = (int)(sampleRate * DetectionRules.FrameWindowSeconds);

        // Causal 70 Hz high-pass (as the reference does: sosfilt, not filtfilt), then Hann-windowed 10 ms frames.
        var hp = SosFilter.HighPass(4, DetectionRules.HighPassHz, sampleRate).Filter(mono);
        var rms = FramedRms.HannFramesDb(hp, hop, win);

        // Runs of active frames...
        var runs = new List<(int A, int B)>();
        int i = 0, n = rms.Length;
        while (i < n)
        {
            if (rms[i] > DetectionRules.ActiveDb)
            {
                int j = i;
                while (j < n && rms[j] > DetectionRules.ActiveDb) j++;
                runs.Add((i, j));
                i = j;
            }
            else i++;
        }

        // ...merged when closer than 60 ms (gap of at most 6 frames).
        var merged = new List<(int A, int B)>();
        foreach (var r in runs)
        {
            if (merged.Count > 0 && r.A - merged[^1].B <= DetectionRules.MergeFrames)
                merged[^1] = (merged[^1].A, r.B);
            else merged.Add(r);
        }

        var speech = new List<SoundEvent>();
        var noise = new List<SoundEvent>();
        foreach (var (a, b) in merged)
        {
            double t0 = FramedRms.IndexToSeconds(a, hop, sampleRate), t1 = FramedRms.IndexToSeconds(b, hop, sampleRate);
            double peak = double.NegativeInfinity;
            for (int k = a; k < b; k++) peak = Math.Max(peak, rms[k]);
            var ev = new SoundEvent(t0, t1, peak);
            bool isNoise = (t1 - t0 <= DetectionRules.ShortEventSeconds && peak <= DetectionRules.QuietPeakDb) || peak < DetectionRules.NoisePeakDb;
            (isNoise ? noise : speech).Add(ev);
        }
        return new Result(speech, noise, (double)mono.Length / sampleRate);
    }
}
