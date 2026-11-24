using System.Text.Json;
using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Engine.Export;

/// <summary>
/// Checks an output project against the rules Camtasia needs: contiguous in-range segments, whole-number times, unique
/// ids, and the cleaned audio lined up with the clip. Run on every export so a bug cannot silently write a broken file.
/// </summary>
public static class OutputVerifier
{
    private static readonly string[] WholeNumberKeys = ["start", "duration", "mediaStart", "mediaDuration", "time", "endTime", "src", "trackNumber", "id"];

    public static IReadOnlyList<string> Check(CamtasiaProject output, long? wavSamples = null, int? wavSampleRate = null) =>
        Check(output, wavSamples is { } n && wavSampleRate is { } sr ? new (long Samples, int SampleRate)[] { (n, sr) } : null);

    /// <param name="wavs">Sample count and rate of each clip's cleaned audio file, in clip order, if they are to be checked too.</param>
    public static IReadOnlyList<string> Check(CamtasiaProject output, IReadOnlyList<(long Samples, int SampleRate)>? wavs)
    {
        var problems = new List<string>();
        IReadOnlyList<ClipModel> clips;
        try { clips = output.GetClips(allowCleanedAudioTrack: true); }
        catch (Exception ex) when (ex is UnsupportedProjectException or ProjectFormatException)
        {
            return [$"The output project cannot be read back: {ex.Message}"];
        }

        // The cleaned audio of a clip is an AMFile on a track above the first that starts and ends exactly with the clip.
        var audioClips = output.Tracks.OfType<JsonObject>()
            .Where(t => ProjectJson.IntOr(t["trackIndex"], -1) >= 1)
            .SelectMany(t => (t["medias"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .Where(m => m["_type"]?.GetValue<string>() == "AMFile")
            .ToList();
        if (wavs is not null && wavs.Count != clips.Count) problems.Add("The number of cleaned audio files does not match the number of clips.");

        for (int i = 0; i < clips.Count; i++)
        {
            string label = clips.Count > 1 ? $"Clip {i + 1}: " : "";
            var found = new List<string>();
            CheckClip(clips[i], output, audioClips.FirstOrDefault(a => ProjectJson.IntOr(a["start"], -1) == clips[i].TimelineStart && ProjectJson.IntOr(a["duration"], -1) == clips[i].MediaDuration), wavs is not null && i < wavs.Count ? wavs[i] : null, found);
            problems.AddRange(found.Select(p => label + p));
        }

        foreach (var dup in ProjectJson.AllIds(output.Root).GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key).Take(5))
            problems.Add($"Id {dup} is used more than once.");

        foreach (var track in output.Tracks.OfType<JsonObject>())
        {
            var onTrack = (track["medias"] as JsonArray)?.OfType<JsonObject>().Select(m => (Start: ProjectJson.IntOr(m["start"], 0), End: ProjectJson.IntOr(m["start"], 0) + ProjectJson.IntOr(m["duration"], 0))).OrderBy(x => x.Start).ToList() ?? [];
            for (int i = 1; i < onTrack.Count; i++)
                if (onTrack[i].Start < onTrack[i - 1].End)
                    problems.Add($"Two clips overlap on track {ProjectJson.IntOr(track["trackIndex"], 0) + 1} at frame {onTrack[i].Start}.");
        }

        var attrs = output.TrackAttributes;
        if (attrs is null || attrs.Count == 0 || attrs[0] is not JsonObject a0 || a0["audioMuted"] is not JsonValue m || !m.TryGetValue(out bool muted) || !muted)
            problems.Add("The original audio track is not muted.");
        return problems;
    }

    private static void CheckClip(ClipModel clip, CamtasiaProject output, JsonObject? audioClip, (long Samples, int SampleRate)? wav, List<string> problems)
    {
        // segments: contiguous from 0, inside the recording
        if (clip.Segments[0].Start != 0) problems.Add("The first segment does not start at 0.");
        for (int i = 1; i < clip.Segments.Count; i++)
            if (clip.Segments[i].Start != clip.Segments[i - 1].End)
                problems.Add($"Segment {i + 1} does not start where segment {i} ends.");

        var source = output.FindSource(clip.VideoSourceId);
        if (source?["sourceTracks"] is JsonArray tracks &&
            tracks.OfType<JsonObject>().FirstOrDefault(t => ProjectJson.IntOr(t["type"], -1) == 0)?["range"] is JsonArray { Count: 2 } range)
        {
            int frames = ProjectJson.AsInt(range[1], "range");
            foreach (var s in clip.Segments.Where(s => !s.AudioOnly))
                if (s.VideoMediaStart < 0 || s.VideoMediaStart + s.Duration > frames + 3 || s.AudioMediaStart < 0 || s.AudioMediaStart + s.Duration > frames + 3)
                    problems.Add($"A segment at {s.Start} reads outside the recording (source frames {s.VideoMediaStart}..{s.VideoMediaStart + s.Duration} of {frames}).");
        }

        if (clip.MediaStart < 0 || clip.MediaStart + clip.MediaDuration > clip.TotalFrames)
            problems.Add("The trim window extends beyond the stitched media.");

        CheckWholeNumbers(clip.Node, "clip", problems);

        // the cleaned audio clip
        if (audioClip is null) problems.Add("The cleaned audio clip is missing from track 2.");
        else
        {
            CheckWholeNumbers(audioClip, "audio clip", problems);
            if (ProjectJson.IntOr(audioClip["duration"], -1) != clip.MediaDuration)
                problems.Add("The cleaned audio clip is not the same length as the video clip.");
            if (ProjectJson.IntOr(audioClip["start"], -1) != clip.TimelineStart)
                problems.Add("The cleaned audio clip does not start where the video clip starts.");
            if (wav is { } w)
            {
                double wavSeconds = (double)w.Samples / w.SampleRate, clipSeconds = (double)clip.MediaDuration / clip.EditRate;
                if (Math.Abs(wavSeconds - clipSeconds) > 0.010)
                    problems.Add($"The cleaned audio is {wavSeconds:0.000}s but the clip is {clipSeconds:0.000}s.");
            }
        }

        if (!ProjectWriter.OriginalClipIsSilenced(clip.Node))
            problems.Add("The original clip's Gain is not 0, so Camtasia may play it over the cleaned audio.");

        // A separate audio clip that still plays this clip's narration would be heard on top of the cleaned audio (and, if it is
        // out of step with the video, cut off at the start of each phrase). Clip.Companions lists only the audible ones.
        foreach (var c in clip.Companions)
            problems.Add($"An original audio clip on track {c.TrackIndex + 1} (at frame {c.Start}) still plays the narration at full volume, so it would be heard on top of the cleaned audio.");
    }

    private static void CheckWholeNumbers(JsonNode? node, string path, List<string> problems)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    if (WholeNumberKeys.Contains(k) && v is JsonValue jv && jv.GetValueKind() == JsonValueKind.Number)
                    {
                        string raw = jv.ToJsonString();
                        if (raw.Contains('.') || raw.Contains('E') || raw.Contains('e')) problems.Add($"{path}.{k} = {raw} must be a whole number.");
                    }
                    CheckWholeNumbers(v, $"{path}.{k}", problems);
                    if (problems.Count > 20) return;
                }
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++) CheckWholeNumbers(a[i], $"{path}[{i}]", problems);
                break;
        }
    }
}
