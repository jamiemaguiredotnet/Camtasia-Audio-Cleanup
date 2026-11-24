using System.Text.Json.Nodes;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Rendering;
using CamtasiaCleanup.Tests.Project;

namespace CamtasiaCleanup.Tests.Export;

public class ExportTests
{
    private const int Sr = 44100, F = 1470;                  // samples per 1/30 s frame

    // 20 s clip, one segment, four words. The source is a ramp so every sample is identifiable.
    private static (CamtasiaProject project, ClipModel clip, AudioAnalysis audio, AudioBuffer source) Basic(Action<AudioAnalysis>? tweak = null)
    {
        var project = CamtasiaProject.Parse(SyntheticProject.Stitched([(0, 600, 0)], 0, 600));
        var audio = new AudioAnalysis
        {
            SampleRate = Sr, Length = 20,
            Speech = [new(1.0, 2.0, -20), new(5.0, 6.0, -20), new(6.2, 7.0, -20), new(12.0, 13.0, -20)],
        };
        tweak?.Invoke(audio);
        return (project, project.GetClip(), audio, Synth.Ramp(600 * F, channels: 2));
    }

    private static WavInfo FakeWav(EditPlan plan, int channels = 2) =>
        new(@"C:\out\clip-cleaned-audio.wav", Sr, channels, (long)plan.NewMediaDuration * F, -23.5, 0.55);

    // ---- renderer --------------------------------------------------------------------------------------------

    [Fact]
    public void Heard_render_of_an_untouched_clip_is_the_source_sample_for_sample()
    {
        var (_, clip, _, source) = Basic();
        var heard = ClipAudioRenderer.RenderWindow(clip, source);

        Assert.Equal(600 * F, heard.Audio.Length);
        Assert.Equal(source.Channels[0], heard.Audio.Channels[0]);
        Assert.Equal(source.Channels[1], heard.Audio.Channels[1]);
        Assert.Equal(601, heard.FrameOffsets.Length);
        Assert.Equal(42 * F, heard.SampleAtFrame(42));
    }

    [Fact]
    public void Heard_render_follows_segment_jumps_and_volume_keyframes()
    {
        // Frames 0-99 come from source frame 0, frames 100-199 from source frame 400; frames 150-159 are muted.
        var clip = CamtasiaProject.Parse(SyntheticProject.Stitched(
            [(0, 100, 0), (100, 100, 400)], mediaStart: 10, mediaDuration: 190,
            volume: [(0, 1.0), (149, 1.0), (150, 0.0), (159, 0.0), (160, 1.0)])).GetClip();
        var source = Synth.Ramp(600 * F);

        var heard = ClipAudioRenderer.RenderWindow(clip, source);
        var x = heard.Audio.Channels[0];

        Assert.Equal(190 * F, x.Length);
        Assert.Equal(source.Channels[0][10 * F], x[0]);                         // window starts at stitched frame 10
        Assert.Equal(source.Channels[0][95 * F + 3], x[(95 - 10) * F + 3]);     // frame 95 is still in the first segment
        Assert.Equal(source.Channels[0][400 * F], x[(100 - 10) * F]);           // first sample after the jump to source frame 400
        Assert.All(x[((150 - 10) * F)..((160 - 10) * F)], v => Assert.Equal(0f, v));
        Assert.NotEqual(0f, x[(160 - 10) * F]);
    }

    [Fact]
    public void Heard_render_zero_pads_when_the_recording_ends_early()
    {
        var clip = CamtasiaProject.Parse(SyntheticProject.Stitched([(0, 100, 0)], 0, 100)).GetClip();
        var shortSource = Synth.Ramp(80 * F);                                   // 20 frames short

        var heard = ClipAudioRenderer.RenderWindow(clip, shortSource);

        Assert.Equal(100 * F, heard.Audio.Length);                              // length stays exact, so sync cannot drift
        Assert.Equal(0f, heard.Audio.Channels[0][99 * F]);
        Assert.NotEqual(0f, heard.Audio.Channels[0][79 * F]);
    }

