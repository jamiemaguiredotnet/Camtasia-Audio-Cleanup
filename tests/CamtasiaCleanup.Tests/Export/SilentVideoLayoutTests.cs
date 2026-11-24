using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Rendering;
using CamtasiaCleanup.Engine.Session;
using CamtasiaCleanup.Tests.Project;

namespace CamtasiaCleanup.Tests.Export;

/// <summary>
/// A video imported on its own (an mp4 exported from a screen recording) has no sound, and the voice-over is a separate audio clip from
/// a Camtasia recording (.trec). The tool used to stop with "None of the clips on the first track has audio" because it only looked
/// for sound in the first track's clips. Now the voice-over clips are what gets cleaned, wherever they are, and the video is carried
/// along and cut with them like b-roll. Two shapes: the audio above the video, and the audio on the first track split into plain clips.
/// </summary>
public class SilentVideoLayoutTests
{
    private const int Sr = 44100, F = 1470;

    private static string Am(int id, int start, int duration, int mediaStart, int src = 1) => $$"""
        { "id": {{id}}, "_type": "AMFile", "src": {{src}}, "trackNumber": 1, "attributes": { "ident": "voice", "gain": 1.0, "mixToMono": false },
          "channelNumber": "0,1", "effects": [], "start": {{start}}, "duration": {{duration}}, "mediaStart": {{mediaStart}}, "mediaDuration": {{duration}},
          "scalar": 1, "metadata": { "clipSpeedAttribute": false }, "animationTracks": {} }
        """;

    private static string Vm(int id, int start, int duration, int mediaStart) => $$"""
        { "id": {{id}}, "_type": "VMFile", "src": 2, "trackNumber": 0, "attributes": { "ident": "demo" }, "effects": [],
          "start": {{start}}, "duration": {{duration}}, "mediaStart": {{mediaStart}}, "mediaDuration": {{duration}}, "scalar": 1,
          "metadata": { "clipSpeedAttribute": false }, "animationTracks": {} }
        """;

    /// <summary>Source 1 is a Camtasia recording with audio, 2 an mp4 with no audio, 3 an mp3.</summary>
    private static string Project(string track0, string track1) => $$"""
        {
          "title": "", "description": "", "author": "", "targetLoudness": -18.0, "shouldApplyLoudnessNormalization": true,
          "videoFormatFrameRate": 30, "audioFormatSampleRate": 44100, "width": 1920.0, "height": 1080.0, "version": "3.0", "editRate": 30,
          "authoringClientName": { "name": "Camtasia", "platform": "Windows", "version": "19.0" },
          "sourceBin": [
            { "id": 1, "src": "C:\\Rec\\voice.trec", "rect": [0,0,1920,1080], "lastMod": "20260101T000000", "sourceTracks": [
                { "range": [0, 3000], "type": 0, "editRate": 30, "trackRect": [0,0,1920,1080], "sampleRate": 24, "bitDepth": 0, "numChannels": 0, "integratedLUFS": 100.0, "peakLevel": -1.0, "metaData": "" },
                { "range": [0, {{3000 * F}}], "type": 2, "editRate": 44100, "trackRect": [0,0,0,0], "sampleRate": 44100, "bitDepth": 16, "numChannels": 2, "integratedLUFS": -23.0, "peakLevel": 0.5, "metaData": "" } ] },
            { "id": 2, "src": "C:\\Video\\demo.mp4", "rect": [0,0,1280,826], "lastMod": "20260101T000000", "sourceTracks": [
                { "range": [0, 3000], "type": 0, "editRate": 30, "trackRect": [0,0,1280,826], "sampleRate": 30, "bitDepth": 0, "numChannels": 0, "integratedLUFS": 100.0, "peakLevel": -1.0, "metaData": "" } ] },
            { "id": 3, "src": "C:\\Music\\song.mp3", "rect": [0,0,0,0], "lastMod": "20260101T000000", "sourceTracks": [
                { "range": [0, {{3000 * F}}], "type": 2, "editRate": 44100, "trackRect": [0,0,0,0], "sampleRate": 44100, "bitDepth": 16, "numChannels": 2, "integratedLUFS": -23.0, "peakLevel": 0.5, "metaData": "" } ] } ],
          "timeline": {
            "id": 100,
            "sceneTrack": { "scenes": [ { "duration": 30.0, "title": "", "type": "",
              "csml": { "tracks": [
                { "trackIndex": 0, "medias": [ {{track0}} ] },
                { "trackIndex": 1, "medias": [ {{track1}} ] },
                { "trackIndex": 2, "medias": [] } ] } } ] },
            "trackAttributes": [
              { "ident": "", "audioMuted": false, "videoHidden": false, "magnetic": false, "metadata": { "IsLocked": "False", "WinTrackHeight": "56" } },
              { "ident": "", "audioMuted": false, "videoHidden": false, "magnetic": false, "metadata": { "IsLocked": "False", "WinTrackHeight": "56" } },
              { "ident": "", "audioMuted": false, "videoHidden": false, "magnetic": false, "metadata": { "IsLocked": "False", "WinTrackHeight": "56" } } ],
            "backgroundColor": [0,0,0,255] },
          "metadata": { "Title": "synthetic" }
        }
        """;

