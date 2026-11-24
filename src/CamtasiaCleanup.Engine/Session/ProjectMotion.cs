using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Engine.Session;

/// <summary>
/// How much of the screen is changing at a moment of the project timeline, looking at whichever recording is actually on
/// screen there (b-roll on a higher track hides the clip underneath; audio-only narration has no picture of its own).
/// </summary>
public sealed class ProjectMotion(TimelineVideo video, IReadOnlyDictionary<long, MotionAnalysis> motions)
{
    /// <summary>Percent of pixels changing at the project frame (fractions allowed), or null if nothing with a known picture is on screen.</summary>
    public double? PercentAt(double projectFrame)
    {
        if (video.SourceAt(projectFrame) is not { } at || !motions.TryGetValue(at.Source, out var m) || m.Percent.Length == 0) return null;
        int i = Math.Min((int)(at.Seconds * MotionAnalysis.Fps), m.Percent.Length - 1);
        return i >= 0 ? m.Percent[i] : null;
    }

    public bool IsMoving(double projectFrame) => PercentAt(projectFrame) is { } p && p > DetectionRules.MotionPercent;
}