    // ---- cleaned audio ---------------------------------------------------------------------------------------

    [Fact]
    public void Cleaned_audio_is_exactly_the_kept_window_ranges_and_matches_the_clip_length()
    {
        var (_, clip, audio, source) = Basic();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var heard = ClipAudioRenderer.RenderWindow(clip, source);

        var cleaned = CleanedAudio.Build(heard, plan);

        Assert.Equal(165 * F, cleaned.Length);
        // frames 24..66, 144..216, 354..405 of the source
        Assert.Equal(source.Channels[0][24 * F], cleaned.Channels[0][0]);
        Assert.Equal(source.Channels[0][144 * F], cleaned.Channels[0][42 * F]);
        Assert.Equal(source.Channels[1][354 * F + 7], cleaned.Channels[1][(42 + 72) * F + 7]);
        CleanedAudio.AssertMatchesClip(cleaned, plan);
    }

    [Fact]
    public void A_cleaned_audio_that_does_not_fit_the_clip_is_refused()
    {
        var (_, clip, audio, _) = Basic();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var wrong = AudioBuffer.Silence(Sr, 2, plan.NewMediaDuration * F + (int)(0.02 * Sr));    // 20 ms too long
        Assert.Throws<InvalidOperationException>(() => CleanedAudio.AssertMatchesClip(wrong, plan));
        CleanedAudio.AssertMatchesClip(AudioBuffer.Silence(Sr, 2, plan.NewMediaDuration * F + (int)(0.005 * Sr)), plan);   // 5 ms is fine
    }

    // ---- the output project ----------------------------------------------------------------------------------

