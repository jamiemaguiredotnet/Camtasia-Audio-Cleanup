using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Rendering;

namespace CamtasiaCleanup.Engine.Export;

public static class CleanedAudio
{
    /// <summary>
    /// Builds the cleaned audio: the heard render with the included noise mutes and click removals applied, then only
    /// the kept ranges inside the new trim window, joined in order. The result lasts exactly
    /// <c>plan.NewMediaDuration</c> frames.
    /// </summary>
    /// <param name="source">
    /// Audio on the same timing as <paramref name="heard"/> to clean instead of its mix: one of <see cref="HeardAudio.Stems"/>. The
    /// same mutes, click removals and cuts are applied, so the stems stay in step with each other.
    /// </param>
    /// <param name="silenceBleed">
    /// Also silence <see cref="EditPlan.ActiveBleed"/>: set for the narration stem only, where the microphone merely heard the
    /// played file. The mix and the system stem are never touched by it.
    /// </param>
    public static AudioBuffer Build(HeardAudio heard, EditPlan plan, AudioBuffer? source = null, bool silenceBleed = false)
    {
        var work = (source ?? heard.Audio).Clone();

        foreach (var m in plan.ActiveMutes)
        {
            int from = heard.SampleAtFrame(Math.Max(m.FrameStart, heard.FirstFrame)), to = heard.SampleAtFrame(m.FrameEnd);
            foreach (var ch in work.Channels) Array.Clear(ch, from, Math.Max(0, Math.Min(to, ch.Length) - from));
        }
        ClickDetector.Apply(work, plan.ActiveClicks);
        if (silenceBleed)
        {
            int sr = work.SampleRate;
            ClickDetector.Apply(work, plan.ActiveBleed.Select(b =>
            {
                int s0 = Math.Clamp((int)Math.Round(b.Start * sr), 0, work.Length), s1 = Math.Clamp((int)Math.Round(b.End * sr), 0, work.Length);
                return new ClickIsland(b.Start, b.End, b.Length * 1000, b.NarrationDb, 0, 0, s0, s1);
            }));
        }

        var ranges = plan.WindowRanges().ToList();
        int total = ranges.Sum(r => heard.SampleAtFrame(r.OldEnd) - heard.SampleAtFrame(r.OldStart));
        var channels = new float[work.ChannelCount][];
        for (int c = 0; c < channels.Length; c++)
        {
            var dst = new float[total];
            int o = 0;
            foreach (var r in ranges)
            {
                int from = heard.SampleAtFrame(r.OldStart), to = heard.SampleAtFrame(r.OldEnd);
                Array.Copy(work.Channels[c], from, dst, o, to - from);
                o += to - from;
            }
            channels[c] = dst;
        }
        return new AudioBuffer(work.SampleRate, channels);
    }

    /// <summary>
    /// The cleaned stems of a clip that has them (the clip's own audio, and the narration with the microphone's copy of the played
    /// file silenced), or null if the clip has only one audio source.
    /// </summary>
    public static IReadOnlyList<(string Name, AudioBuffer Audio)>? BuildStems(HeardAudio heard, EditPlan plan) =>
        heard.Stems is { Count: > 1 } stems
            ? stems.Select(s => (s.Name, Build(heard, plan, s.Audio, silenceBleed: s.Name == HeardStem.NarrationName))).ToList()
            : null;

    /// <summary>The cleaned clip as one sound (what is heard): the sum of the cleaned stems, or the single cleaned audio.</summary>
    public static AudioBuffer BuildMix(HeardAudio heard, EditPlan plan) =>
        BuildStems(heard, plan) is { } stems ? Sum(stems.Select(s => s.Audio).ToList()) : Build(heard, plan);

    public static AudioBuffer Sum(IReadOnlyList<AudioBuffer> parts)
    {
        var channels = new float[parts[0].ChannelCount][];
        for (int c = 0; c < channels.Length; c++)
        {
            var dst = new float[parts[0].Length];
            foreach (var p in parts) { var src = p.Channels[c]; for (int i = 0; i < dst.Length; i++) dst[i] += src[i]; }
            channels[c] = dst;
        }
        return new AudioBuffer(parts[0].SampleRate, channels);
    }

    /// <summary>
    /// Fails loudly if the audio is not the length of the clip it will sit under. Camtasia would otherwise play it
    /// out of step with the video.
    /// </summary>
    public static void AssertMatchesClip(AudioBuffer audio, EditPlan plan, double toleranceSeconds = 0.010)
    {
        double clipSeconds = (double)plan.NewMediaDuration / plan.Clip.EditRate;
        double diff = Math.Abs(audio.DurationSeconds - clipSeconds);
        if (diff > toleranceSeconds)
            throw new InvalidOperationException(
                $"The cleaned audio is {audio.DurationSeconds:0.000}s but the clip is {clipSeconds:0.000}s (off by {diff * 1000:0} ms). Not exporting, because it would drift out of sync.");
    }
}
