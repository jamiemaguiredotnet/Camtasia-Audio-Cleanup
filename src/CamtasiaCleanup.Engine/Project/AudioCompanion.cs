using System.Text.Json.Nodes;

namespace CamtasiaCleanup.Engine.Project;

/// <summary>
/// An audio-only clip on a track above the first that carries narration for a clip on the first track. Camtasia makes these when
/// a recording has more than one audio stream (the clip's own audio is then often silence and the microphone is a separate
/// audio clip), and people make them by separating audio from video. What the user hears is this clip, at <em>its own</em>
/// position and offset, which need not line up with the video clip.
/// </summary>
public sealed class AudioCompanion
{
    private readonly record struct Piece(int Start, int Duration, int MediaStart);

    private readonly List<Piece> _pieces;
    private readonly int _mediaStart;
    private readonly List<(int Time, double Value)> _volume;

    private AudioCompanion(JsonObject node, int trackIndex, long sourceId, int trackNumber, double gain, int start, int duration, int mediaStart, List<Piece> pieces, List<(int Time, double Value)> volume, bool hasUnappliedVolume)
    {
        Node = node; TrackIndex = trackIndex; SourceId = sourceId; TrackNumber = trackNumber; Gain = gain;
        Start = start; Duration = duration; _mediaStart = mediaStart; _pieces = pieces; _volume = volume; HasVolumeChanges = hasUnappliedVolume;
    }

    public JsonObject Node { get; }
    /// <summary>0-based index of the track the clip is on.</summary>
    public int TrackIndex { get; }
    /// <summary>The sourceBin entry it plays.</summary>
    public long SourceId { get; }
    /// <summary>Which of the source's tracks it plays (Camtasia numbers them from 0 = video, then the audio streams).</summary>
    public int TrackNumber { get; }
    /// <summary>The clip's Gain attribute (1 = unchanged, 0 = silent).</summary>
    public double Gain { get; }
    /// <summary>Timeline position and length in edit units.</summary>
    public int Start { get; }
    public int Duration { get; }
    public int End => Start + Duration;
    /// <summary>True if the clip carries volume keyframes that are not applied when the audio is rendered (those of a plain audio clip: see <see cref="VolumeAt"/>).</summary>
    public bool HasVolumeChanges { get; }

    /// <summary>
    /// The volume multiplier at a timeline frame. A stitched clip's keyframes are in its own stitched frames and hold until the next
    /// one (a user's manual mute of a stretch is a 0 then a 1), exactly as for the clips on the first track.
    /// </summary>
    public double VolumeAt(int timelineFrame)
    {
        if (_volume.Count == 0) return 1.0;
        int local = _mediaStart + (timelineFrame - Start);
        double v = 1.0;
        foreach (var k in _volume) { if (k.Time > local) break; v = k.Value; }
        return v;
    }

    /// <summary>The source frame (edit units) this clip plays at a timeline frame, or null where it plays nothing.</summary>
    public int? SourceFrameAt(int timelineFrame)
    {
        if (timelineFrame < Start || timelineFrame >= End) return null;
        int local = _mediaStart + (timelineFrame - Start);
        if (_pieces.Count == 0) return local;                                   // a plain audio clip: source = mediaStart + offset
        foreach (var p in _pieces)
            if (p.Start <= local && local < p.Start + p.Duration) return p.MediaStart + (local - p.Start);
        return null;
    }

    /// <summary>Reads a clip as a companion, or returns null if it is not an audio-only clip (an AMFile, or a StitchedMedia of AMFile pieces).</summary>
    internal static AudioCompanion? TryRead(JsonObject node, int trackIndex)
    {
        string type = node["_type"]?.GetValue<string>() ?? "";
        int start = ProjectJson.GetInt(node, "start"), duration = ProjectJson.GetInt(node, "duration");
        double gain = ProjectJson.TryGetNumber(node["attributes"]?["gain"], out double g) ? g : 1.0;

        if (type == "AMFile")
        {
            if (!ProjectJson.TryGetWhole(node["src"], out long src)) return null;
            return new AudioCompanion(node, trackIndex, src, ProjectJson.IntOr(node["trackNumber"], 1), gain, start, duration, ProjectJson.IntOr(node["mediaStart"], 0), [], [], HasVolume(node));
        }
        if (type == "StitchedMedia" && node["medias"] is JsonArray pieces && pieces.Count > 0 && pieces.All(p => p is JsonObject o && o["_type"]?.GetValue<string>() == "AMFile"))
        {
            var list = new List<Piece>();
            bool unapplied = false;
            long? src = null; int? track = null;
            foreach (var o in pieces.OfType<JsonObject>())
            {
                if (!ProjectJson.TryGetWhole(o["src"], out long s)) return null;
                int t = ProjectJson.IntOr(o["trackNumber"], 1);
                if ((src is not null && src != s) || (track is not null && track != t)) return null;     // pieces of different recordings: not handled
                src = s; track = t;
                list.Add(new Piece(ProjectJson.GetInt(o, "start"), ProjectJson.GetInt(o, "duration"), ProjectJson.IntOr(o["mediaStart"], 0)));
                unapplied |= HasVolume(o);
            }
            var keys = new List<(int Time, double Value)>();
            if (node["parameters"]?["volume"]?["keyframes"] is JsonArray arr)
                foreach (var k in arr.OfType<JsonObject>())
                    if (ProjectJson.TryGetWhole(k["time"], out long t) && ProjectJson.TryGetNumber(k["value"], out double v)) keys.Add(((int)t, v));
            keys.Sort((a, b) => a.Time.CompareTo(b.Time));
            return new AudioCompanion(node, trackIndex, src!.Value, track!.Value, gain, start, duration, ProjectJson.IntOr(node["mediaStart"], 0), list, keys, unapplied);
        }
        return null;
    }

    private static bool HasVolume(JsonObject node) =>
        node["parameters"]?["volume"]?["keyframes"] is JsonArray keys &&
        keys.OfType<JsonObject>().Any(k => ProjectJson.TryGetNumber(k["value"], out double v) && Math.Abs(v - 1.0) > 1e-9);
}