    /// <summary>The video on the first track, the voice-over (trimmed 300 frames into its recording) as one audio clip on the track above.</summary>
    private static CamtasiaProject AudioAboveVideo() => CamtasiaProject.Parse(Project(Vm(7, 0, 600, 0), Am(8, 0, 450, 300)));

    /// <summary>The voice-over split into three plain audio clips on the first track, the video on the track above.</summary>
    private static CamtasiaProject AudioSplitOnFirstTrack() =>
        CamtasiaProject.Parse(Project($"{Am(8, 0, 300, 100)},{Am(9, 300, 300, 400)},{Am(10, 600, 300, 700)}", Vm(7, 0, 900, 0)));

    private static AudioAnalysis Words(double seconds = 15) => new() { SampleRate = Sr, Length = seconds, Speech = [new(1.0, 2.0, -20), new(6.0, 7.0, -20)] };

    // ---- finding the clips -----------------------------------------------------------------------------------------

    [Fact]
    public void Audio_above_a_silent_video_is_the_clip_to_clean_and_the_video_is_carried_along()
    {
        var project = AudioAboveVideo();

        var clip = project.GetClip();

        Assert.Equal(1, clip.TrackIndex);
        Assert.False(clip.HasVideo);
        Assert.Empty(clip.Companions);                                            // the clip is not its own companion
        Assert.Equal(1, clip.AudioSourceId);
        Assert.Equal(0, clip.TimelineStart);
        Assert.Equal(300, clip.MediaStart);                                       // its own trim, as the stitched window
        Assert.Equal(450, clip.MediaDuration);
        var overlay = Assert.Single(project.GetOverlays());
        Assert.Equal("VMFile", overlay.Type);
        Assert.Equal(0, overlay.TrackIndex);
    }

    [Fact]
    public void Audio_split_into_plain_clips_on_the_first_track_is_one_clip_each_and_the_video_above_is_carried_along()
    {
        var project = AudioSplitOnFirstTrack();

        var clips = project.GetClips();

        Assert.Equal(3, clips.Count);
        Assert.All(clips, c => { Assert.Equal(0, c.TrackIndex); Assert.False(c.HasVideo); Assert.Empty(c.Companions); });
        Assert.Equal([0, 300, 600], clips.Select(c => c.TimelineStart));
        Assert.Equal([100, 400, 700], clips.Select(c => c.MediaStart));
        var overlay = Assert.Single(project.GetOverlays());
        Assert.Equal(1, overlay.TrackIndex);
    }

    [Fact]
    public void Music_is_never_taken_for_the_narration()
    {
        var project = CamtasiaProject.Parse(Project(Vm(7, 0, 600, 0), Am(8, 0, 450, 0, src: 3)));

        var ex = Assert.Throws<UnsupportedProjectException>(() => project.GetClips());

        Assert.Contains("none plays a Camtasia recording (.trec)", ex.Message);
    }

    [Fact]
    public void With_no_audio_at_all_the_message_is_the_plain_one()
    {
        var project = CamtasiaProject.Parse(Project(Vm(7, 0, 600, 0), ""));

        var ex = Assert.Throws<UnsupportedProjectException>(() => project.GetClips());

        Assert.Equal("None of the clips on the first track has audio, so there is nothing to clean.", ex.Message);
    }

