using System.Globalization;
using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Engine.Export;

/// <summary>The cleaned audio file as it will be referenced from the project.</summary>
/// <param name="Lane">
/// Which audio track of the output it goes on, counting from the first of the cleaned audio tracks (0). A clip whose narration is on
/// separate audio clips gets two cleaned files, the narration on lane 0 and the clip's own (system) sound on lane 1, so they stay
/// separate clips in Camtasia; every other clip has just lane 0.
/// </param>
public sealed record WavInfo(string Path, int SampleRate, int Channels, long Samples, double IntegratedLufs, double PeakLinear, int Lane = 0);

/// <summary>
/// Builds the output project from the input project and an edit plan. The input is deep-cloned and edited as a
/// <see cref="JsonNode"/> tree, so every field this tool does not know about comes through untouched.
/// </summary>
public static class ProjectWriter
{
    public static CamtasiaProject Build(CamtasiaProject input, EditPlan plan, WavInfo wav, DateTime? now = null) =>
        Build(input, new ProjectPlan([plan]), [wav], now);

    /// <summary>Builds the output project for every clip on the first track; <paramref name="wavs"/> holds one cleaned audio file per clip.</summary>
    public static CamtasiaProject Build(CamtasiaProject input, ProjectPlan project, IReadOnlyList<WavInfo> wavs, DateTime? now = null) =>
        BuildSeparated(input, project, wavs.Select(w => (IReadOnlyList<WavInfo>)[w]).ToList(), now);

    /// <summary>
    /// As <see cref="Build(CamtasiaProject, ProjectPlan, IReadOnlyList{WavInfo}, DateTime?)"/>, but each clip may have several cleaned
    /// audio files (see <see cref="WavInfo.Lane"/>), each placed on its own track above the clips.
    /// </summary>
    public static CamtasiaProject BuildSeparated(CamtasiaProject input, ProjectPlan project, IReadOnlyList<IReadOnlyList<WavInfo>> wavs, DateTime? now = null)
    {
        var output = input.Clone();
        var outClips = output.GetClips();
        if (outClips.Count != project.Clips.Count || wavs.Count != project.Clips.Count)
            throw new ArgumentException("The plan, the audio files and the project do not have the same number of clips.");
        if (wavs.Any(w => w.Count == 0)) throw new ArgumentException("Every clip needs at least one cleaned audio file.");
        long nextId = ProjectJson.MaxId(output.Root) + 1;
        long Alloc() => nextId++;
        var stamp = now ?? DateTime.Now;

        var outOverlays = output.GetOverlays();                       // read before the cleaned audio is added to the tracks
        if (outOverlays.Count != project.Overlays.Count)
            throw new ArgumentException("The plan does not match the clips above the first track.");

        // The cleaned audio goes on the first track above the first that is empty (or a new one), so it never lands on b-roll.
        int lanes = wavs.Max(w => w.Max(x => x.Lane)) + 1;
        var audioTracks = ChooseAudioTracks(output, lanes);
        for (int i = 0; i < outClips.Count; i++)
            BuildClip(output, outClips[i], project.Clips[i], project.NewStarts[i], wavs[i], audioTracks, Alloc, stamp);

        // Audio clips that carry the narration were replaced by the cleaned audio, so they are silenced, like the clips' own audio.
        var narration = new HashSet<JsonObject>(outClips.SelectMany(c => c.Companions).Select(c => c.Node), ReferenceEqualityComparer.Instance);
        for (int i = 0; i < outOverlays.Count; i++) ApplyOverlay(output, outOverlays[i], project.Overlays[i], Alloc, narration.Contains(outOverlays[i].Node));

        MoveAudioTracksNextToTheClips(output, audioTracks);
        MuteTrack(output, 0);
        output.Scene["duration"] = ProjectJson.Double((double)project.NewEnd / project.EditRate);
        return output;
    }

