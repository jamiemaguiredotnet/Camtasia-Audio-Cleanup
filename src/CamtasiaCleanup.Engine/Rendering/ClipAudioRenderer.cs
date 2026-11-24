using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Engine.Rendering;

/// <summary>One part of the audio as heard, kept apart from the others. <paramref name="Name"/> is also the ending of its cleaned file's name.</summary>
public sealed record HeardStem(string Name, AudioBuffer Audio)
{
    /// <summary>The clip's own audio stream (with a recording of the microphone and the desktop's sound, the desktop's sound).</summary>
    public const string SystemName = "system";
    /// <summary>The separate audio clips that carry the narration.</summary>
    public const string NarrationName = "narration";
}

/// <summary>Audio laid out on the project timeline, plus where each project frame starts inside it.</summary>
/// <param name="Audio">The rendered samples.</param>
/// <param name="FrameOffsets">
/// <c>FrameOffsets[k]</c> is the first sample of the k-th rendered frame; the last entry is the total length.
/// For sample rates divisible by the edit rate every frame is the same size, but this stays exact for others.
/// </param>
/// <param name="FirstFrame">The stitched-local frame that <c>FrameOffsets[0]</c> corresponds to.</param>
/// <param name="Stems">
/// Set only when the clip has separate narration clips: the clip's own audio stream and the narration clips, each on the same
/// timing as <c>Audio</c> (which is their sum). Null when there is nothing to keep apart.
/// </param>
public sealed record HeardAudio(AudioBuffer Audio, int[] FrameOffsets, int FirstFrame, IReadOnlyList<HeardStem>? Stems = null)
{
    public int FrameCount => FrameOffsets.Length - 1;
    public int SampleAtFrame(int stitchedFrame) => FrameOffsets[Math.Clamp(stitchedFrame - FirstFrame, 0, FrameCount)];
    public double SecondsAtFrame(int stitchedFrame, int editRate) => (double)(stitchedFrame - FirstFrame) / editRate;
}

/// <summary>
/// Renders the audio "as heard" on the timeline: each frame of the stitched media is taken from the recording at the
/// segment's source position and scaled by the volume at that frame. This is the port of <c>render_st.py</c>.
/// </summary>
public static class ClipAudioRenderer
{
    /// <summary>
    /// The audio the user hears for the clip's trim window (frames MediaStart .. MediaStart + MediaDuration): the clip's own audio
    /// plus, if the clip has <see cref="ClipModel.Companions"/>, each of those audio clips at its own position and offset.
    /// </summary>
    /// <param name="companionAudio">Gives the decoded audio a companion plays; a companion it returns null for is not heard.</param>
    public static HeardAudio RenderWindow(ClipModel clip, AudioBuffer source, Func<AudioCompanion, AudioBuffer?>? companionAudio = null) =>
        Render(clip, source, [(clip.MediaStart, clip.MediaStart + clip.MediaDuration)], clip.PerFrameVolume(), companionAudio);

