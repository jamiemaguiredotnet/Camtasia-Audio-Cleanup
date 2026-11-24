using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Engine.Planning;

public sealed record PlanSettings
{
    /// <summary>Only pauses longer than this are shortened.</summary>
    public double PauseThreshold { get; init; } = 0.8;
    /// <summary>Silence kept after the last word before a cut.</summary>
    public double KeepAfter { get; init; } = 0.2;
    /// <summary>Silence kept before the next word after a cut.</summary>
    public double KeepBefore { get; init; } = 0.2;
    public bool ProtectScreenChanges { get; init; } = true;
    public bool TrimStartEnd { get; init; } = true;
    public bool RemoveClicks { get; init; } = true;
    /// <summary>Also silence quiet swallows and mouth noises left between words.</summary>
    public bool RemoveSwallows { get; init; } = true;
    /// <summary>Quiet sounds between words are removed if they peak above this level (dB). Lower = more sensitive.</summary>
    public double SwallowThresholdDb { get; init; } = Analysis.DetectionRules.SwallowDefaultPeakDb;
    /// <summary>
    /// A swallow stuck to the start or end of a word is removed if it is at least this many dB quieter than the word's
    /// peak. Lower = more sensitive (louder bumps count too), but a lower value is also more likely to be part of a word.
    /// </summary>
    public double EdgeSwallowDropDb { get; init; } = Analysis.DetectionRules.EdgeDefaultDropDb;
    /// <summary>Also silence mouse clicks and keyboard taps: loud, sharp sounds standing alone in quiet (see <c>TapDetector</c>).</summary>
    public bool RemoveTaps { get; init; } = true;
    public bool FlagChecks { get; init; } = true;
    /// <summary>
    /// Silence the narration where it is only the microphone picking up a file that is playing on the clip's own audio (a
    /// recording of the microphone and the desktop's sound). See <see cref="Analysis.BleedDetector"/>.
    /// </summary>
    public bool SilenceMicBleed { get; init; } = true;
    /// <summary>
    /// Silence the narration in a long quiet gap between two words that the cleaned audio still holds (the pauses kept because
    /// the screen is changing). OFF by default: it was learned from one slide-deck recording and not yet tried on an IDE
    /// recording. See <see cref="Analysis.GapDetector"/>.
    /// </summary>
    public bool SilenceGaps { get; init; } = false;

    public static PlanSettings Default { get; } = new();
}

public enum ActionKind { Cut, Click, Trim, Check }

/// <summary>One thing the tool will do (or has flagged), shown in the Actions list and written to the cut list.</summary>
public sealed record EditAction(
    string Key, ActionKind Kind, double Start, double End, string Reason, bool Included, double? PeakDb = null)
{
    public double Length => End - Start;
    public string KindLabel => Kind switch { ActionKind.Cut => "cut", ActionKind.Click => "click", ActionKind.Trim => "trim", _ => "CHECK" };
}

/// <summary>
/// The user's ticks and unticks, by stable action key. Anything not listed uses the default: everything on, except
/// CHECK items, which default to "kept" (not removed).
/// </summary>
public sealed class PlanOverrides
{
    private readonly Dictionary<string, bool> _included = new();
    public IReadOnlyDictionary<string, bool> Included => _included;

    /// <summary>True once the user has ticked or unticked anything, so there is something to lose by starting over.</summary>
    public bool HasChanges => _included.Count > 0;

    public void Set(string key, bool included) => _included[key] = included;
    public void Clear() => _included.Clear();

    public bool IsIncluded(string key, ActionKind kind) =>
        _included.TryGetValue(key, out var v) ? v : kind != ActionKind.Check;

    public PlanOverrides Clone()
    {
        var c = new PlanOverrides();
        foreach (var (k, v) in _included) c._included[k] = v;
        return c;
    }
}

/// <summary>A run of old stitched frames [OldStart, OldEnd) that survives, and where it lands in the new stitched media.</summary>
public sealed record KeptRange(int OldStart, int OldEnd, int NewStart)
{
    public int Length => OldEnd - OldStart;
}

/// <summary>One segment of the rebuilt stitched media: a piece of an original segment.</summary>
public sealed record NewSegment(SegmentInfo Source, int NewStart, int Length, int VideoMediaStart, int AudioMediaStart);

/// <summary>Maps between the original timeline and the cleaned one (both measured from the start of the trim window).</summary>
public sealed class TimeMap
{
    private readonly List<KeptRange> _window;
    private readonly int _s0, _newWindowStart, _rate;

    /// <param name="windowRanges">Surviving ranges inside the new trim window (old frames, with their new positions).</param>
    /// <param name="originalMediaStart">Stitched frame where the ORIGINAL trim window began: original seconds count from here.</param>
    /// <param name="newMediaStart">Stitched frame where the NEW trim window begins: cleaned seconds count from here.</param>
    public TimeMap(IEnumerable<KeptRange> windowRanges, int originalMediaStart, int newMediaStart, int editRate)
    {
        _window = windowRanges.ToList();
        _s0 = originalMediaStart;
        _newWindowStart = newMediaStart;
        _rate = editRate;
    }