    private static void BuildClip(CamtasiaProject output, ClipModel outClip, EditPlan plan, int newStart, IReadOnlyList<WavInfo> wavs, int[] audioTracks, Func<long> Alloc, DateTime now)
    {
        // ---- the stitched media -----------------------------------------------------------------------------
        var stitched = outClip.IsStitched ? outClip.Node : WrapInStitchedMedia(output, outClip, Alloc);
        stitched["start"] = ProjectJson.Int(newStart);

        var newSegments = new JsonArray();
        foreach (var seg in plan.Segments)
        {
            var node = (JsonObject)seg.Source.Node.DeepClone();
            ProjectJson.ReassignIds(node, Alloc);
            if (seg.Source.AudioOnly)
                SetTiming(node, seg.NewStart, seg.Length, seg.AudioMediaStart, seg.Length);       // a bare audio piece has no video or audio child
            else
            {
                SetTiming(node, seg.NewStart, seg.Length, null, null);
                SetTiming(Child(node, "video"), seg.NewStart, seg.Length, seg.VideoMediaStart, seg.Length);
                SetTiming(Child(node, "audio"), seg.NewStart, seg.Length, seg.AudioMediaStart, seg.Length);
            }
            if (!outClip.IsStitched && !seg.Source.AudioOnly)
            {
                // Inside a StitchedMedia, a segment's own mediaStart/mediaDuration are not a trim: they describe the
                // whole recording (as in the stitched clips Camtasia writes), so stop using the lone clip's window.
                // (A bare audio piece is different: its mediaStart is where in the recording it plays, as set above.)
                node["mediaStart"] = ProjectJson.Int(0);
                if (RecordingFrames(output, outClip) is { } whole) node["mediaDuration"] = ProjectJson.Int(whole);
                MoveCursorSettingsOffPiece(node);
            }
            newSegments.Add(node);
        }

        // Camtasia 2019 only loads a StitchedMedia whose first piece begins at the very start of the recording (every
        // stitched clip it writes does; the head of the clip is hidden by the stitched clip's own mediaStart). A lone clip
        // that was trimmed at the head would otherwise give a first piece starting at, say, frame 207, and Camtasia
        // silently drops that clip and everything after it. So extend the first piece back to frame 0 and push the rest
        // of the clip, and the visible window, along by the same amount.
        int headOffset = 0;
        if (!outClip.IsStitched && newSegments.Count > 0 && !plan.Segments[0].Source.AudioOnly)
        {
            headOffset = Math.Max(0, Math.Min(plan.Segments[0].VideoMediaStart, plan.Segments[0].AudioMediaStart));
            if (headOffset > 0)
            {
                for (int i = 0; i < newSegments.Count; i++)
                {
                    var node = (JsonObject)newSegments[i]!;
                    var parts = new[] { node, Child(node, "video"), Child(node, "audio") };
                    foreach (var part in parts)
                    {
                        if (i == 0)
                            part["duration"] = ProjectJson.Int(ProjectJson.AsInt(part["duration"], "duration") + headOffset);
                        else
                            part["start"] = ProjectJson.Int(ProjectJson.AsInt(part["start"], "start") + headOffset);
                    }
                    if (i == 0)
                        foreach (var part in new[] { Child(node, "video"), Child(node, "audio") })
                        {
                            part["mediaStart"] = ProjectJson.Int(ProjectJson.AsInt(part["mediaStart"], "mediaStart") - headOffset);
                            part["mediaDuration"] = ProjectJson.Int(ProjectJson.AsInt(part["mediaDuration"], "mediaDuration") + headOffset);
                        }
                }
            }
        }
        stitched["medias"] = newSegments;
        stitched["mediaStart"] = ProjectJson.Int(plan.NewMediaStart + headOffset);
        stitched["mediaDuration"] = ProjectJson.Int(plan.NewMediaDuration);
        stitched["duration"] = ProjectJson.Int(plan.NewMediaDuration);

        RewriteVolume(stitched, plan);

        // ---- the cleaned audio on its own track, original audio muted ---------------------------------------
        foreach (var wav in wavs.OrderBy(w => w.Lane))
        {
            long wavId = Alloc();
            long clipId = Alloc();
            AddWavSource(output, wav, wavId, now);
            AddWavClip(output, audioTracks[wav.Lane], newStart, plan, wav, wavId, clipId);
        }
        SilenceOriginalClip(stitched);
    }

