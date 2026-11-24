using System.Text.Json.Nodes;

namespace CamtasiaCleanup.Engine.Project;

/// <summary>One UnifiedMedia piece of the clip: a video + audio pair in stitched-local coordinates.</summary>
/// <param name="Start">Position within the stitched media, in edit units (frames at the project edit rate).</param>
/// <param name="Duration">Length in edit units.</param>
/// <param name="VideoMediaStart">First source frame used by the video.</param>
/// <param name="AudioMediaStart">First source frame used by the audio (normally equal to the video).</param>
public sealed record SegmentInfo(int Start, int Duration, int VideoMediaStart, int AudioMediaStart, JsonObject Node)
{
    public int End => Start + Duration;
    /// <summary>A bare audio piece (the picture was removed in Camtasia): the node is an AMFile with its own timing and no video.</summary>
    public bool AudioOnly => Node["_type"]?.GetValue<string>() == "AMFile";
}

public readonly record struct VolumeKey(int Time, double Value);

/// <summary>
/// A read-only view of one clip on track 0. Everything is read from the underlying <see cref="JsonObject"/>;
/// nothing is copied into a typed project model.
/// </summary>
public sealed class ClipModel
{
    public required JsonObject Node { get; init; }
    /// <summary>Position among the clips to clean (0 = first on the timeline).</summary>
    public int Index { get; init; }
    /// <summary>
    /// 0-based index of the track the clip is on. Normally 0 (the first track). It is higher when the first track holds only
    /// picture with no sound (a video imported without audio) and the narration is a separate audio clip on a track above: that
    /// audio clip is then the clip to clean, and the picture is carried along like b-roll.
    /// </summary>
    public int TrackIndex { get; init; }
    public required bool IsStitched { get; init; }
    public required int EditRate { get; init; }
    public required IReadOnlyList<SegmentInfo> Segments { get; init; }
    /// <summary>Position of the clip on the project timeline (edit units).</summary>
    public required int TimelineStart { get; init; }
    /// <summary>Trim window start inside the stitched media (S0). Frames before this are a head trim.</summary>
    public required int MediaStart { get; init; }
    /// <summary>Trim window length (SD).</summary>
    public required int MediaDuration { get; init; }
    public required IReadOnlyList<VolumeKey> Volume { get; init; }
    public required int VideoSourceId { get; init; }
    public required int AudioSourceId { get; init; }
    /// <summary>Which track of the source the clip's own audio plays (Camtasia numbers them from 0 = video, then the audio streams).</summary>
    public int AudioTrackNumber { get; init; } = 1;
    /// <summary>
    /// Audio-only clips on the tracks above that carry the narration for this clip, at their own position and offset (see
    /// <see cref="AudioCompanion"/>). When there are any, what the user hears is these plus the clip's own audio, and all of
    /// them are replaced by the cleaned audio. Only audible ones that overlap the clip are listed.
    /// </summary>
    public IReadOnlyList<AudioCompanion> Companions { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>False for a clip made only of audio pieces (voice-over whose picture was removed).</summary>
    public bool HasVideo => Segments.Any(s => !s.AudioOnly);

    /// <summary>Total stitched length including trimmed head/tail (TOT).</summary>
    public int TotalFrames => Segments.Max(s => s.End);

    public double FramesToSeconds(double frames) => frames / EditRate;
    public double DurationSeconds => (double)MediaDuration / EditRate;

    /// <summary>
    /// Source video time in seconds for a moment <paramref name="t"/> seconds into the trim window, or null if that
    /// moment is not covered by any segment. Mirrors the reference's <c>t2src</c>.
    /// </summary>
    public double? TimelineToSourceSeconds(double t)
    {
        double s = MediaStart + t * EditRate;
        foreach (var seg in Segments)
            if (!seg.AudioOnly && seg.Start <= s && s < seg.End)
                return (seg.VideoMediaStart + s - seg.Start) / EditRate;
        return null;
    }

    /// <summary>
    /// Volume multiplier for every stitched frame [0, TotalFrames). Keyframes are treated as steps: the value at
    /// frame t holds until the next keyframe (Camtasia's one-frame ramps appear as consecutive keyframes).
    /// </summary>
    public double[] PerFrameVolume()
    {
        int total = TotalFrames;
        var vol = new double[total];
        Array.Fill(vol, 1.0);
        var keys = Volume.OrderBy(k => k.Time).ToList();      // stable
        for (int i = 0; i < keys.Count; i++)
        {
            int from = Math.Clamp(keys[i].Time, 0, total);
            int to = i + 1 < keys.Count ? Math.Clamp(keys[i + 1].Time, 0, total) : total;
            for (int f = from; f < to; f++) vol[f] = keys[i].Value;
        }
        return vol;
    }
}

/// <summary>
/// A clip on a track above the first: b-roll, an overlay, music, a callout. It is not cleaned, only moved and cut so it
/// stays lined up with what it covers on the first track.
/// </summary>
public sealed class OverlayClip
{
    /// <summary>Clip types that show or play a stretch of a recording: when a cut falls inside them they are split in two.</summary>
    public static readonly HashSet<string> MediaBackedTypes = ["ScreenVMFile", "VMFile", "AMFile", "UnifiedMedia", "StitchedMedia"];

    public required JsonObject Node { get; init; }
    public required int TrackIndex { get; init; }
    public required string Type { get; init; }
    /// <summary>True if the clip plays a stretch of a recording (so a cut inside it removes that part of the recording too).</summary>
    public required bool MediaBacked { get; init; }
    public required int Start { get; init; }
    public required int Duration { get; init; }
    public int End => Start + Duration;
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