    [Fact]
    public void Output_project_has_integer_times_contiguous_in_range_segments_and_unique_ids()
    {
        var (project, clip, audio, _) = Basic(a => a.Mutes.Add(new NoiseMute(4.85, 4.9, -50, 145, 148)));
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, plan, FakeWav(plan)).ToJson());   // read back from text, like Camtasia would

        var outClip = output.GetClip(allowCleanedAudioTrack: true);

        // contiguous from 0, tiling the new stitched media
        Assert.Equal(0, outClip.Segments[0].Start);
        for (int i = 1; i < outClip.Segments.Count; i++) Assert.Equal(outClip.Segments[i - 1].End, outClip.Segments[i].Start);
        Assert.Equal(384, outClip.TotalFrames);
        Assert.Equal(24, outClip.MediaStart);
        Assert.Equal(165, outClip.MediaDuration);

        // every segment points inside the source recording (3000 frames in the synthetic project)
        foreach (var s in outClip.Segments)
        {
            Assert.InRange(s.VideoMediaStart, 0, 3000 - s.Duration);
            Assert.InRange(s.AudioMediaStart, 0, 3000 - s.Duration);
        }
        Assert.Equal([0, 144, 354], outClip.Segments.Select(s => s.VideoMediaStart).ToArray());

        // ids unique across the whole file, all above the old maximum
        var ids = ProjectJson.AllIds(output.Root);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        long oldMax = ProjectJson.MaxId(project.Root);
        Assert.Equal(oldMax + 1, ids.Where(i => i > oldMax).Min());

        AssertWholeNumbers(outClip.Node);
        AssertWholeNumbers(output.Tracks.OfType<JsonObject>().Single(t => (int)t["trackIndex"]! == 1));
    }

    [Fact]
    public void Output_project_adds_the_wav_on_track_two_and_mutes_the_original_audio()
    {
        var (project, clip, audio, _) = Basic();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var wav = FakeWav(plan);
        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, plan, wav, new DateTime(2026, 11, 3, 7, 15, 0)).ToJson());

        var bin = output.SourceBin.OfType<JsonObject>().ToList();
        Assert.Equal(2, bin.Count);
        var wavSource = bin[1];
        long wavId = (long)wavSource["id"]!;
        Assert.Equal(wav.Path, (string?)wavSource["src"]);
        Assert.Equal("20261103T071500", (string?)wavSource["lastMod"]);
        var track = wavSource["sourceTracks"]![0]!;
        Assert.Equal(2, (int)track["type"]!);
        Assert.Equal(44100, (int)track["editRate"]!);
        Assert.Equal(165L * F, (long)track["range"]![1]!);                       // range is in samples
        Assert.Equal(16, (int)track["bitDepth"]!);
        Assert.Equal(2, (int)track["numChannels"]!);
        Assert.Equal(-23.5, (double)track["integratedLUFS"]!);
        Assert.Equal(0.55, (double)track["peakLevel"]!);

        var amFile = (JsonObject)output.Tracks.OfType<JsonObject>().Single(t => (int)t["trackIndex"]! == 1)["medias"]![0]!;
        Assert.Equal("AMFile", (string?)amFile["_type"]);
        Assert.Equal(wavId, (long)amFile["src"]!);
        Assert.Equal(0, (int)amFile["start"]!);
        Assert.Equal(165, (int)amFile["duration"]!);
        Assert.Equal(165, (int)amFile["mediaDuration"]!);
        Assert.Equal("0,1", (string?)amFile["channelNumber"]);

        var attrs = output.TrackAttributes!;
        Assert.True((bool)attrs[0]!["audioMuted"]!);
        Assert.False((bool)attrs[1]!["audioMuted"]!);
        Assert.Equal(165 / 30.0, (double)output.Scene["duration"]!, 9);
    }

    [Fact]
    public void The_original_clip_gain_is_zero_as_well_so_camtasia_cannot_play_it_over_the_cleaned_audio()
    {
        // Camtasia 2019 did not honour the track-level audioMuted flag: the user had to set Gain to 0% by hand.
        var (project, clip, audio, _) = Basic();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var json = ProjectWriter.Build(project, plan, FakeWav(plan)).ToJson();
        var output = CamtasiaProject.Parse(json);

        var original = output.GetClip(allowCleanedAudioTrack: true).Node;
        Assert.Equal(0.0, (double)original["attributes"]!["gain"]!);
        Assert.Contains("\"gain\": 0.0", json.Replace("\r", ""));                      // written as a double, not an integer
        var cleaned = (JsonObject)output.Tracks.OfType<JsonObject>().Single(t => (int)t["trackIndex"]! == 1)["medias"]![0]!;
        Assert.Equal(1.0, (double)cleaned["attributes"]!["gain"]!);                    // the cleaned audio itself stays at full gain
        Assert.Empty(OutputVerifier.Check(output, null, null));
    }

    [Fact]
    public void Volume_keyframes_are_remapped_in_pairs_and_stay_doubles()
    {
        var (project, clip, audio, _) = Basic(a => a.Mutes.Add(new NoiseMute(4.85, 4.9, -50, 145, 148)));
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var output = ProjectWriter.Build(project, plan, FakeWav(plan));

        // old frames 145..147 are muted; they land at 67..69 in the new stitched media.
        var keys = output.GetClip(allowCleanedAudioTrack: true).Volume.Select(k => (k.Time, k.Value)).ToArray();
        Assert.Equal([(0, 1.0), (66, 1.0), (67, 0.0), (69, 0.0), (70, 1.0)], keys);

        string text = output.ToJson();
        Assert.Contains("\"value\": 0.0", text);
        Assert.Contains("\"value\": 1.0", text);
    }

    [Fact]
    public void Existing_user_mutes_follow_their_frames_to_the_new_position()
    {
        var json = SyntheticProject.Stitched([(0, 600, 0)], 0, 600, volume: [(0, 1.0), (149, 1.0), (150, 0.0), (159, 0.0), (160, 1.0)]);
        var project = CamtasiaProject.Parse(json);
        var audio = new AudioAnalysis
        {
            SampleRate = Sr, Length = 20,
            Speech = [new(1.0, 2.0, -20), new(5.0, 6.0, -20), new(6.2, 7.0, -20), new(12.0, 13.0, -20)],
        };
        var plan = EditPlanner.Plan(project.GetClip(), audio, null, PlanSettings.Default);
        var output = ProjectWriter.Build(project, plan, FakeWav(plan));

        // user mute at old frames 150..159 sits in the kept range 144..216 which starts at new frame 66: 150 -> 72
        var keys = output.GetClip(allowCleanedAudioTrack: true).Volume.Select(k => (k.Time, k.Value)).ToArray();
        Assert.Equal([(0, 1.0), (71, 1.0), (72, 0.0), (81, 0.0), (82, 1.0)], keys);
    }

    [Fact]
    public void The_input_project_is_never_modified()
    {
        var (project, clip, audio, _) = Basic();
        string before = project.ToJson();
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        ProjectWriter.Build(project, plan, FakeWav(plan));
        Assert.Equal(before, project.ToJson());
    }

    [Fact]
    public void Unknown_fields_on_the_clip_and_segments_survive_the_rebuild()
    {
        var (project, _, audio, _) = Basic();
        var stitched = project.Tracks[0]!["medias"]![0]!;
        stitched["futureClipField"] = "keep";
        stitched["medias"]![0]!["futureSegmentField"] = new JsonObject { ["n"] = 5 };
        project.Root["futureTopLevel"] = true;

        var plan = EditPlanner.Plan(project.GetClip(), audio, null, PlanSettings.Default);
        var output = CamtasiaProject.Parse(ProjectWriter.Build(project, plan, FakeWav(plan)).ToJson());

        var outClip = output.GetClip(allowCleanedAudioTrack: true);
        Assert.Equal("keep", (string?)outClip.Node["futureClipField"]);
        Assert.All(outClip.Segments, s => Assert.Equal(5, (int)s.Node["futureSegmentField"]!["n"]!));
        Assert.True((bool)output.Root["futureTopLevel"]!);
    }

    [Fact]
    public void A_lone_UnifiedMedia_comes_out_as_a_stitched_clip()
    {
        var root = SyntheticProject.Parse(SyntheticProject.Stitched([(0, 600, 0)], 0, 600));
        var track = root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]![0]!;
        var unified = track["medias"]![0]!["medias"]![0]!.DeepClone();
        unified["mediaStart"] = 0; unified["mediaDuration"] = 600;          // a lone clip's own window is its visible part
        track["medias"] = new JsonArray(unified);
        var project = CamtasiaProject.Parse(root.ToJsonString());
        var clip = project.GetClip();
        Assert.False(clip.IsStitched);

        var audio = new AudioAnalysis { SampleRate = Sr, Length = 20, Speech = [new(1.0, 2.0, -20), new(12.0, 13.0, -20)] };
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var output = ProjectWriter.Build(project, plan, FakeWav(plan));

        var outClip = CamtasiaProject.Parse(output.ToJson()).GetClip(allowCleanedAudioTrack: true);
        Assert.True(outClip.IsStitched);
        Assert.Equal(plan.NewMediaDuration, outClip.MediaDuration);
        Assert.True(outClip.Segments.Count >= 2);
        var ids = ProjectJson.AllIds(output.Root);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void Re_rendering_the_output_project_reproduces_the_cleaned_audio()
    {
        var (project, clip, audio, source) = Basic(a => a.Mutes.Add(new NoiseMute(4.85, 4.9, -50, 145, 148)));
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var heard = ClipAudioRenderer.RenderWindow(clip, source);
        var cleaned = CleanedAudio.Build(heard, plan);

        var outClip = CamtasiaProject.Parse(ProjectWriter.Build(project, plan, FakeWav(plan)).ToJson()).GetClip(allowCleanedAudioTrack: true);
        var rerender = ClipAudioRenderer.RenderWindow(outClip, source);

        Assert.Equal(cleaned.Length, rerender.Audio.Length);
        for (int c = 0; c < 2; c++) Assert.Equal(cleaned.Channels[c], rerender.Audio.Channels[c]);

        // and the mute is really in there: old frames 145..147 -> new stitched 67..69 -> 43..45 in the cleaned window
        Assert.All(cleaned.Channels[0][(43 * F)..(46 * F)], v => Assert.Equal(0f, v));
        Assert.NotEqual(0f, cleaned.Channels[0][42 * F + 5]);
        Assert.NotEqual(0f, cleaned.Channels[0][46 * F + 5]);
    }

    [Fact]
    public void Re_rendered_output_differs_from_the_wav_only_where_clicks_were_removed()
    {
        var click = new ClickIsland(5.3, 5.31, 10, -50, 9999, 9999, (int)(5.3 * Sr), (int)(5.31 * Sr));
        var (project, clip, audio, source) = Basic(a => a.Clicks.Add(click));
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        Assert.Single(plan.ActiveClicks);
        var heard = ClipAudioRenderer.RenderWindow(clip, source);
        var cleaned = CleanedAudio.Build(heard, plan);
        var outClip = CamtasiaProject.Parse(ProjectWriter.Build(project, plan, FakeWav(plan)).ToJson()).GetClip(allowCleanedAudioTrack: true);
        var rerender = ClipAudioRenderer.RenderWindow(outClip, source);

        int fade = ClickDetector.FadeSamples(Sr);
        int clickStartInCleaned = (int)((plan.TimeMap.OriginalToCleaned(5.3)) * Sr);
        int lo = clickStartInCleaned - fade, hi = clickStartInCleaned + (click.SampleEnd - click.SampleStart) + fade;
        int differing = 0;
        for (int i = 0; i < cleaned.Length; i++)
        {
            if (cleaned.Channels[0][i] == rerender.Audio.Channels[0][i]) continue;
            differing++;
            Assert.InRange(i, lo, hi);
        }
        Assert.True(differing > 0, "the click should have been removed from the wav");
        Assert.True(differing <= hi - lo);
    }

    // ---- loudness, wav, csv ----------------------------------------------------------------------------------

    [Fact]
    public void Loudness_of_a_minus_23_dBFS_stereo_sine_reads_minus_23_LUFS()
    {
        double amp = Math.Pow(10, -23.0 / 20);                                      // the EBU R128 reference level
        var tone = Enumerable.Range(0, Sr * 10).Select(i => (float)(amp * Math.Sin(2 * Math.PI * 997 * i / Sr))).ToArray();
        var lufs = LoudnessMeter.IntegratedLufs(new AudioBuffer(Sr, [tone, (float[])tone.Clone()]));
        Assert.Equal(-23.0, lufs, 1);
    }

    [Fact]
    public void K_weighting_at_48k_reproduces_the_coefficients_printed_in_BS1770()
    {
        var s = LoudnessMeter.KWeightingSections(48000);
        Assert.Equal(1.53512485958697, s[0].B0, 10);
        Assert.Equal(-2.69169618940638, s[0].B1, 10);
        Assert.Equal(1.19839281085285, s[0].B2, 10);
        Assert.Equal(-1.69065929318241, s[0].A1, 10);
        Assert.Equal(0.73248077421585, s[0].A2, 10);
        Assert.Equal((1.0, -2.0, 1.0), (s[1].B0, s[1].B1, s[1].B2));
        Assert.Equal(-1.99004745483398, s[1].A1, 10);
        Assert.Equal(0.99007225036621, s[1].A2, 10);
    }

    [Fact]
    public void Loudness_gates_out_silence_and_handles_all_silent_input()
    {
        double amp = Math.Pow(10, -23.0 / 20);
        var tone = new float[Sr * 20];
        for (int i = 0; i < Sr * 5; i++) tone[i] = (float)(amp * Math.Sin(2 * Math.PI * 997 * i / Sr));     // 5 s of tone, 15 s of nothing
        var audio = new AudioBuffer(Sr, [tone, (float[])tone.Clone()]);
        // Ungated this would read -29 LUFS (15 of 20 s silent). The few 400 ms blocks straddling the end of the tone are
        // only partly tone but still above the relative gate, which is why it is not exactly -23.00.
        Assert.InRange(LoudnessMeter.IntegratedLufs(audio), -23.25, -22.95);
        Assert.Equal(double.NegativeInfinity, LoudnessMeter.IntegratedLufs(AudioBuffer.Silence(Sr, 2, Sr * 3)));
    }

    [Fact]
    public void Wav_round_trip_is_bit_exact_for_16_bit_audio()
    {
        var rng = new Random(5);
        var samples = new short[2][];
        for (int c = 0; c < 2; c++) samples[c] = Enumerable.Range(0, 5000).Select(_ => (short)rng.Next(short.MinValue, short.MaxValue + 1)).ToArray();
        samples[0][0] = short.MinValue; samples[0][1] = short.MaxValue;
        var buf = new AudioBuffer(Sr, samples.Select(ch => ch.Select(s => s / 32768f).ToArray()).ToArray());

        string path = Path.Combine(Path.GetTempPath(), $"cc-test-{Guid.NewGuid():N}.wav");
        try
        {
            WavIo.Write(path, buf);
            var back = WavIo.Read(path);
            Assert.Equal(Sr, back.SampleRate);
            Assert.Equal(2, back.ChannelCount);
            Assert.Equal(5000, back.Length);
            for (int c = 0; c < 2; c++) Assert.Equal(buf.Channels[c], back.Channels[c]);
            Assert.InRange(new FileInfo(path).Length - 5000 * 4, 44, 80);          // 16-bit stereo data plus a small header
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Cut_list_csv_uses_original_times_and_the_four_action_names()
    {
        var (_, clip, audio, _) = Basic(a =>
        {
            a.Mutes.Add(new NoiseMute(4.85, 4.9, -50, 145, 148));
            a.Checks.Add(new CheckCandidate(12.0, 13.0, -20, 5.0, 7.0, 0.1));
        });
        var plan = EditPlanner.Plan(clip, audio, null, PlanSettings.Default);
        var lines = CutListCsv.Build(plan).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();

        Assert.Equal("start (orig),end (orig),length s,action,reason", lines[0]);
        Assert.Contains(lines, l => l.StartsWith("0:00.00,0:00.80,0.8,trim,"));
        Assert.Contains(lines, l => l.StartsWith("0:02.20,0:04.80,2.6,cut,"));
        Assert.Contains(lines, l => l.StartsWith("0:04.85,0:04.90,0.05,click,"));
        Assert.Contains(lines, l => l.StartsWith("0:12.00,0:13.00,1,CHECK,"));
        Assert.Contains(lines, l => l.StartsWith("0:13.50,0:20.00,6.5,trim,"));

        static double Seconds(string mmss) { var p = mmss.Split(':'); return int.Parse(p[0]) * 60 + double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture); }
        var starts = lines.Skip(1).Select(l => Seconds(l.Split(',')[0])).ToList();
        Assert.Equal(starts.OrderBy(s => s).ToList(), starts);                  // rows are in time order
    }

    [Theory]
    [InlineData(0, "0:00.00")]
    [InlineData(59.999, "1:00.00")]
    [InlineData(236.0, "3:56.00")]
    [InlineData(61.5, "1:01.50")]
    public void Mmss_never_prints_sixty_seconds(double t, string expected) => Assert.Equal(expected, CutListCsv.Mmss(t));

    // ---- helpers ---------------------------------------------------------------------------------------------

    /// <summary>Times and positions must be JSON integers (no decimal point), as Camtasia requires.</summary>
    private static void AssertWholeNumbers(JsonNode node)
    {
        string[] intKeys = ["start", "duration", "mediaStart", "mediaDuration", "time", "endTime", "src", "trackNumber", "id"];
        void Walk(JsonNode? n, string path)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (k, v) in o)
                    {
                        if (intKeys.Contains(k) && v is JsonValue jv && v.GetValueKind() == System.Text.Json.JsonValueKind.Number)
                        {
                            string raw = jv.ToJsonString();
                            Assert.True(!raw.Contains('.') && !raw.Contains('E') && !raw.Contains('e'), $"{path}.{k} = {raw} must be an integer");
                        }
                        Walk(v, $"{path}.{k}");
                    }
                    break;
                case JsonArray a:
                    for (int i = 0; i < a.Count; i++) Walk(a[i], $"{path}[{i}]");
                    break;
            }
        }
        Walk(node, "$");
    }
}