    // ---- volume ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Re-expresses the per-frame volume in the new stitched coordinates. Level changes become a pair of keyframes
    /// (frame g-1 holding the old value, frame g the new one), which is how Camtasia stores a one-frame ramp.
    /// </summary>
    internal static List<(int Time, double Value)> RemapKeyframes(EditPlan plan)
    {
        var nvol = new double[plan.NewTotalFrames];
        foreach (var r in plan.Kept)
            for (int f = r.OldStart; f < r.OldEnd; f++) nvol[r.NewStart + (f - r.OldStart)] = plan.Volume[f];

        var keys = new List<(int, double)> { (0, nvol[0]) };
        for (int g = 1; g < nvol.Length; g++)
        {
            if (nvol[g] == nvol[g - 1]) continue;
            if (keys[^1].Item1 != g - 1) keys.Add((g - 1, nvol[g - 1]));
            keys.Add((g, nvol[g]));
        }
        return keys;
    }

    private static void RewriteVolume(JsonObject stitched, EditPlan plan)
    {
        var keys = RemapKeyframes(plan);
        bool hadVolume = stitched["parameters"]?["volume"] is JsonObject;
        if (!hadVolume && keys.All(k => k.Value == 1.0)) return;           // nothing to say: leave the clip as it was

        var parameters = stitched["parameters"] as JsonObject ?? new JsonObject();
        stitched["parameters"] = parameters;
        var volume = parameters["volume"] as JsonObject ?? new JsonObject { ["type"] = "double" };
        parameters["volume"] = volume;
        var arr = new JsonArray();
        foreach (var (t, v) in keys)
            arr.Add(new JsonObject
            {
                ["endTime"] = ProjectJson.Int(t),
                ["time"] = ProjectJson.Int(t),
                ["value"] = ProjectJson.Double(v),
                ["duration"] = ProjectJson.Int(0),
            });
        volume["keyframes"] = arr;
    }

    // ---- node helpers ----------------------------------------------------------------------------------------

    /// <summary>Length of the recording's video track in edit units, from sourceBin (null if it is not recorded there).</summary>
    private static int? RecordingFrames(CamtasiaProject project, ClipModel clip)
    {
        var tracks = project.FindSource(clip.VideoSourceId)?["sourceTracks"] as JsonArray;
        var video = tracks?.OfType<JsonObject>().FirstOrDefault(t => ProjectJson.IntOr(t["type"], -1) == 0);
        return video?["range"] is JsonArray { Count: 2 } r ? ProjectJson.AsInt(r[1], "range") : null;
    }

    private static JsonObject Child(JsonObject node, string name) => ProjectJson.Obj(node[name], name);

    private const string DefaultCursorOpacity = "default-cursor-opacity";

    /// <summary>The cursor scale a lone UnifiedMedia shows (the default of its video's cursorScale parameter), 1 if unstated.</summary>
    private static double CursorScaleOf(JsonObject unified) =>
        unified["video"]?["parameters"]?["cursorScale"]?["defaultValue"] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 1.0;

    /// <summary>
    /// A piece inside a stitched clip Camtasia writes has no cursor opacity metadata and a cursorScale default of 0; those
    /// settings sit on the stitched clip. A piece cut from a lone clip carries the lone clip's, so clear them.
    /// </summary>
    private static void MoveCursorSettingsOffPiece(JsonObject piece)
    {
        (piece["metadata"] as JsonObject)?.Remove(DefaultCursorOpacity);
        if (piece["video"]?["parameters"]?["cursorScale"] is JsonObject scale && scale.ContainsKey("defaultValue"))
            scale["defaultValue"] = ProjectJson.Double(0);
    }