    /// <summary>
    /// Concatenates the given stitched-frame ranges. <paramref name="volume"/> has one multiplier per stitched frame.
    /// </summary>
    public static HeardAudio Render(ClipModel clip, AudioBuffer source, IReadOnlyList<(int Start, int End)> ranges, double[] volume, Func<AudioCompanion, AudioBuffer?>? companionAudio = null)
    {
        double frameSamples = (double)source.SampleRate / clip.EditRate;     // F = sr / editRate
        int totalFrames = ranges.Sum(r => Math.Max(0, r.End - r.Start));

        // Pass 1: where does every frame come from, and how long is it?
        var srcStart = new int[totalFrames];
        var length = new int[totalFrames];
        var vol = new double[totalFrames];
        var offsets = new int[totalFrames + 1];
        int k = 0;
        foreach (var (a, b) in ranges)
        {
            for (int f = a; f < b; f++, k++)
            {
                var seg = FindSegment(clip, f);
                if (seg is null)
                {
                    srcStart[k] = -1;                                         // no segment covers this frame: silence
                    length[k] = (int)Math.Round(frameSamples);
                }
                else
                {
                    int srcFrame = seg.AudioMediaStart + (f - seg.Start);
                    int from = (int)Math.Round(srcFrame * frameSamples, MidpointRounding.ToEven);
                    int to = (int)Math.Round((srcFrame + 1) * frameSamples, MidpointRounding.ToEven);
                    srcStart[k] = from;
                    length[k] = to - from;
                }
                vol[k] = f >= 0 && f < volume.Length ? volume[f] : 1.0;
                offsets[k + 1] = offsets[k] + length[k];
            }
        }

        // Pass 2: copy. Anything beyond the end of the recording is zero-filled so the length stays exact.
        var channels = new float[source.ChannelCount][];
        for (int c = 0; c < channels.Length; c++)
        {
            var dst = new float[offsets[totalFrames]];
            var src = source.Channels[c];
            for (int i = 0; i < totalFrames; i++)
            {
                int from = srcStart[i];
                if (from < 0) continue;
                int n = Math.Min(length[i], Math.Max(0, src.Length - from));
                if (n <= 0) continue;
                float g = (float)vol[i];
                int o = offsets[i];
                if (g == 1f) Array.Copy(src, from, dst, o, n);
                else if (g != 0f) for (int j = 0; j < n; j++) dst[o + j] = src[from + j] * g;
            }
            channels[c] = dst;
        }

        // Separate audio clips for this clip's narration: each plays from its own place in its own recording, which need not
        // line up with the video clip's. Whatever the user hears there is added to the clip's own audio (often silence).
        // The two are kept apart as well (HeardAudio.Stems): the cleaned project gives each its own audio clip, so the user can
        // still set their levels separately (the narration, and the sound that was played during the recording).
        float[][]? narration = null;
        if (companionAudio is not null)
            foreach (var companion in clip.Companions)
            {
                var audio = companionAudio(companion);
                if (audio is null) continue;
                if (audio.SampleRate != source.SampleRate)
                    throw new UnsupportedProjectException($"A separate audio clip plays a recording at {audio.SampleRate} Hz but the clip's own audio is {source.SampleRate} Hz. Mixed sample rates are not supported.");
                narration ??= channels.Select(ch => new float[ch.Length]).ToArray();
                var frames = new int[totalFrames];
                var gains = new float[totalFrames];
                int k2 = 0;
                foreach (var (a, b) in ranges)
                    for (int f = a; f < b; f++, k2++)
                    {
                        int timeline = clip.TimelineStart + (f - clip.MediaStart);
                        frames[k2] = companion.SourceFrameAt(timeline) ?? -1;
                        gains[k2] = (float)(companion.Gain * companion.VolumeAt(timeline));
                    }
                for (int c = 0; c < channels.Length; c++)
                {
                    var src = audio.Channels[c % audio.ChannelCount];
                    var dst = narration[c];
                    for (int i = 0; i < totalFrames; i++)
                    {
                        if (frames[i] < 0 || gains[i] == 0f) continue;
                        float g = gains[i];
                        int from = (int)Math.Round(frames[i] * frameSamples, MidpointRounding.ToEven);
                        int n = Math.Min(length[i], Math.Max(0, src.Length - from));
                        for (int j = 0; j < n; j++) dst[offsets[i] + j] += src[from + j] * g;
                    }
                }
            }

        int first = ranges.Count > 0 ? ranges[0].Start : 0;
        if (narration is null)
            return new HeardAudio(new AudioBuffer(source.SampleRate, channels), offsets, first);

        var mix = new float[channels.Length][];
        for (int c = 0; c < mix.Length; c++)
        {
            var m = new float[channels[c].Length];
            for (int i = 0; i < m.Length; i++) m[i] = channels[c][i] + narration[c][i];
            mix[c] = m;
        }
        return new HeardAudio(new AudioBuffer(source.SampleRate, mix), offsets, first,
        [
            new HeardStem(HeardStem.SystemName, new AudioBuffer(source.SampleRate, channels)),
            new HeardStem(HeardStem.NarrationName, new AudioBuffer(source.SampleRate, narration)),
        ]);
    }

    private static SegmentInfo? FindSegment(ClipModel clip, int frame)
    {
        foreach (var s in clip.Segments)
            if (s.Start <= frame && frame < s.End) return s;
        return null;
    }
}