    [Fact]
    public void The_session_says_what_it_found()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cc-silentvideo-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "demo.tscproj");
            File.WriteAllText(path, Project(Vm(7, 0, 600, 0), Am(8, 0, 450, 300)));

            var session = CleanupSession.Open(path);

            Assert.Contains("first track has no sound", Assert.Single(session.Notes));
            Assert.True(session.IsComplex);                                       // no preview video for this shape
        }
        finally { try { Directory.Delete(dir, true); } catch { /* best effort */ } }
    }

    // ---- the audio that is heard -----------------------------------------------------------------------------------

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
    public void The_clip_is_heard_from_its_own_trim_not_from_the_start_of_the_recording()
    {
        // The clip is trimmed 300 frames (10 s) into the recording. A tone at 15.0-16.0 s of the recording is 5.0-6.0 s into the clip.
        var clip = AudioAboveVideo().GetClip();

        var heard = ClipAudioRenderer.RenderWindow(clip, Tone(40, 15.0, 16.0));

        Assert.True(Rms(heard.Audio, 5.1, 5.9) > 0.1);
        Assert.True(Rms(heard.Audio, 0.0, 4.9) < 1e-6);
        Assert.True(Rms(heard.Audio, 6.1, 14.0) < 1e-6);
    }

    // ---- the cleaned project ---------------------------------------------------------------------------------------

    private static IEnumerable<JsonObject> Medias(CamtasiaProject p, int trackIndex) =>
        p.Tracks.OfType<JsonObject>().Where(t => ProjectJson.IntOr(t["trackIndex"], -1) == trackIndex)
            .SelectMany(t => (t["medias"] as JsonArray)?.OfType<JsonObject>() ?? []);

    private static (CamtasiaProject Output, EditPlan Plan, WavInfo Wav) ExportAudioAboveVideo()
    {
        var project = AudioAboveVideo();
        var plan = EditPlanner.Plan(project.GetClip(), Words(), null, PlanSettings.Default);
        var wav = new WavInfo(@"C:\out\demo-cleaned-audio-1.wav", Sr, 2, (long)plan.NewMediaDuration * F, -23.5, 0.55);
        return (ProjectWriter.Build(project, new ProjectPlan([plan], project.GetOverlays()), [wav]), plan, wav);
    }

    [Fact]
    public void The_cleaned_project_passes_the_tools_own_checks()
    {
        var (output, _, wav) = ExportAudioAboveVideo();

        Assert.Empty(OutputVerifier.Check(output, [(wav.Samples, wav.SampleRate)]));
    }

    [Fact]
    public void The_voice_over_becomes_a_muted_stitched_clip_laid_out_like_camtasia_writes_it()
    {
        var (output, plan, _) = ExportAudioAboveVideo();

        var stitched = output.Tracks.OfType<JsonObject>().SelectMany(t => (t["medias"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .Single(m => m["_type"]?.GetValue<string>() == "StitchedMedia");
        Assert.Equal(0.0, stitched["attributes"]!["gain"]!.GetValue<double>());                      // muted: the cleaned audio replaces it
        var pieces = ((JsonArray)stitched["medias"]!).OfType<JsonObject>().ToList();
        Assert.True(pieces.Count >= 2, "the long pause is cut, so the clip is in several pieces");
        Assert.All(pieces, p => Assert.Equal("AMFile", p["_type"]!.GetValue<string>()));
        // Camtasia 2019 only loads a stitched clip whose first piece starts at the very start of the recording; the clip's own trim
        // (300 frames) is the stitched clip's mediaStart.
        Assert.Equal(0, ProjectJson.AsInt(pieces[0]["start"], "start"));
        Assert.Equal(0, ProjectJson.AsInt(pieces[0]["mediaStart"], "mediaStart"));
        Assert.Equal(plan.NewMediaStart, ProjectJson.AsInt(stitched["mediaStart"], "mediaStart"));
        for (int i = 1; i < pieces.Count; i++)
            Assert.Equal(ProjectJson.AsInt(pieces[i - 1]["start"], "s") + ProjectJson.AsInt(pieces[i - 1]["duration"], "d"), ProjectJson.AsInt(pieces[i]["start"], "s"));
        Assert.All(pieces, p => Assert.Equal(ProjectJson.AsInt(p["duration"], "d"), ProjectJson.AsInt(p["mediaDuration"], "md")));     // a bare audio piece's mediaDuration is its length
    }

    [Fact]
    public void The_cleaned_audio_sits_on_the_track_next_to_the_voice_over_and_the_video_is_cut_to_match()
    {
        var (output, plan, wav) = ExportAudioAboveVideo();

        // video on the first track, the cleaned audio directly above it, the muted voice-over above that
        var video = Medias(output, 0).ToList();
        Assert.All(video, v => Assert.Equal("VMFile", v["_type"]!.GetValue<string>()));
        Assert.True(video.Count >= 2, "the video is cut where the voice-over's pause was cut");
        var audio = Assert.Single(Medias(output, 1));
        Assert.Equal("AMFile", audio["_type"]!.GetValue<string>());
        Assert.Equal(plan.NewMediaDuration, ProjectJson.AsInt(audio["duration"], "duration"));
        Assert.Equal(wav.Path, output.FindSource(ProjectJson.AsInt(audio["src"], "src"))!["src"]!.GetValue<string>());
        Assert.Equal("StitchedMedia", Assert.Single(Medias(output, 2))["_type"]!.GetValue<string>());

        // the video pieces are back to back, and what was cut from the voice-over is cut from the video
        var ordered = video.OrderBy(v => ProjectJson.AsInt(v["start"], "start")).ToList();
        for (int i = 1; i < ordered.Count; i++)
            Assert.Equal(ProjectJson.AsInt(ordered[i - 1]["start"], "s") + ProjectJson.AsInt(ordered[i - 1]["duration"], "d"), ProjectJson.AsInt(ordered[i]["start"], "s"));
        int videoFrames = ordered.Sum(v => ProjectJson.AsInt(v["duration"], "d"));
        Assert.Equal(600 - (450 - plan.NewMediaDuration), videoFrames);
    }

    [Fact]
    public void The_original_voice_over_clip_is_not_left_playing_over_the_cleaned_audio()
    {
        var (output, _, wav) = ExportAudioAboveVideo();

        var problems = OutputVerifier.Check(output, [(wav.Samples, wav.SampleRate)]);
        var stitched = Medias(output, 2).Single();
        stitched["attributes"]!["gain"] = 1.0;                                    // as if a bug had left it audible

        Assert.Empty(problems);
        Assert.Contains(OutputVerifier.Check(output, [(wav.Samples, wav.SampleRate)]), p => p.Contains("Gain is not 0"));
    }

    [Fact]
    public void Split_voice_over_clips_each_get_their_own_cleaned_audio_and_the_video_follows_all_the_cuts()
    {
        var project = AudioSplitOnFirstTrack();
        var plans = project.GetClips().Select(c => EditPlanner.Plan(c, Words(10), null, PlanSettings.Default)).ToList();
        var wavs = plans.Select((p, i) => new WavInfo($@"C:\out\demo-cleaned-audio-{i + 1}.wav", Sr, 2, (long)p.NewMediaDuration * F, -23.5, 0.55)).ToList();
        var projectPlan = new ProjectPlan(plans, project.GetOverlays());

        var output = ProjectWriter.Build(project, projectPlan, wavs);

        Assert.Empty(OutputVerifier.Check(output, wavs.Select(w => (w.Samples, w.SampleRate)).ToList()));
        var voice = Medias(output, 0).ToList();
        Assert.Equal(3, voice.Count);
        Assert.All(voice, v => Assert.Equal("StitchedMedia", v["_type"]!.GetValue<string>()));
        Assert.Equal(3, Medias(output, 1).Count());                                // one cleaned audio clip per voice-over clip
        int videoFrames = Medias(output, 2).Sum(v => ProjectJson.AsInt(v["duration"], "d"));
        Assert.Equal(projectPlan.NewEnd, videoFrames);                              // the picture was cut by everything cut from the voice
        Assert.True(videoFrames < 900);
    }

    [Fact]
    public void A_normal_project_is_read_exactly_as_before()
    {
        // first-track clip with its own audio: still the clip, on track 0, and nothing above it is mistaken for it
        var clip = CamtasiaProject.Parse(SyntheticProject.Stitched([(0, 300, 0)], 0, 300)).GetClip();

        Assert.Equal(0, clip.TrackIndex);
        Assert.True(clip.HasVideo);
    }
}