    private static void SetTiming(JsonObject node, int start, int duration, int? mediaStart, int? mediaDuration)
    {
        node["start"] = ProjectJson.Int(start);
        node["duration"] = ProjectJson.Int(duration);
        if (mediaStart is not null) node["mediaStart"] = ProjectJson.Int(mediaStart.Value);
        if (mediaDuration is not null) node["mediaDuration"] = ProjectJson.Int(mediaDuration.Value);
    }

    /// <summary>A lone UnifiedMedia becomes the only segment of a new StitchedMedia that takes its place on the track.</summary>
    private static JsonObject WrapInStitchedMedia(CamtasiaProject project, ClipModel clip, Func<long> alloc)
    {
        var unified = clip.Node;
        var medias = ProjectJson.Arr(ProjectJson.Obj(project.Tracks.OfType<JsonObject>().First(t => ProjectJson.IntOr(t["trackIndex"], 0) == clip.TrackIndex), "track")["medias"], "medias");
        if (unified["_type"]?.GetValue<string>() == "AMFile") return WrapAudioInStitchedMedia(medias, clip, alloc);
        string ident = (unified["video"]?["attributes"]?["ident"])?.GetValue<string>() ?? "";

        var stitched = new JsonObject
        {
            ["id"] = ProjectJson.Int(alloc()),
            ["_type"] = "StitchedMedia",
            ["minMediaStart"] = ProjectJson.Int(0),
            ["attributes"] = new JsonObject { ["ident"] = ident, ["gain"] = ProjectJson.Double(1), ["mixToMono"] = false },
            ["parameters"] = new JsonObject
            {
                ["volume"] = new JsonObject { ["type"] = "double", ["keyframes"] = new JsonArray() },
                // As in a clip Camtasia has split itself: the stitched clip carries the cursor offsets (opacity 0 = no
                // change, scale 1), and its default-cursor-opacity metadata (below) holds the opacity the clip shows.
                ["cursorOpacity"] = ProjectJson.Double(0),
                ["cursorScale"] = ProjectJson.Double(CursorScaleOf(unified)),
            },
            ["medias"] = new JsonArray(),
            ["effects"] = new JsonArray(),
            ["start"] = ProjectJson.Int(clip.TimelineStart),
            ["duration"] = ProjectJson.Int(clip.MediaDuration),
            ["mediaStart"] = ProjectJson.Int(clip.MediaStart),
            ["mediaDuration"] = ProjectJson.Int(clip.MediaDuration),
            ["scalar"] = ProjectJson.Int(1),
            ["metadata"] = new JsonObject { ["AutoAppliedSmartFocus"] = "False", ["clipSpeedAttribute"] = false },
            ["animationTracks"] = new JsonObject(),
        };
        // The lone clip's cursor opacity lives in its metadata; a split clip keeps it on the stitched clip, not the pieces.
        if (unified["metadata"] is JsonObject uMeta && uMeta[DefaultCursorOpacity] is { } opacity)
            ((JsonObject)stitched["metadata"]!)[DefaultCursorOpacity] = opacity.DeepClone();
        int at = medias.IndexOf(unified);
        if (at < 0) throw new InvalidOperationException("The clip is no longer on the first track.");
        medias[at] = stitched;
        return stitched;
    }