    /// <summary>Original moment -> cleaned moment. A moment inside a cut lands at the start of whatever follows it.</summary>
    public double OriginalToCleaned(double seconds)
    {
        double f = _s0 + seconds * _rate;
        foreach (var r in _window)
        {
            if (f < r.OldStart) return (r.NewStart - _newWindowStart) / (double)_rate;
            if (f < r.OldEnd) return (r.NewStart + (f - r.OldStart) - _newWindowStart) / _rate;
        }
        var last = _window[^1];
        return (last.NewStart + last.Length - _newWindowStart) / (double)_rate;
    }

    /// <summary>Cleaned moment -> original moment.</summary>
    public double CleanedToOriginal(double seconds)
    {
        double g = _newWindowStart + seconds * _rate;
        foreach (var r in _window)
            if (g < r.NewStart + r.Length) return (r.OldStart + Math.Max(0, g - r.NewStart) - _s0) / _rate;
        var last = _window[^1];
        return (last.OldEnd - _s0) / (double)_rate;
    }
}

/// <summary>The result of planning: everything needed to preview, summarise, render and export the edit.</summary>
public sealed class EditPlan
{
    public required ClipModel Clip { get; init; }
    public required PlanSettings Settings { get; init; }

    /// <summary>Surviving ranges in old stitched frames, including the head and tail trims (kept so they can be dragged back).</summary>
    public required IReadOnlyList<KeptRange> Kept { get; init; }
    public required IReadOnlyList<NewSegment> Segments { get; init; }

    /// <summary>Old stitched frame range that becomes the new trim window.</summary>
    public required int OldWindowStart { get; init; }
    public required int OldWindowEnd { get; init; }
    public required int NewMediaStart { get; init; }
    public required int NewMediaDuration { get; init; }
    public required int NewTotalFrames { get; init; }

    /// <summary>Per old stitched frame: the user's own volume with the included noise mutes applied.</summary>
    public required double[] Volume { get; init; }

    public required IReadOnlyList<EditAction> Actions { get; init; }
    public required IReadOnlyList<NoiseMute> ActiveMutes { get; init; }
    public required IReadOnlyList<ClickIsland> ActiveClicks { get; init; }
    /// <summary>Stretches of the narration that are silenced because the microphone only heard the played file (the narration stem only).</summary>
    public IReadOnlyList<BleedSpan> ActiveBleed { get; init; } = [];

    /// <summary>True when the clip is passed through as it is (a clip of a multi-clip project with no speech in it).</summary>
    public bool Unchanged { get; init; }

    private TimeMap? _timeMap;
    /// <summary>Original-to-cleaned time conversion for the playhead and overlays.</summary>
    public TimeMap TimeMap => _timeMap ??= new TimeMap(WindowRanges().ToList(), Clip.MediaStart, NewMediaStart, Clip.EditRate);

    public double OriginalSeconds => (double)Clip.MediaDuration / Clip.EditRate;
    public double CleanedSeconds => (double)NewMediaDuration / Clip.EditRate;
    public int PausesShortened => Actions.Where(a => a.Kind == ActionKind.Cut && a.Included).Select(a => a.Key.Split('.')[0]).Distinct().Count();
    public int ClicksRemoved => Actions.Count(a => a.Kind == ActionKind.Click && a.Included);
    public int ChecksToReview => Actions.Count(a => a.Kind == ActionKind.Check && !a.Included);

    /// <summary>Kept ranges clipped to the new trim window, in order: what actually plays.</summary>
    public IEnumerable<KeptRange> WindowRanges()
    {
        foreach (var r in Kept)
        {
            int a = Math.Max(r.OldStart, OldWindowStart), b = Math.Min(r.OldEnd, OldWindowEnd);
            if (b > a) yield return new KeptRange(a, b, r.NewStart + (a - r.OldStart));
        }
    }
}

/// <summary>
/// One surviving stretch of an overlay clip. <see cref="OldStart"/>..<see cref="OldEnd"/> is where it was on the original
/// timeline (edit units); it lands at <see cref="NewStart"/> and lasts <see cref="NewLength"/>. For a clip that plays a
/// recording, a cut inside it removes that part of the recording too, so it comes out as several pieces.
/// </summary>
public sealed record OverlayPiece(int OldStart, int OldEnd, int NewStart, int NewLength);

/// <summary>What happens to one clip above the first track.</summary>
public sealed record OverlayPlan(OverlayClip Overlay, IReadOnlyList<OverlayPiece> Pieces)
{
    public bool Dropped => Pieces.Count == 0;
}

