using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Dsp;

namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>
/// Finds mouth clicks and lip smacks that are separated from speech by a moment of quiet, and removes them with short
/// fades. Port of <c>declick.py</c>. Steady breathy "h"/"s" sounds are deliberately left alone: they are often word edges.
/// </summary>
public static class ClickDetector
{
    public static int EnvelopeHop(int sampleRate) => (int)(sampleRate * DetectionRules.ClickEnvelopeSeconds);
    public static int FadeSamples(int sampleRate) => (int)(sampleRate * DetectionRules.ClickFadeSeconds);

    /// <summary>Returns every island the rules classify as a click, in time order.</summary>
    public static List<ClickIsland> Detect(double[] mono, int sampleRate)
    {
        int hop = EnvelopeHop(sampleRate);
        var result = new List<ClickIsland>();
        if (mono.Length < 4 * hop + 200) return result;

        var ea = FramedRms.BlocksDb(mono, hop);
        var voiceBand = SosFilter.BandPass(4, DetectionRules.ClickVoiceLowHz, DetectionRules.ClickVoiceHighHz, sampleRate).FiltFilt(mono);
        var highBand = SosFilter.HighPass(4, DetectionRules.ClickHighHz, sampleRate).FiltFilt(mono);
        var el = FramedRms.BlocksDb(voiceBand, hop);
        var eh = FramedRms.BlocksDb(highBand, hop);
        int n = ea.Length;

        // Active runs, joined across quiet holes shorter than 16 ms, are "islands".
        var runs = new List<(int A, int B)>();
        for (int i = 0; i < n;)
        {
            if (ea[i] > DetectionRules.ClickQuietDb)
            {
                int j = i;
                while (j < n && ea[j] > DetectionRules.ClickQuietDb) j++;
                runs.Add((i, j));
                i = j;
            }
            else i++;
        }
        var islands = new List<(int A, int B)>();
        foreach (var r in runs)
        {
            if (islands.Count > 0 && r.A - islands[^1].B < DetectionRules.ClickSeparationBlocks) islands[^1] = (islands[^1].A, r.B);
            else islands.Add(r);
        }

        for (int k = 0; k < islands.Count; k++)
        {
            var (a, b) = islands[k];
            double dur = (b - a) * 2.0;                                       // ms, at the reference's nominal 2 ms per block
            double pk = double.NegativeInfinity;
            int voiced = 0;
            for (int i = a; i < b; i++)
            {
                pk = Math.Max(pk, ea[i]);
                if (el[i] > DetectionRules.ClickVoiceDb) voiced++;
            }
            double voicedMs = voiced * 2.0;

            if (dur > DetectionRules.ClickMaxMs || voicedMs > DetectionRules.ClickMaxVoicedMs || pk > DetectionRules.ClickMaxPeakDb)
                continue;                                                     // looks like speech: leave it

            double spikiness = eh.AsSpan(a, b - a).ToArray().Max() - SlidingMedian.Median(eh.AsSpan(a, b - a));
            bool spiky = spikiness > DetectionRules.ClickSpikyDb;
            if (!(dur <= DetectionRules.ClickShortMs || (dur <= DetectionRules.ClickSpikyMaxMs && spiky)))
                continue;

            double prevGap = k > 0 ? (a - islands[k - 1].B) * 2.0 : 9999;
            double nextGap = k + 1 < islands.Count ? (islands[k + 1].A - b) * 2.0 : 9999;
            result.Add(new ClickIsland(
                FramedRms.IndexToSeconds(a, hop, sampleRate), FramedRms.IndexToSeconds(b, hop, sampleRate),
                dur, pk, prevGap, nextGap, a * hop, b * hop));
        }
        return result;
    }

    /// <summary>
    /// Silences each island with 3 ms linear fades either side, on every channel. The gain is 1 at the outer edge of the
    /// fade, 0 across the island, and ramps back up after it.
    /// </summary>
    public static void Apply(AudioBuffer audio, IEnumerable<ClickIsland> clicks)
    {
        int fade = FadeSamples(audio.SampleRate);
        foreach (var click in clicks)
        {
            int downStart = click.SampleStart - fade, upEnd = click.SampleEnd + fade;
            foreach (var ch in audio.Channels)
            {
                for (int i = Math.Max(downStart, 0); i < Math.Min(upEnd, ch.Length); i++)
                {
                    float g;
                    if (i < click.SampleStart) g = fade > 1 ? 1f - (float)(i - downStart) / (fade - 1) : 0f;     // linspace(1, 0, fade)
                    else if (i < click.SampleEnd) g = 0f;
                    else g = fade > 1 ? (float)(i - click.SampleEnd) / (fade - 1) : 1f;                         // linspace(0, 1, fade)
                    ch[i] *= g;
                }
            }
        }
    }
}
