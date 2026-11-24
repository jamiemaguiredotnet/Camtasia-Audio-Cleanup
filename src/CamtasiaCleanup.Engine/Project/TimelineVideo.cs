using System.Text.Json.Nodes;

namespace CamtasiaCleanup.Engine.Project;

/// <summary>
/// Which recording is on screen at a moment of the project timeline, and where in it. The topmost track wins, as it does
/// in Camtasia: b-roll on a higher track hides the clip underneath it. Used to look for screen changes under audio-only
/// narration, and under clips that have b-roll on top.
/// </summary>
public sealed class TimelineVideo
{
    private readonly record struct Span(int Track, double Start, double End, Func<double, (long Source, double SourceFrame)?> At);

    private readonly List<Span> _spans = [];
    private readonly int _rate;

    public TimelineVideo(IReadOnlyList<ClipModel> clips, IReadOnlyList<OverlayClip> overlays)
    {
        _rate = clips.Count > 0 ? clips[0].EditRate : 30;
        foreach (var c in clips)
        {
            if (!c.HasVideo) continue;
            var clip = c;
            _spans.Add(new Span(0, c.TimelineStart, c.TimelineStart + c.MediaDuration, f =>
            {
                double s = clip.MediaStart + (f - clip.TimelineStart);
                foreach (var seg in clip.Segments)
                    if (!seg.AudioOnly && seg.Start <= s && s < seg.End) return (clip.VideoSourceId, seg.VideoMediaStart + s - seg.Start);
                return null;
            }));
        }
        foreach (var o in overlays)
            if (VideoOf(o) is { } at) _spans.Add(new Span(o.TrackIndex, o.Start, o.End, at));
    }

    /// <summary>The recording shown at the project frame (fractions allowed) and the frame of it, or null if nothing with a picture is there.</summary>
    public (long Source, double Seconds)? SourceAt(double projectFrame)
    {
        foreach (var span in _spans.Where(s => s.Start <= projectFrame && projectFrame < s.End).OrderByDescending(s => s.Track))
            if (span.At(projectFrame) is { } hit) return (hit.Source, hit.SourceFrame / _rate);
        return null;
    }

    /// <summary>True if any clip with a picture above the first track covers part of [start, end).</summary>
    public bool OverlaysCover(double start, double end) => _spans.Any(s => s.Track > 0 && s.Start < end && s.End > start);

    /// <summary>Every recording that is ever on screen.</summary>
    public IReadOnlySet<long> Sources
    {
        get
        {
            var set = new HashSet<long>();
            foreach (var s in _spans)
            {
                // sample the span at its first and last frames, and every second in between
                for (double f = s.Start; f < s.End; f += Math.Max(1, _rate)) if (s.At(f) is { } hit) set.Add(hit.Source);
                if (s.At(s.End - 1) is { } last) set.Add(last.Source);
            }
            return set;
        }
    }

    private static Func<double, (long, double)?>? VideoOf(OverlayClip o)
    {
        var n = o.Node;
        switch (o.Type)
        {
            case "ScreenVMFile":
            case "VMFile":
                if (!ProjectJson.TryGetWhole(n["src"], out long src)) return null;
                int ms = ProjectJson.IntOr(n["mediaStart"], 0);
                return f => (src, ms + (f - o.Start));
            case "UnifiedMedia":
                if (n["video"] is not JsonObject v || !ProjectJson.TryGetWhole(v["src"], out long vsrc)) return null;
                return f => (vsrc, ProjectJson.IntOr(v["mediaStart"], 0) + (f - ProjectJson.IntOr(v["start"], o.Start)));
            case "StitchedMedia":
                if (n["medias"] is not JsonArray segs) return null;
                int window = ProjectJson.IntOr(n["mediaStart"], 0);
                return f =>
                {
                    double s = window + (f - o.Start);
                    foreach (var seg in segs.OfType<JsonObject>())
                    {
                        int a = ProjectJson.IntOr(seg["start"], 0), d = ProjectJson.IntOr(seg["duration"], 0);
                        if (s < a || s >= a + d) continue;
                        string t = seg["_type"]?.GetValue<string>() ?? "";
                        if (t is "ScreenVMFile" or "VMFile" && ProjectJson.TryGetWhole(seg["src"], out long ss))
                            return (ss, ProjectJson.IntOr(seg["mediaStart"], 0) + (s - a));
                        if (t == "UnifiedMedia" && seg["video"] is JsonObject sv && ProjectJson.TryGetWhole(sv["src"], out long uvs))
                            return (uvs, ProjectJson.IntOr(sv["mediaStart"], 0) + (s - a));
                        return null;
                    }
                    return null;
                };
            default:
                return null;
        }
    }
}