/// <summary>
/// The plans for every clip on the first track, and where everything lands on the cleaned timeline. Time removed from the
/// first track (pauses, trimmed heads and tails) is removed from the whole timeline, like a ripple delete across all tracks:
/// later clips move earlier by the same amount, so the gaps the user left between clips stay as they were, and clips on the
/// other tracks are cut and moved the same way so they stay lined up with what they cover.
/// </summary>
public sealed class ProjectPlan
{
    private readonly List<(int Start, int End)> _removed;

    public ProjectPlan(IReadOnlyList<EditPlan> clips, IReadOnlyList<OverlayClip>? overlays = null)
    {
        if (clips.Count == 0) throw new ArgumentException("A project plan needs at least one clip.", nameof(clips));
        Clips = clips;
        _removed = RemovedTime(clips);
        NewStarts = clips.Select(p => Map(p.Clip.TimelineStart)).ToList();
        Overlays = (overlays ?? []).Select(PlanOverlay).ToList();
    }

    public IReadOnlyList<EditPlan> Clips { get; }
    /// <summary>Timeline position (edit units) of each clip in the cleaned project.</summary>
    public IReadOnlyList<int> NewStarts { get; }
    public IReadOnlyList<OverlayPlan> Overlays { get; }

    /// <summary>Stretches of the ORIGINAL timeline (edit units) that are gone in the cleaned one, sorted and not touching.</summary>
    public IReadOnlyList<(int Start, int End)> Removed => _removed;

    public int EditRate => Clips[0].Clip.EditRate;
    public double OriginalSeconds => Clips.Sum(p => p.OriginalSeconds);
    public double CleanedSeconds => Clips.Sum(p => p.CleanedSeconds);
    public int PausesShortened => Clips.Sum(p => p.PausesShortened);
    public int ClicksRemoved => Clips.Sum(p => p.ClicksRemoved);
    public int ChecksToReview => Clips.Sum(p => p.ChecksToReview);
    public int ActionCount => Clips.Sum(p => p.Actions.Count);
    public int ActiveActionCount => Clips.Sum(p => p.Actions.Count(a => a.Included));

    /// <summary>End of the last thing on the cleaned timeline, in edit units.</summary>
    public int NewEnd => Math.Max(
        NewStarts[^1] + Clips[^1].NewMediaDuration,
        Overlays.SelectMany(o => o.Pieces).Select(p => p.NewStart + p.NewLength).DefaultIfEmpty(0).Max());

    /// <summary>Original timeline position -> cleaned timeline position. A moment inside removed time lands where that time began.</summary>
    public int Map(int oldFrame)
    {
        int gone = 0;
        foreach (var (s, e) in _removed)
        {
            if (oldFrame <= s) break;
            gone += Math.Min(oldFrame, e) - s;
        }
        return oldFrame - gone;
    }

    private static List<(int Start, int End)> RemovedTime(IReadOnlyList<EditPlan> plans)
    {
        var removed = new List<(int, int)>();
        foreach (var p in plans)
        {
            var c = p.Clip;
            int shift = c.TimelineStart - c.MediaStart;                        // stitched frame -> timeline frame
            int from = c.MediaStart, to = c.MediaStart + c.MediaDuration;
            int cursor = from;
            foreach (var r in p.WindowRanges().OrderBy(r => r.OldStart))
            {
                int a = Math.Clamp(r.OldStart, from, to), b = Math.Clamp(r.OldEnd, from, to);
                if (a > cursor) removed.Add((cursor + shift, a + shift));
                cursor = Math.Max(cursor, b);
            }
            if (cursor < to) removed.Add((cursor + shift, to + shift));
        }
        removed.Sort();
        var merged = new List<(int Start, int End)>();
        foreach (var (s, e) in removed)
        {
            if (e <= s) continue;
            if (merged.Count > 0 && s <= merged[^1].End) merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, e));
            else merged.Add((s, e));
        }
        return merged;
    }

    private OverlayPlan PlanOverlay(OverlayClip o)
    {
        // The parts of the clip's span that survive, in order.
        var kept = new List<(int A, int B)>();
        int cursor = o.Start;
        foreach (var (s, e) in _removed)
        {
            if (e <= o.Start) continue;
            if (s >= o.End) break;
            if (s > cursor) kept.Add((cursor, s));
            cursor = Math.Max(cursor, e);
        }
        if (cursor < o.End) kept.Add((cursor, o.End));

        var pieces = new List<OverlayPiece>();
        if (o.MediaBacked)
            foreach (var (a, b) in kept) pieces.Add(new OverlayPiece(a, b, Map(a), b - a));
        else if (kept.Count > 0)                                               // a callout, image or title: one piece, shortened by what was cut inside it
            pieces.Add(new OverlayPiece(o.Start, o.End, Map(o.Start), kept.Sum(k => k.B - k.A)));
        return new OverlayPlan(o, pieces);
    }
}

public sealed class NoSpeechException() : Exception("No speech was found in this clip, so there is nothing to clean.");
