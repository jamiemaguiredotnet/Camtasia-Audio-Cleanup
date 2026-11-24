using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Rendering;
using CamtasiaCleanup.Tests.Project;

namespace CamtasiaCleanup.Tests.Export;

/// <summary>
/// A recording with two audio streams: Camtasia plays the first as a separate audio clip on a track above the video and gives the
/// video clip the second, which is silent. The user hears the separate clip, which here starts 15 frames (0.5 s) before the video.
/// The tool used to clean the video clip's audio and leave the separate clip playing, cut at the video's cut points: heard
/// twice, half a second apart, with the start of each phrase cut off in the copy that was left.
/// </summary>
public class SeparateNarrationTests
{
    private const int Sr = 44100, F = 1470, ClipStart = 100, AudioLead = 15;

    private static AudioAnalysis Words() => new() { SampleRate = Sr, Length = 10, Speech = [new(1.0, 2.0, -20), new(6.0, 7.0, -20)] };

    /// <summary>One 300-frame clip at timeline frame 100, a second audio stream (silent) for the clip, the microphone as a separate clip 15 frames earlier.</summary>
    private static JsonObject Json(double gain = 1.0, string extraSource = @"C:\\Rec\\clip-2.trec", bool addCompanion = true, int companionSource = 1)
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 300, 0)], 0, 300));
        var tracks = (JsonArray)root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]!;
        var clip = (JsonObject)((JsonArray)tracks[0]!["medias"]!)[0]!;
        clip["start"] = ClipStart;
        ((JsonObject)((JsonObject)((JsonArray)clip["medias"]!)[0]!)["audio"]!)["trackNumber"] = 2;       // the silent stream

        var bin = (JsonArray)root["sourceBin"]!;
        ((JsonArray)bin[0]!["sourceTracks"]!).Add(JsonNode.Parse("""{ "range": [0, 4410000], "type": 2, "editRate": 44100, "trackRect": [0,0,0,0], "sampleRate": 44100, "bitDepth": 16, "numChannels": 2, "integratedLUFS": -23.0, "peakLevel": 0.5, "metaData": "" }"""));
        bin.Add(JsonNode.Parse($$"""{ "id": 7, "src": "{{extraSource}}", "rect": [0,0,0,0], "lastMod": "20260101T000000", "sourceTracks": [ { "range": [0, 4410000], "type": 2, "editRate": 44100, "trackRect": [0,0,0,0], "sampleRate": 44100, "bitDepth": 16, "numChannels": 2, "integratedLUFS": -23.0, "peakLevel": 0.5, "metaData": "" } ] }"""));

        if (addCompanion)
            ((JsonArray)tracks[1]!["medias"]!).Add(new JsonObject
            {
                ["id"] = 500, ["_type"] = "AMFile", ["src"] = companionSource, ["trackNumber"] = 1,
                ["attributes"] = new JsonObject { ["ident"] = "mic", ["gain"] = gain, ["mixToMono"] = false },
                ["channelNumber"] = "0,1", ["effects"] = new JsonArray(),
                ["start"] = ClipStart - AudioLead, ["duration"] = 330, ["mediaStart"] = 0, ["mediaDuration"] = 330, ["scalar"] = 1, ["animationTracks"] = new JsonObject(),
            });
        return root;
    }

    private static CamtasiaProject Open(JsonObject json) => CamtasiaProject.Parse(json.ToJsonString());

    private static AudioBuffer Silence(int seconds) => new(Sr, [new float[seconds * Sr], new float[seconds * Sr]]);

    /// <summary>A tone at source seconds [from, to).</summary>
    private static AudioBuffer Tone(int seconds, double from, double to)
    {
        var l = new float[seconds * Sr];
        for (int i = (int)(from * Sr); i < (int)(to * Sr); i++) l[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * i / Sr));
        return new AudioBuffer(Sr, [l, (float[])l.Clone()]);
    }

    private static double Rms(AudioBuffer a, double fromSeconds, double toSeconds)
    {
        int s = (int)(fromSeconds * Sr), e = Math.Min(a.Length, (int)(toSeconds * Sr));
        double sum = 0; for (int i = s; i < e; i++) sum += a.Channels[0][i] * a.Channels[0][i];
        return Math.Sqrt(sum / Math.Max(1, e - s));
    }

    [Fact]
    public void The_separate_audio_clip_is_found_with_its_own_offset()
    {
        var clip = Open(Json()).GetClip();

        var c = Assert.Single(clip.Companions);
        Assert.Equal(2, clip.AudioTrackNumber);
        Assert.Equal(1, c.TrackNumber);
        Assert.Equal(AudioLead, c.SourceFrameAt(ClipStart));                    // at the video's first frame it is 15 frames into the recording
        Assert.Equal(AudioLead + 120, c.SourceFrameAt(ClipStart + 120));
        Assert.Null(c.SourceFrameAt(ClipStart - AudioLead - 1));               // before it starts it plays nothing
    }

    [Fact]
    public void The_session_tells_the_user_the_narration_is_on_separate_clips()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cc-sep-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "talk.tscproj");
            File.WriteAllText(path, Json().ToJsonString());
            var plain = Path.Combine(dir, "plain.tscproj");
            File.WriteAllText(plain, Json(addCompanion: false).ToJsonString());

            Assert.Contains("separate audio clips", Assert.Single(CamtasiaCleanup.Engine.Session.CleanupSession.Open(path).Notes));
            Assert.Empty(CamtasiaCleanup.Engine.Session.CleanupSession.Open(plain).Notes);
        }
        finally { try { Directory.Delete(dir, true); } catch { /* best effort */ } }
    }

    [Fact]
    public void The_clips_own_stream_is_the_second_audio_stream_and_the_separate_clips_is_the_first()
    {
        var project = Open(Json());

        Assert.Equal(1, project.AudioStreamOrdinal(1, 2));
        Assert.Equal(0, project.AudioStreamOrdinal(1, 1));
        Assert.Equal(0, project.AudioStreamOrdinal(1, 9));                     // a number it cannot place falls back to the first stream
    }

    [Fact]
    public void Narration_is_rendered_where_the_user_hears_it_not_where_the_video_clip_would_play_it()
    {
        // 3 s of tone at 4.0-5.0 s in the recording. The video clip's window starts at source 0 but the audio clip is 0.5 s ahead,
        // so on the clip's timeline the tone is heard at 3.5-4.5 s.
        var project = Open(Json());
        var clip = project.GetClip();
        var ownSilent = Silence(10);
        var mic = Tone(10, 4.0, 5.0);

        var heard = ClipAudioRenderer.RenderWindow(clip, ownSilent, c => mic);

        Assert.True(Rms(heard.Audio, 3.6, 4.4) > 0.1);
        Assert.True(Rms(heard.Audio, 0.0, 3.4) < 1e-6);
        Assert.True(Rms(heard.Audio, 4.6, 9.0) < 1e-6);
    }

    [Fact]
    public void Without_separate_audio_the_render_is_the_clips_own_audio_as_before()
    {
        var clip = Open(Json(addCompanion: false)).GetClip();
        var own = Tone(10, 4.0, 5.0);

        var heard = ClipAudioRenderer.RenderWindow(clip, own);

        Assert.Empty(clip.Companions);
        Assert.True(Rms(heard.Audio, 4.1, 4.9) > 0.1);                          // not shifted
        Assert.True(Rms(heard.Audio, 3.0, 3.9) < 1e-6);
    }

    [Fact]
    public void The_separate_clip_is_muted_in_the_output_and_the_check_passes()
    {
        var project = Open(Json());
        var plan = EditPlanner.Plan(project.GetClip(), Words(), null, PlanSettings.Default);
        var wav = new WavInfo(@"C:\out\talk-cleaned-audio.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);

        var output = ProjectWriter.Build(project, new ProjectPlan([plan], project.GetOverlays()), [wav]);

        var pieces = output.Tracks.OfType<JsonObject>().SelectMany(t => (t["medias"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .Where(m => m["attributes"]?["ident"]?.GetValue<string>() == "mic").ToList();
        Assert.NotEmpty(pieces);
        Assert.All(pieces, m => Assert.Equal(0.0, m["attributes"]!["gain"]!.GetValue<double>()));
        Assert.Empty(OutputVerifier.Check(output, [(wav.Samples, wav.SampleRate)]));
    }

    [Fact]
    public void The_check_fails_if_a_separate_clip_would_still_be_heard()
    {
        var project = Open(Json());
        var plan = EditPlanner.Plan(project.GetClip(), Words(), null, PlanSettings.Default);
        var wav = new WavInfo(@"C:\out\talk-cleaned-audio.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);
        var output = ProjectWriter.Build(project, new ProjectPlan([plan], project.GetOverlays()), [wav]);
        var pieces = output.Tracks.OfType<JsonObject>().SelectMany(t => (t["medias"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .Where(m => m["attributes"]?["ident"]?.GetValue<string>() == "mic").ToList();

        foreach (var piece in pieces) piece["attributes"]!["gain"] = 1.0;       // as if a bug had left them audible

        var problems = OutputVerifier.Check(output, [(wav.Samples, wav.SampleRate)]);
        Assert.Contains(problems, p => p.Contains("still plays the narration"));
    }

    // ---- the narration and the clip's own sound stay two audio clips -------------------------------------------------

    private static WavInfo Wav(string name, ProjectPlanLike plan, int lane) =>
        new($@"C:\out\{name}.wav", Sr, 2, (long)plan.Frames * F, -23.5, 0.55, lane);

    private sealed record ProjectPlanLike(int Frames);

    [Fact]
    public void The_render_keeps_the_clips_own_sound_and_the_narration_apart_and_their_sum_is_the_mix()
    {
        var clip = Open(Json()).GetClip();
        var own = Tone(10, 1.0, 2.0);            // the file that was played
        var mic = Tone(10, 4.0, 5.0);            // the narration (heard 0.5 s earlier on the timeline)

        var heard = ClipAudioRenderer.RenderWindow(clip, own, c => mic);

        Assert.NotNull(heard.Stems);
        var system = heard.Stems!.Single(s => s.Name == HeardStem.SystemName).Audio;
        var narration = heard.Stems!.Single(s => s.Name == HeardStem.NarrationName).Audio;
        Assert.True(Rms(system, 1.1, 1.9) > 0.1);
        Assert.True(Rms(system, 3.6, 4.4) < 1e-6);                 // no narration in the system sound
        Assert.True(Rms(narration, 3.6, 4.4) > 0.1);
        Assert.True(Rms(narration, 1.1, 1.9) < 1e-6);              // no played file in the narration
        for (int i = 0; i < heard.Audio.Length; i += 997)
            Assert.Equal(heard.Audio.Channels[0][i], system.Channels[0][i] + narration.Channels[0][i], 5);
    }

    [Fact]
    public void A_clip_with_no_separate_audio_has_no_stems()
    {
        var clip = Open(Json(addCompanion: false)).GetClip();
        Assert.Null(ClipAudioRenderer.RenderWindow(clip, Tone(10, 1.0, 2.0)).Stems);
    }

    [Fact]
    public void The_cleaned_stems_are_cut_like_the_mix_and_still_add_up_to_it()
    {
        var project = Open(Json());
        var clip = project.GetClip();
        var plan = EditPlanner.Plan(clip, Words(), null, PlanSettings.Default);
        var heard = ClipAudioRenderer.RenderWindow(clip, Tone(10, 1.2, 1.8), c => Tone(10, 6.4, 6.9));

        var mix = CleanedAudio.Build(heard, plan);
        var parts = heard.Stems!.Select(s => CleanedAudio.Build(heard, plan, s.Audio)).ToList();

        Assert.All(parts, p => Assert.Equal(mix.Length, p.Length));
        CleanedAudio.AssertMatchesClip(parts[0], plan);
        for (int i = 0; i < mix.Length; i += 499)
            Assert.Equal(mix.Channels[0][i], parts[0].Channels[0][i] + parts[1].Channels[0][i], 4);
    }

    // ---- the microphone hearing the played file -------------------------------------------------------------------

    private static AudioAnalysis WordsWithBleed() { var a = Words(); a.Bleed = [new BleedSpan(1.2, 1.8, -24, -42, 0.8, -500)]; return a; }

    [Fact]
    public void A_microphone_copy_of_the_played_file_is_a_row_you_can_untick()
    {
        var clip = Open(Json()).GetClip();

        var on = EditPlanner.Plan(clip, WordsWithBleed(), null, PlanSettings.Default);
        var row = Assert.Single(on.Actions, a => a.Key.StartsWith("bleed:"));
        Assert.True(row.Included);
        Assert.Contains("microphone picking up the played file", row.Reason);
        Assert.Single(on.ActiveBleed);

        var overrides = new PlanOverrides(); overrides.Set(row.Key, false);
        Assert.Empty(EditPlanner.Plan(clip, WordsWithBleed(), null, PlanSettings.Default, overrides).ActiveBleed);
        Assert.DoesNotContain(EditPlanner.Plan(clip, WordsWithBleed(), null, PlanSettings.Default with { SilenceMicBleed = false }).Actions, a => a.Key.StartsWith("bleed:"));
    }

    [Fact]
    public void Only_the_narration_is_silenced_where_the_microphone_heard_the_played_file()
    {
        var project = Open(Json());
        var clip = project.GetClip();
        var plan = EditPlanner.Plan(clip, WordsWithBleed(), null, PlanSettings.Default);
        // the played file on the clip's own stream at 1.0-2.0 s; the microphone's copy is on the separate clip, which plays 0.5 s earlier
        var heard = ClipAudioRenderer.RenderWindow(clip, Tone(10, 1.0, 2.0), c => Tone(10, 1.5, 2.5));

        var stems = CleanedAudio.BuildStems(heard, plan)!;
        var system = stems.Single(s => s.Name == HeardStem.SystemName).Audio;
        var narration = stems.Single(s => s.Name == HeardStem.NarrationName).Audio;

        Assert.True(Rms(narration, 0.7, 0.95) < 1e-6, "the copy is gone from the narration inside the stretch");
        Assert.True(Rms(system, 0.7, 0.95) > 0.1, "the played file itself is untouched");
        Assert.True(Rms(narration, 0.1, 0.15) < 1e-6);                        // (nothing there to begin with)

        // the mix is what is heard: the played file once
        var mix = CleanedAudio.BuildMix(heard, plan);
        Assert.Equal(system.Channels[0][system.Length / 3] + narration.Channels[0][system.Length / 3], mix.Channels[0][system.Length / 3], 5);
        Assert.True(Rms(mix, 0.7, 0.95) > 0.1);
    }

    [Fact]
    public void Two_cleaned_files_become_two_audio_tracks_directly_above_the_clips()
    {
        var project = Open(Json());
        var plan = EditPlanner.Plan(project.GetClip(), Words(), null, PlanSettings.Default);
        var frames = new ProjectPlanLike(plan.NewMediaDuration);
        var narration = Wav("talk-cleaned-audio-narration", frames, 0);
        var system = Wav("talk-cleaned-audio-system", frames, 1);

        var output = CamtasiaProject.Parse(ProjectWriter.BuildSeparated(project, new ProjectPlan([plan], project.GetOverlays()), [[narration, system]]).ToJson());

        string? On(int track) => output.Tracks.OfType<JsonObject>().Where(t => t["trackIndex"]!.GetValue<int>() == track)
            .SelectMany(t => ((JsonArray)t["medias"]!).OfType<JsonObject>()).Select(m => m["attributes"]?["ident"]?.GetValue<string>())
            .SingleOrDefault(i => i is not null && i.StartsWith("talk-cleaned-audio"));
        Assert.Equal("talk-cleaned-audio-narration", On(1));
        Assert.Equal("talk-cleaned-audio-system", On(2));
        Assert.Equal(output.Tracks.Count, output.Tracks.OfType<JsonObject>().Select(t => t["trackIndex"]!.GetValue<int>()).Distinct().Count());
        Assert.Equal(output.Tracks.Count, ((JsonArray)output.Root["timeline"]!["trackAttributes"]!).Count);
        Assert.Empty(OutputVerifier.Check(output, [(narration.Samples, narration.SampleRate)]));
    }

    [Fact]
    public void Both_names_are_recognised_as_this_tools_output_when_a_cleaned_project_is_opened_again()
    {
        var project = Open(Json());
        var plan = EditPlanner.Plan(project.GetClip(), Words(), null, PlanSettings.Default);
        var frames = new ProjectPlanLike(plan.NewMediaDuration);

        var output = ProjectWriter.BuildSeparated(project, new ProjectPlan([plan], project.GetOverlays()),
            [[Wav("talk-cleaned-audio-narration", frames, 0), Wav("talk-cleaned-audio-system", frames, 1)]]);

        Assert.StartsWith("talk-cleaned-audio", CamtasiaProject.Parse(output.ToJson()).FindEarlierCleanedAudio());
    }

    [Fact]
    public void Music_and_silenced_clips_are_not_narration()
    {
        // an audio clip from a file that is not a Camtasia recording is background music; a clip with Gain 0 is not heard at all
        var music = Json(extraSource: @"C:\\Music\\bed.mp3", companionSource: 7);
        var silent = Json(gain: 0.0);
        var other = Json(companionSource: 7);                                  // another Camtasia recording: a voice-over or pickup

        Assert.Empty(Open(music).GetClip().Companions);
        Assert.Empty(Open(silent).GetClip().Companions);
        Assert.Single(Open(other).GetClip().Companions);
    }

    [Fact]
    public void A_clip_that_does_not_overlap_the_video_clip_is_not_its_narration()
    {
        var json = Json();
        var tracks = (JsonArray)json["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]!;
        ((JsonObject)((JsonArray)tracks[1]!["medias"]!)[0]!)["start"] = ClipStart + 400;

        Assert.Empty(Open(json).GetClip().Companions);
    }

    [Fact]
    public void A_gap_in_the_separate_clips_coverage_is_reported()
    {
        var json = Json();
        var tracks = (JsonArray)json["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]!;
        ((JsonObject)((JsonArray)tracks[1]!["medias"]!)[0]!)["duration"] = 200;     // ends 115 frames short of the video clip

        var clip = Open(json).GetClip();

        Assert.Contains(clip.Warnings, w => w.Contains("do not cover"));
    }

    [Fact]
    public void A_stitched_audio_clips_manual_mute_is_applied_to_what_is_heard()
    {
        // the user muted a stretch of the separate clip by hand: volume 1, then 0 from its frame 100, then 1 again from frame 130
        var json = Json();
        var tracks = (JsonArray)json["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]!;
        tracks[1]!["medias"] = new JsonArray(JsonNode.Parse("""
            { "id": 600, "_type": "StitchedMedia", "attributes": { "ident": "mic", "gain": 1.0 },
              "parameters": { "volume": { "type": "double", "keyframes": [
                  { "time": 0, "endTime": 0, "value": 1.0, "duration": 0 }, { "time": 100, "endTime": 100, "value": 0.0, "duration": 0 }, { "time": 130, "endTime": 130, "value": 1.0, "duration": 0 } ] } },
              "medias": [ { "id": 601, "_type": "AMFile", "src": 1, "trackNumber": 1, "start": 0, "duration": 3000, "mediaStart": 0, "mediaDuration": 3000, "channelNumber": "0,1" } ],
              "start": 85, "duration": 330, "mediaStart": 0, "mediaDuration": 330, "effects": [], "scalar": 1, "animationTracks": {} }
            """));
        var clip = Open(json).GetClip();

        var heard = ClipAudioRenderer.RenderWindow(clip, Silence(10), c => Tone(10, 0, 10));

        // the stitched clip's frames 100-130 are timeline frames 185-215, which is the video clip's frames 85-115 (2.83-3.83 s)
        Assert.True(Rms(heard.Audio, 2.9, 3.8) < 1e-6);
        Assert.True(Rms(heard.Audio, 1.0, 2.7) > 0.1);
        Assert.True(Rms(heard.Audio, 4.0, 6.0) > 0.1);
    }
}
