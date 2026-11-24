using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Tests.Project;

internal static class SyntheticSplitProject
{
    /// <summary>
    /// A project whose first track holds several clips split from one 600-frame recording segment, the way a split
    /// in Camtasia leaves them. Each clip is (timeline start, first stitched frame, length) in frames.
    /// </summary>
    public static string Clips(params (int start, int mediaStart, int length)[] clips)
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 600, 0)], 0, 600));
        var scene = (JsonObject)root["timeline"]!["sceneTrack"]!["scenes"]![0]!;
        var medias = (JsonArray)scene["csml"]!["tracks"]![0]!["medias"]!;
        var template = (JsonObject)medias[0]!;
        long next = 1000;
        medias.Clear();
        foreach (var (start, mediaStart, length) in clips)
        {
            var clip = (JsonObject)template.DeepClone();
            ProjectJson.ReassignIds(clip, () => next++);
            clip["start"] = start; clip["duration"] = length; clip["mediaStart"] = mediaStart; clip["mediaDuration"] = length;
            medias.Add(clip);
        }
        scene["duration"] = clips.Max(c => c.start + c.length) / 30.0;
        return root.ToJsonString();
    }
}