    /// <summary>
    /// A plain audio clip becomes the only piece of a new StitchedMedia that takes its place on its track, laid out like the
    /// stitched audio clips Camtasia writes when an audio clip is split: no cursor opacity metadata, cursor settings at 1.
    /// </summary>
    private static JsonObject WrapAudioInStitchedMedia(JsonArray medias, ClipModel clip, Func<long> alloc)
    {
        var audio = clip.Node;
        var stitched = new JsonObject
        {
            ["id"] = ProjectJson.Int(alloc()),
            ["_type"] = "StitchedMedia",
            ["minMediaStart"] = ProjectJson.Int(0),
            ["attributes"] = new JsonObject
            {
                ["ident"] = (audio["attributes"]?["ident"])?.GetValue<string>() ?? "",
                ["gain"] = ProjectJson.Double(1),
                ["mixToMono"] = false,
            },
            ["parameters"] = new JsonObject
            {
                ["volume"] = new JsonObject { ["type"] = "double", ["keyframes"] = new JsonArray() },
                ["cursorOpacity"] = ProjectJson.Double(1),
                ["cursorScale"] = ProjectJson.Double(1),
            },
            ["medias"] = new JsonArray(),
            ["effects"] = new JsonArray(),
            ["start"] = ProjectJson.Int(clip.TimelineStart),
            ["duration"] = ProjectJson.Int(clip.MediaDuration),
            ["mediaStart"] = ProjectJson.Int(clip.MediaStart),
            ["mediaDuration"] = ProjectJson.Int(clip.MediaDuration),
            ["scalar"] = ProjectJson.Int(1),
            ["metadata"] = new JsonObject { ["clipSpeedAttribute"] = false },
            ["animationTracks"] = new JsonObject(),
        };
        int at = medias.IndexOf(audio);
        if (at < 0) throw new InvalidOperationException("The clip is no longer on its track.");
        medias[at] = stitched;
        return stitched;
    }

    // ---- the cleaned audio -----------------------------------------------------------------------------------

