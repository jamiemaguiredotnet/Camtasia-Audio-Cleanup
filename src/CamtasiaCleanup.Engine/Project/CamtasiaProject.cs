using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamtasiaCleanup.Engine.Project;

/// <summary>A .tscproj held as a <see cref="JsonNode"/> tree so unknown fields round-trip untouched.</summary>
public sealed class CamtasiaProject
{
    private CamtasiaProject(string? path, JsonObject root)
    {
        FilePath = path;
        Root = root;
    }

    public string? FilePath { get; }
    public JsonObject Root { get; }

    // ---- load / save ---------------------------------------------------------------------------------------

    public static CamtasiaProject Load(string path)
    {
        string text;
        try { text = File.ReadAllText(path, Encoding.UTF8); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new ProjectFormatException($"Could not read the project file: {ex.Message}"); }
        return Parse(text, path);
    }

    public static CamtasiaProject Parse(string json, string? path = null)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { throw new ProjectFormatException($"This is not a valid Camtasia project (JSON error: {ex.Message})."); }
        if (node is not JsonObject root || root["timeline"] is null || root["sourceBin"] is null)
            throw new ProjectFormatException("This does not look like a Camtasia project (.tscproj): no timeline or source bin was found.");
        return new CamtasiaProject(path, root);
    }

    /// <summary>Serialises with indentation. Number tokens and string values are written exactly as they were read.</summary>
    public string ToJson() => Root.ToJsonString(ProjectJson.WriteOptions);

    /// <summary>Writes to a new file. Refuses to overwrite the project this instance was loaded from.</summary>
    public void Save(string path)
    {
        if (FilePath is not null && string.Equals(Path.GetFullPath(FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to overwrite the input project. Outputs go to a new '-cleaned' file.");
        File.WriteAllText(path, ToJson(), new UTF8Encoding(false));
    }

    public CamtasiaProject Clone() => new(null, (JsonObject)Root.DeepClone());

    // ---- structure -----------------------------------------------------------------------------------------

    public int EditRate => Root["editRate"] is { } n ? ProjectJson.AsInt(n, "editRate") : 30;

    public JsonArray SourceBin => ProjectJson.Arr(Root["sourceBin"], "sourceBin");

    public JsonObject Scene
    {
        get
        {
            var scenes = ProjectJson.Arr(ProjectJson.Obj(ProjectJson.Obj(Root["timeline"], "timeline")["sceneTrack"], "timeline.sceneTrack")["scenes"], "scenes");
            if (scenes.Count != 1) throw new UnsupportedProjectException($"This project has {scenes.Count} scenes. Only projects with a single scene are supported.");
            return ProjectJson.Obj(scenes[0], "scene");
        }
    }

    public JsonArray Tracks => ProjectJson.Arr(ProjectJson.Obj(Scene["csml"], "csml")["tracks"], "tracks");

    public JsonArray? TrackAttributes => ProjectJson.Obj(Root["timeline"], "timeline")["trackAttributes"] as JsonArray;

    /// <summary>Finds the sourceBin entry with the given id.</summary>
    public JsonObject? FindSource(long id) =>
        SourceBin.OfType<JsonObject>().FirstOrDefault(s => ProjectJson.TryGetWhole(s["id"], out long l) && l == id);

    /// <summary>The recording path stored in the project (may be relative to the project folder).</summary>
    public string? GetRecordingPath(ClipModel clip) => FindSource(clip.VideoSourceId)?["src"]?.GetValue<string>();

    /// <summary>Resolves a stored media path against the project folder; returns it unchanged if already absolute.</summary>
    public string ResolveMediaPath(string stored)
    {
        string normalised = stored.Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalised) || FilePath is null) return normalised;
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FilePath))!, normalised));
    }

    public string DisplayName
    {
        get
        {
            var title = Root["metadata"]?["Title"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(title)) return title!;
            return FilePath is null ? "(unsaved)" : Path.GetFileNameWithoutExtension(FilePath);
        }
    }

    // ---- the clips -------------------------------------------------------------------------------------

    /// <summary>
    /// Validates that the project is the simple shape this tool supports and returns a view of its clip.
    /// Throws <see cref="UnsupportedProjectException"/> with a plain-language reason otherwise.
    /// </summary>
    /// <param name="allowCleanedAudioTrack">
    /// Set when reading a project this tool wrote: its second track then legitimately holds the cleaned-audio clip(s).
    /// Leave false for input projects, where anything on another track is rejected.
    /// </param>
    public ClipModel GetClip(bool allowCleanedAudioTrack = false)
    {
        var clips = GetClips(allowCleanedAudioTrack);
        if (clips.Count > 1) throw new UnsupportedProjectException($"The first track holds {clips.Count} clips, but a single clip was expected here.");
        return clips[0];
    }

    /// <summary>
    /// The clips on the first track in timeline order. They may come from different recordings and may be audio-only;
    /// they must not overlap. Gaps between them are fine. Clips on the other tracks are read by <see cref="GetOverlays"/>.
    /// </summary>
    public IReadOnlyList<ClipModel> GetClips(bool allowCleanedAudioTrack = false)
    {
        var tracks = Tracks;
        var track0 = tracks.OfType<JsonObject>().FirstOrDefault(t => (t["trackIndex"] is { } ti ? ProjectJson.AsInt(ti, "trackIndex") : tracks.IndexOf(t)) == 0)
            ?? throw new ProjectFormatException("The project has no first track.");

        var medias = ProjectJson.Arr(track0["medias"], "track 0 medias");
        if (medias.Count == 0) throw new UnsupportedProjectException("The first track is empty: there is no clip to clean.");

        // Clips with no audio of their own (a screen recording made without sound, a title) have nothing to clean:
        // they are carried along like the clips on the other tracks.
        var firstTrack = medias.Select((m, i) => ProjectJson.Obj(m, $"clip {i + 1}")).Where(IsCleanable).OrderBy(n => ProjectJson.GetInt(n, "start")).Select(n => (Node: n, Track: 0)).ToList();

        // A video imported on its own (a screen recording exported as an mp4) has no sound, and the voice-over is a separate audio clip
        // from a Camtasia recording: on a track above the video, or on the first track once it has been split into plain clips. Those
        // audio clips are then what gets cleaned; the video is carried along and cut with them, like b-roll.
        var nodes = firstTrack.Count > 0 ? firstTrack : FindNarrationClips();
        if (nodes.Count == 0) throw new UnsupportedProjectException(NothingToCleanMessage());
        var clips = new List<ClipModel>();
        for (int i = 0; i < nodes.Count; i++)
        {
            try { clips.Add(BuildClip(nodes[i].Node, i, nodes.Count > 1 ? $"clip {i + 1}" : "the clip", nodes[i].Track)); }
            catch (UnsupportedProjectException ex) when (nodes.Count > 1)
            {
                throw new UnsupportedProjectException($"Clip {i + 1} of {nodes.Count}: {ex.Message}");
            }
        }

        for (int i = 1; i < clips.Count; i++)
            if (clips[i].TimelineStart < clips[i - 1].TimelineStart + clips[i - 1].MediaDuration)
                throw new UnsupportedProjectException($"Clips {i} and {i + 1} overlap on the timeline. Clips on the first track must not overlap.");
        return clips;
    }

    /// <summary>
    /// The audio clips that are the narration of a project whose first track has no clip with sound of its own: audio-only clips (a
    /// plain audio clip or a stitched one) on any track that play a Camtasia recording (.trec). Music and other audio files are left
    /// alone, as they are for <see cref="FindAudioCompanions"/>, because cleaning them would be wrong. In timeline order.
    /// </summary>
    private List<(JsonObject Node, int Track)> FindNarrationClips()
    {
        var found = new List<(JsonObject Node, int Track)>();
        foreach (var t in Tracks.OfType<JsonObject>())
        {
            int index = TrackIndexOf(t);
            if (t["medias"] is not JsonArray medias) continue;
            foreach (var m in medias.OfType<JsonObject>())
                if (AudioCompanion.TryRead(m, index) is { } c && IsCameraRecording(c.SourceId)) found.Add((m, index));
        }
        return found.OrderBy(f => ProjectJson.GetInt(f.Node, "start")).ToList();
    }

    private int TrackIndexOf(JsonObject track) => track["trackIndex"] is { } ti ? ProjectJson.AsInt(ti, "trackIndex") : Tracks.IndexOf(track);

    /// <summary>True if the source is a Camtasia recording (.trec): a voice-over or pickup, not music.</summary>
    private bool IsCameraRecording(long sourceId) =>
        FindSource(sourceId)?["src"]?.GetValue<string>() is { } src && src.EndsWith(".trec", StringComparison.OrdinalIgnoreCase);

    /// <summary>The clips that get cleaned, as nodes (never throws; empty when there are none).</summary>
    private HashSet<JsonObject> ClipNodes()
    {
        var set = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
        var track0 = Tracks.OfType<JsonObject>().FirstOrDefault(t => TrackIndexOf(t) == 0);
        if (track0?["medias"] is JsonArray medias)
            foreach (var m in medias.OfType<JsonObject>().Where(IsCleanable)) set.Add(m);
        if (set.Count == 0)
            foreach (var (node, _) in FindNarrationClips()) set.Add(node);
        return set;
    }

    private string NothingToCleanMessage()
    {
        const string basic = "None of the clips on the first track has audio, so there is nothing to clean.";
        // Audio that is not a Camtasia recording could be music, so it is not picked as the narration.
        var others = Tracks.OfType<JsonObject>().Where(t => t["medias"] is JsonArray)
            .SelectMany(t => ((JsonArray)t["medias"]!).OfType<JsonObject>().Select(m => AudioCompanion.TryRead(m, TrackIndexOf(t)))).Count(c => c is not null);
        return others == 0
            ? basic
            : basic + $" There {(others == 1 ? "is 1 audio clip" : $"are {others} audio clips")} in the project, but none plays a Camtasia recording (.trec), so " +
              "they could be music and are not treated as the narration. Use a voice-over from a Camtasia recording, or import the video with its audio.";
    }

    /// <summary>
    /// Every clip that is not cleaned: b-roll, overlays, music, callouts and pictures on any track (including a video with no sound on
    /// the first track), and in a project this tool wrote, the cleaned audio. They are moved and cut so they stay lined up with the
    /// clips that are cleaned.
    /// </summary>
    public IReadOnlyList<OverlayClip> GetOverlays()
    {
        var tracks = Tracks;
        var list = new List<OverlayClip>();
        var cleaned = ClipNodes();
        foreach (var t in tracks.OfType<JsonObject>())
        {
            int index = t["trackIndex"] is { } ti ? ProjectJson.AsInt(ti, "trackIndex") : tracks.IndexOf(t);
            if (t["medias"] is not JsonArray medias) continue;
            foreach (var m in medias.OfType<JsonObject>().Where(m => !cleaned.Contains(m)))
            {
                string type = m["_type"]?.GetValue<string>() ?? "";
                bool mediaBacked = OverlayClip.MediaBackedTypes.Contains(type);
                if (mediaBacked) RejectSpeedChange(m, $"a clip on track {index + 1}");
                var warnings = new List<string>();
                if (mediaBacked && m["animationTracks"] is JsonObject { Count: > 0 })
                    warnings.Add($"A clip on track {index + 1} has animations; they are kept but not re-timed to the cuts.");
                list.Add(new OverlayClip
                {
                    Node = m, TrackIndex = index, Type = type, MediaBacked = mediaBacked,
                    Start = ProjectJson.GetInt(m, "start"), Duration = ProjectJson.GetInt(m, "duration"),
                    Warnings = warnings,
                });
            }
        }
        return list.OrderBy(o => o.TrackIndex).ThenBy(o => o.Start).ToList();
    }

    /// <summary>
    /// The file name of the cleaned audio an earlier run of this tool left in the project, or null if there is none. It is an audio
    /// clip on a track above the first whose name (or whose source file's name) ends in "-cleaned-audio" or "-cleaned-audio-N" (optionally followed by "-narration" or "-system"),
    /// the names <see cref="CamtasiaCleanup.Engine.Session.CleanupSession.OutputPath"/> gives it. Music and other audio on those
    /// tracks does not match.
    /// </summary>
    public string? FindEarlierCleanedAudio()
    {
        foreach (var t in Tracks.OfType<JsonObject>())
        {
            int index = t["trackIndex"] is { } ti ? ProjectJson.AsInt(ti, "trackIndex") : Tracks.IndexOf(t);
            if (index == 0 || t["medias"] is not JsonArray medias) continue;
            foreach (var m in medias.OfType<JsonObject>().Where(m => m["_type"]?.GetValue<string>() == "AMFile"))
            {
                var names = new List<string?> { m["attributes"]?["ident"]?.GetValue<string>() };
                if (ProjectJson.TryGetWhole(m["src"], out long id) && FindSource(id)?["src"]?.GetValue<string>() is { } src)
                    names.Add(System.IO.Path.GetFileNameWithoutExtension(src.Replace('\\', '/')));
                foreach (var name in names)
                    if (name is not null && CleanedAudioName.IsMatch(name)) return name;
            }
        }
        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex CleanedAudioName = new(@"-cleaned-audio(-\d+)?(-narration|-system)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Audible audio-only clips on the tracks above the first that overlap the window [<paramref name="start"/>, <paramref name="start"/> + <paramref name="length"/>)
    /// and carry narration: they play the clip's own recording, or any Camtasia recording (a .trec: a voice-over or pickup
    /// recorded separately). Music and other audio files are not narration and are left alone. A clip with Gain 0 is silent and ignored.
    /// </summary>
    public IReadOnlyList<AudioCompanion> FindAudioCompanions(int start, int length, long clipAudioSource)
    {
        var found = new List<AudioCompanion>();
        var cleaned = ClipNodes();                                     // a clip being cleaned is never another clip's companion
        foreach (var t in Tracks.OfType<JsonObject>())
        {
            int index = t["trackIndex"] is { } ti ? ProjectJson.AsInt(ti, "trackIndex") : Tracks.IndexOf(t);
            if (index == 0 || t["medias"] is not JsonArray medias) continue;
            foreach (var m in medias.OfType<JsonObject>())
            {
                if (cleaned.Contains(m)) continue;
                var c = AudioCompanion.TryRead(m, index);
                if (c is null || c.Gain == 0 || c.End <= start || c.Start >= start + length) continue;
                bool narration = c.SourceId == clipAudioSource ||
                    (FindSource(c.SourceId)?["src"]?.GetValue<string>() is { } src && src.EndsWith(".trec", StringComparison.OrdinalIgnoreCase));
                if (narration) found.Add(c);
            }
        }
        return found.OrderBy(c => c.Start).ToList();
    }

    /// <summary>
    /// The position among a recording's audio streams (0 = the first) of Camtasia's <paramref name="trackNumber"/>, which counts
    /// every track of the source with the video first. A recording with one audio stream, or a track number it cannot place, gives 0.
    /// </summary>
    public int AudioStreamOrdinal(long sourceId, int trackNumber)
    {
        if (FindSource(sourceId)?["sourceTracks"] is not JsonArray tracks) return 0;
        var list = tracks.OfType<JsonObject>().ToList();
        if (trackNumber < 0 || trackNumber >= list.Count || ProjectJson.IntOr(list[trackNumber]["type"], -1) != 2) return 0;
        return list.Take(trackNumber).Count(x => ProjectJson.IntOr(x["type"], -1) == 2);
    }

    /// <summary>True for a clip on the first track that has sound to clean: a recording with audio, or audio pieces.</summary>
    private static bool IsCleanable(JsonObject node)
    {
        switch (node["_type"]?.GetValue<string>())
        {
            case "StitchedMedia":
                return node["medias"] is JsonArray segs && segs.OfType<JsonObject>().Any(s =>
                    s["_type"]?.GetValue<string>() == "AMFile" || (s["_type"]?.GetValue<string>() == "UnifiedMedia" && s["audio"] is JsonObject));
            case "UnifiedMedia":
                return node["audio"] is JsonObject;
            default:
                return false;
        }
    }

    private ClipModel BuildClip(JsonObject node, int clipIndex, string what, int trackIndex = 0)
    {
        string type = node["_type"]?.GetValue<string>() ?? "";
        int editRate = EditRate;
        var warnings = new List<string>();

        RejectSpeedChange(node, what);
        string cap = char.ToUpperInvariant(what[0]) + what[1..];
        if (node["effects"] is JsonArray { Count: > 0 }) warnings.Add($"{cap} has effects; they are kept but not re-timed to the cuts.");
        if (node["animationTracks"] is JsonObject { Count: > 0 }) warnings.Add($"{cap} has animations; they are kept but not re-timed to the cuts.");

        // A plain audio clip's own volume keyframes are not in the stitched coordinates the planner uses, so they are not applied.
        var volume = type == "AMFile" ? [] : ReadVolume(node);
        if (type == "AMFile" && node["parameters"]?["volume"]?["keyframes"] is JsonArray vk &&
            vk.OfType<JsonObject>().Any(k => ProjectJson.TryGetNumber(k["value"], out double v) && Math.Abs(v - 1.0) > 1e-9))
            warnings.Add($"{cap} has volume changes that are not applied to the cleaned audio.");
        List<SegmentInfo> segments;
        int mediaStart, mediaDuration, start = ProjectJson.GetInt(node, "start");
        bool stitched;

        if (type == "StitchedMedia")
        {
            stitched = true;
            var segNodes = ProjectJson.Arr(node["medias"], "clip segments");
            if (segNodes.Count == 0) throw new ProjectFormatException("The stitched clip has no segments.");
            segments = segNodes.Select((n, i) => ReadSegment(ProjectJson.Obj(n, $"segment {i}"), i)).ToList();
            mediaStart = ProjectJson.GetInt(node, "mediaStart");
            mediaDuration = ProjectJson.GetInt(node, "mediaDuration");
        }
        else if (type == "UnifiedMedia")
        {
            // A lone UnifiedMedia is treated as a stitched clip with one segment that starts at local frame 0. In files
            // Camtasia wrote, its own mediaStart/mediaDuration describe the whole source (601 frames for a 164 frame
            // clip), and the visible part is in the video/audio children (their mediaStart and duration).
            stitched = false;
            segments = [ReadSegment(node, 0, loneClip: true)];
            mediaStart = segments[0].Start;
            mediaDuration = segments[0].Duration;
        }
        else if (type == "AMFile")
        {
            // A voice-over that is one plain audio clip (not yet split in Camtasia). Camtasia keeps a cut audio clip as a StitchedMedia
            // whose first piece begins at frame 0 of the recording, the head of the clip hidden by the stitched clip's own mediaStart.
            // So model it that way: one piece covering the recording from frame 0 to the end of what the clip plays, and the clip's own
            // trim as the window. The writer then wraps the pieces in a StitchedMedia, as Camtasia would.
            stitched = false;
            int sourceStart = ProjectJson.GetInt(node, "mediaStart"), length = ProjectJson.GetInt(node, "duration");
            segments = [new SegmentInfo(0, sourceStart + length, 0, 0, node)];
            mediaStart = sourceStart;
            mediaDuration = length;
        }
        else throw new UnsupportedProjectException($"The clip on the first track is a '{type}', which is not supported. Expected a recording imported into Camtasia (StitchedMedia or UnifiedMedia).");

        foreach (var s in segments) RejectSpeedChange(s.Node, "a segment");

        var videoSrc = segments.Select(s => s.AudioOnly ? ProjectJson.GetInt(s.Node, "src") : ProjectJson.GetInt(ProjectJson.Obj(s.Node["video"], "video"), "src")).Distinct().ToList();
        var audioSrc = segments.Select(s => s.AudioOnly ? ProjectJson.GetInt(s.Node, "src") : ProjectJson.GetInt(ProjectJson.Obj(s.Node["audio"], "audio"), "src")).Distinct().ToList();
        if (videoSrc.Count != 1 || audioSrc.Count != 1)
            throw new UnsupportedProjectException("The clip is built from more than one recording. Only a single recording is supported.");

        if (mediaDuration <= 0) throw new ProjectFormatException("The clip has no duration.");
        if (segments[0].Start != 0)
            throw new UnsupportedProjectException("The clip's first segment does not start at the beginning of the stitched media.");
        for (int i = 1; i < segments.Count; i++)
            if (segments[i].Start != segments[i - 1].End)
                throw new UnsupportedProjectException("The clip's segments are not contiguous (there is a gap or overlap in the stitched media).");

        int audioTrack = segments.FirstOrDefault(s => !s.AudioOnly) is { } withVideo
            ? ProjectJson.IntOr(withVideo.Node["audio"]?["trackNumber"], 1)
            : ProjectJson.IntOr(segments[0].Node["trackNumber"], 1);
        var companions = FindAudioCompanions(start, mediaDuration, audioSrc[0]);
        if (companions.Count > 0)
        {
            var uncovered = Enumerable.Range(start, mediaDuration).Count(f => companions.All(c => c.SourceFrameAt(f) is null));
            if (uncovered > 0)
                warnings.Add($"The separate audio clips for {what} do not cover {uncovered / (double)editRate:0.0} s of it; that part of the cleaned audio has no narration.");
            if (companions.Any(c => c.HasVolumeChanges))
                warnings.Add($"A separate audio clip for {what} has volume changes that are not applied to the cleaned audio.");
        }

        return new ClipModel
        {
            AudioTrackNumber = audioTrack,
            Companions = companions,
            Node = node,
            Index = clipIndex,
            TrackIndex = trackIndex,
            IsStitched = stitched,
            EditRate = editRate,
            Segments = segments,
            TimelineStart = start,
            MediaStart = mediaStart,
            MediaDuration = mediaDuration,
            Volume = volume,
            VideoSourceId = videoSrc[0],
            AudioSourceId = audioSrc[0],
            Warnings = warnings,
        };
    }

    /// <param name="loneClip">
    /// True when the UnifiedMedia is itself the clip on the track (no StitchedMedia around it). Its own start is then
    /// the timeline position, so the stitched-local position comes from the video child instead.
    /// </param>
    private static SegmentInfo ReadSegment(JsonObject unified, int index, bool loneClip = false)
    {
        // An audio-only piece (the picture was removed in Camtasia) is a bare AMFile with its own timing.
        if (!loneClip && unified["_type"]?.GetValue<string>() == "AMFile")
            return new SegmentInfo(ProjectJson.GetInt(unified, "start"), ProjectJson.GetInt(unified, "duration"),
                ProjectJson.GetInt(unified, "mediaStart"), ProjectJson.GetInt(unified, "mediaStart"), unified);
        if (unified["_type"]?.GetValue<string>() != "UnifiedMedia")
            throw new UnsupportedProjectException($"Segment {index + 1} is a '{unified["_type"]}', not a recording segment. Only plain recordings are supported.");
        var video = ProjectJson.Obj(unified["video"], "segment video");
        var audio = unified["audio"] as JsonObject
            ?? throw new UnsupportedProjectException("This recording has no audio track, so there is nothing to clean.");
        var timing = loneClip ? video : unified;
        // A lone clip carries timeline positions in its children, so take its start relative to the clip itself.
        int localStart = loneClip ? ProjectJson.GetInt(video, "start") - ProjectJson.GetInt(unified, "start") : ProjectJson.GetInt(timing, "start");
        return new SegmentInfo(
            localStart,
            ProjectJson.GetInt(timing, "duration"),
            ProjectJson.GetInt(video, "mediaStart"),
            ProjectJson.GetInt(audio, "mediaStart"),
            unified);
    }

    private static void RejectSpeedChange(JsonObject node, string what)
    {
        if (ProjectJson.TryGetNumber(node["scalar"], out double d) && Math.Abs(d - 1.0) > 1e-9)
            throw new UnsupportedProjectException($"Speed changes are not supported ({what} has a speed of {d:0.###}x).");
        if (node["metadata"]?["clipSpeedAttribute"] is JsonValue m && m.TryGetValue(out bool b) && b)
            throw new UnsupportedProjectException($"Speed changes are not supported ({what} has a clip speed set).");
        foreach (var child in new[] { node["video"], node["audio"] })
            if (child is JsonObject c && ProjectJson.TryGetNumber(c["scalar"], out double cd) && Math.Abs(cd - 1.0) > 1e-9)
                throw new UnsupportedProjectException($"Speed changes are not supported ({what} has a speed of {cd:0.###}x).");
    }

    private static List<VolumeKey> ReadVolume(JsonObject node)
    {
        var keys = new List<VolumeKey>();
        if ((node["parameters"] as JsonObject)?["volume"] is JsonObject volumeNode && volumeNode["keyframes"] is JsonArray arr)
            foreach (var k in arr.OfType<JsonObject>())
                keys.Add(new VolumeKey(ProjectJson.GetInt(k, "time"), ProjectJson.AsDouble(k["value"], "volume value")));
        return keys;
    }
}