    private static void AddWavSource(CamtasiaProject project, WavInfo wav, long id, DateTime now)
    {
        project.SourceBin.Add(new JsonObject
        {
            ["id"] = ProjectJson.Int(id),
            ["src"] = wav.Path,
            ["rect"] = new JsonArray(0, 0, 0, 0),
            ["lastMod"] = now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture),
            ["sourceTracks"] = new JsonArray(new JsonObject
            {
                ["range"] = new JsonArray(ProjectJson.Int(0), ProjectJson.Int(wav.Samples)),     // in samples
                ["type"] = ProjectJson.Int(2),                                                   // audio
                ["editRate"] = ProjectJson.Int(wav.SampleRate),
                ["trackRect"] = new JsonArray(0, 0, 0, 0),
                ["sampleRate"] = ProjectJson.Int(wav.SampleRate),
                ["bitDepth"] = ProjectJson.Int(16),
                ["numChannels"] = ProjectJson.Int(wav.Channels),
                ["integratedLUFS"] = ProjectJson.Double(Math.Round(wav.IntegratedLufs, 4)),
                ["peakLevel"] = ProjectJson.Double(Math.Round(wav.PeakLinear, 6)),
                ["metaData"] = "",
            }),
        });
    }

    private static void AddWavClip(CamtasiaProject project, int trackIndex, int start, EditPlan plan, WavInfo wav, long srcId, long clipId)
    {
        var tracks = project.Tracks;
        var track1 = tracks.OfType<JsonObject>().FirstOrDefault(t => ProjectJson.IntOr(t["trackIndex"], -1) == trackIndex);
        if (track1 is null)
        {
            track1 = new JsonObject { ["trackIndex"] = ProjectJson.Int(trackIndex), ["medias"] = new JsonArray() };
            tracks.Add(track1);
        }
        EnsureTrackAttributes(project, trackIndex);
        int frames = plan.NewMediaDuration;
        ((JsonArray)track1["medias"]!).Add(new JsonObject
        {
            ["id"] = ProjectJson.Int(clipId),
            ["_type"] = "AMFile",
            ["src"] = ProjectJson.Int(srcId),
            ["trackNumber"] = ProjectJson.Int(0),
            ["attributes"] = new JsonObject
            {
                ["ident"] = Path.GetFileNameWithoutExtension(wav.Path),
                ["gain"] = ProjectJson.Double(1),
                ["mixToMono"] = false,
            },
            ["channelNumber"] = string.Join(",", Enumerable.Range(0, wav.Channels)),
            ["effects"] = new JsonArray(),
            ["start"] = ProjectJson.Int(start),
            ["duration"] = ProjectJson.Int(frames),
            ["mediaStart"] = ProjectJson.Int(0),
            ["mediaDuration"] = ProjectJson.Int(frames),
            ["scalar"] = ProjectJson.Int(1),
            ["metadata"] = new JsonObject { ["clipSpeedAttribute"] = false },
            ["animationTracks"] = new JsonObject(),
        });
    }

    /// <summary>
    /// Sets the original clip's Gain to 0 (the "Gain" slider in Camtasia's audio properties). The track flag
    /// <c>audioMuted</c> alone was not honoured by Camtasia 2019, which played the original audio on top of the cleaned
    /// audio until the user muted it by hand. Gain is a plain clip attribute every version reads. The user's own volume
    /// keyframes are left as they are, so the original can be brought back by raising Gain again.
    /// </summary>
    private static void SilenceOriginalClip(JsonObject stitched)
    {
        var attributes = stitched["attributes"] as JsonObject ?? new JsonObject();
        stitched["attributes"] = attributes;
        attributes["gain"] = ProjectJson.Double(0);
    }

    internal static bool OriginalClipIsSilenced(JsonObject stitched) =>
        stitched["attributes"]?["gain"] is JsonValue g && g.TryGetValue(out double v) && v == 0.0;

    // ---- other tracks ----------------------------------------------------------------------------------------

    /// <summary>
    /// The track for the cleaned audio: track 2 (index 1) if it is empty, otherwise a new track after the last one, which
    /// <see cref="MoveAudioTrackNextToTheClips"/> moves into place once everything else has been written.
    /// </summary>
    private static int[] ChooseAudioTracks(CamtasiaProject project, int count)
    {
        var tracks = project.Tracks.OfType<JsonObject>().ToList();
        bool EmptyTrack(int index) =>
            tracks.FirstOrDefault(t => ProjectJson.IntOr(t["trackIndex"], -1) == index) is { } t && (t["medias"] as JsonArray)?.Count is null or 0;
        int first = Enumerable.Range(1, count).All(EmptyTrack)
            ? 1
            : Math.Max(1, tracks.Select(t => ProjectJson.IntOr(t["trackIndex"], 0)).DefaultIfEmpty(0).Max() + 1);
        return Enumerable.Range(first, count).ToArray();
    }

    /// <summary>
    /// Puts the cleaned audio on track 2, directly above the clips it belongs to, and moves b-roll, callouts and anything else
    /// that was there up by one. Camtasia 2019 played the cleaned audio when it sat on track 2 but stayed silent when it sat
    /// at the top of a project that had b-roll and callouts below it (found by opening exports in Camtasia).
    /// </summary>
    private static void MoveAudioTracksNextToTheClips(CamtasiaProject project, int[] audioTracks)
    {
        if (audioTracks[0] == 1) return;                                       // already directly above the clips (they are consecutive)
        int n = audioTracks.Length;
        var tracks = project.Tracks;
        var audio = audioTracks.Select(a => tracks.OfType<JsonObject>().First(t => ProjectJson.IntOr(t["trackIndex"], -1) == a)).ToList();
        foreach (var a in audio) tracks.Remove(a);
        foreach (var t in tracks.OfType<JsonObject>())
        {
            int index = ProjectJson.IntOr(t["trackIndex"], 0);
            if (index >= 1) t["trackIndex"] = ProjectJson.Int(index + n);
        }
        for (int k = 0; k < n; k++)
        {
            audio[k]["trackIndex"] = ProjectJson.Int(1 + k);
            tracks.Insert(Math.Min(1 + k, tracks.Count), audio[k]);
        }

        // trackAttributes line up with the tracks by position: the audio tracks' entries move with them
        var attrs = ProjectJson.Obj(project.Root["timeline"], "timeline")["trackAttributes"] as JsonArray;
        if (attrs is not null && audioTracks[^1] < attrs.Count)
        {
            var entries = audioTracks.Select(a => attrs[a]).ToList();
            for (int k = n - 1; k >= 0; k--) attrs.RemoveAt(audioTracks[k]);
            for (int k = 0; k < n; k++) attrs.Insert(1 + k, entries[k]);
        }
    }

    /// <summary>
    /// Replaces an overlay with what survives of it. A clip that plays a recording is cut where time was removed (so it
    /// can come out as several pieces, each starting at the right place in its recording); a callout, title or image is
    /// moved and shortened as one. A clip that is entirely inside removed time is dropped.
    /// </summary>
    private static void ApplyOverlay(CamtasiaProject output, OverlayClip original, OverlayPlan plan, Func<long> alloc, bool silence = false)
    {
        var medias = output.Tracks.OfType<JsonObject>()
            .Where(t => ProjectJson.IntOr(t["trackIndex"], -1) == original.TrackIndex)
            .Select(t => t["medias"] as JsonArray).First(m => m is not null && m.Contains(original.Node))!;
        int at = medias.IndexOf(original.Node);
        medias.RemoveAt(at);

        for (int i = 0; i < plan.Pieces.Count; i++)
        {
            var piece = plan.Pieces[i];
            var node = (JsonObject)original.Node.DeepClone();
            if (i > 0) ProjectJson.ReassignIds(node, alloc);
            int offset = piece.OldStart - original.Start;                      // how far into the clip this piece begins
            node["start"] = ProjectJson.Int(piece.NewStart);
            node["duration"] = ProjectJson.Int(piece.NewLength);
            if (silence) SilenceOriginalClip(node);
            if (original.MediaBacked)
            {
                if (original.Type == "UnifiedMedia")
                {
                    foreach (var name in new[] { "video", "audio" })
                        if (node[name] is JsonObject child) SetTiming(child, piece.NewStart, piece.NewLength, ProjectJson.IntOr(child["mediaStart"], 0) + offset, piece.NewLength);
                }
                else
                {
                    node["mediaStart"] = ProjectJson.Int(ProjectJson.IntOr(node["mediaStart"], 0) + offset);
                    node["mediaDuration"] = ProjectJson.Int(piece.NewLength);
                }
            }
            medias.Insert(at + i, node);
        }
    }

    private static void EnsureTrackAttributes(CamtasiaProject project, int index)
    {
        var timeline = ProjectJson.Obj(project.Root["timeline"], "timeline");
        var attrs = timeline["trackAttributes"] as JsonArray ?? new JsonArray();
        timeline["trackAttributes"] = attrs;
        while (attrs.Count <= Math.Max(index, project.Tracks.Count - 1))
            attrs.Add(new JsonObject
            {
                ["ident"] = "",
                ["audioMuted"] = false,
                ["videoHidden"] = false,
                ["magnetic"] = false,
                ["metadata"] = new JsonObject { ["IsLocked"] = "False", ["WinTrackHeight"] = "56" },
            });
    }

    private static void MuteTrack(CamtasiaProject project, int index)
    {
        var timeline = ProjectJson.Obj(project.Root["timeline"], "timeline");
        var attrs = timeline["trackAttributes"] as JsonArray ?? new JsonArray();
        timeline["trackAttributes"] = attrs;
        while (attrs.Count <= Math.Max(index, project.Tracks.Count - 1))
            attrs.Add(new JsonObject
            {
                ["ident"] = "",
                ["audioMuted"] = false,
                ["videoHidden"] = false,
                ["magnetic"] = false,
                ["metadata"] = new JsonObject { ["IsLocked"] = "False", ["WinTrackHeight"] = "56" },
            });
        ProjectJson.Obj(attrs[index], "trackAttributes")["audioMuted"] = true;
    }
}
