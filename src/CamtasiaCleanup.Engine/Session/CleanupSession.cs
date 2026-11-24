using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Media;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Rendering;

namespace CamtasiaCleanup.Engine.Session;

public sealed record Progress(string Stage, double Fraction);

public sealed record ExportOptions(bool CutListCsv = true, bool PreviewMp4 = true);

/// <param name="WavPath">The cleaned audio file (the first one, when the project has several clips).</param>
/// <param name="WavPaths">One cleaned audio file per clip.</param>
/// <param name="PreviewNote">Why no preview was made, when one was asked for.</param>
public sealed record ExportResult(
    string ProjectPath, string WavPath, string? CutListPath, string? PreviewPath, string Folder,
    double OriginalSeconds, double CleanedSeconds, IReadOnlyList<string>? WavPaths = null, string? PreviewNote = null);

/// <summary>The recording named in the project is not where the project says it is.</summary>
public sealed class RecordingNotFoundException(string path) : Exception($"The recording could not be found:\n{path}")
{
    public string Path { get; } = path;
}

/// <summary>One clip of the project with what has been worked out about it so far.</summary>
public sealed class ClipWork(ClipModel clip)
{
    public ClipModel Clip { get; } = clip;
    public int Index => Clip.Index;
    /// <summary>The recording this clip plays (its id in the project's source bin).</summary>
    public long SourceId => Clip.AudioSourceId;
    public string? StoredRecordingPath { get; internal set; }
    public string? RecordingPath { get; internal set; }
    public bool RecordingFound => RecordingPath is not null && File.Exists(RecordingPath);
    public AnalysisData? Analysis { get; internal set; }
    /// <summary>The clip's audio as heard on the timeline. Null until audio has been decoded (a cached analysis does not need it).</summary>
    public HeardAudio? Heard { get; internal set; }
}

/// <summary>One project, from opening it to exporting the cleaned copy. Safe to drive from a UI thread; heavy work is async.</summary>
public sealed class CleanupSession
{
    private readonly AnalysisCache _cache;
    private readonly Dictionary<long, string> _videoPaths = [];            // recordings shown on screen, by source id
    private readonly Dictionary<long, MotionAnalysis> _motions = [];
    private ProjectMotion? _projectMotion;

    private CleanupSession(CamtasiaProject project, IReadOnlyList<ClipModel> clips, string projectPath, AnalysisCache cache)
    {
        Project = project; ProjectPath = projectPath; _cache = cache;
        Clips = clips.Select(c => new ClipWork(c)).ToList();
        Overlays = project.GetOverlays();
        Video = new TimelineVideo(clips, Overlays);
        foreach (var w in Clips)
        {
            string? stored = project.FindSource(w.SourceId)?["src"]?.GetValue<string>();
            w.StoredRecordingPath = stored;
            w.RecordingPath = stored is null ? null : project.ResolveMediaPath(stored);
        }
        foreach (long id in Video.Sources)
            if (project.FindSource(id)?["src"]?.GetValue<string>() is { } s) _videoPaths[id] = project.ResolveMediaPath(s);
    }

    public CamtasiaProject Project { get; }
    /// <summary>Every clip on the first track, in timeline order. Most projects have just one.</summary>
    public IReadOnlyList<ClipWork> Clips { get; }
    /// <summary>Things worth telling the user about how this project will be treated (not problems: the project can be cleaned).</summary>
    public IReadOnlyList<string> Notes
    {
        get
        {
            var notes = new List<string>();
            // The first track holds only picture (a video imported without sound); the voice-over is an audio clip on a track above.
            if (Clips.Any(c => c.Clip.TrackIndex > 0))
                notes.Add("The first track has no sound (a video imported on its own); the narration is a separate audio clip from a Camtasia recording on a track above. " +
                          "That audio clip is what gets cleaned, and the video is cut and moved to match. The original audio clip is muted in the cleaned project, and the cleaned audio sits on a new track.");
            int n = Clips.Count(c => c.Clip.Companions.Count > 0);
            if (n == 0) return notes;
            string which = Clips.Count == 1 ? "The clip has" : n == Clips.Count ? $"All {n} clips have" : $"{n} of {Clips.Count} clips have";
            notes.Add($"{which} narration on separate audio clips on another track. The cleaned audio is built from those, at their own timing, and they are muted in the cleaned project. If the clip has sound of its own as well (a file played during the recording), it is kept as a second audio clip, so the two are not merged.");
            return notes;
        }
    }

    /// <summary>The clips above the first track. They are moved and cut with the first track, not cleaned.</summary>
    public IReadOnlyList<OverlayClip> Overlays { get; }
    public TimelineVideo Video { get; }
    /// <summary>The first clip. For a project with a single clip, the clip.</summary>
    public ClipModel Clip => Clips[0].Clip;
    public string ProjectPath { get; }
    public string? StoredRecordingPath => Clips[0].StoredRecordingPath;
    public string? RecordingPath => Clips[0].RecordingPath;
    /// <summary>True when every recording the clips on the first track play is where the project says it is.</summary>
    public bool RecordingFound => Clips.All(c => c.RecordingFound);
    /// <summary>Paths of recordings the project names that are not on disk.</summary>
    public IReadOnlyList<string> MissingRecordings => Clips.Where(c => !c.RecordingFound).Select(c => c.RecordingPath ?? c.StoredRecordingPath ?? "(no path in the project)").Distinct().ToList();
    /// <summary>More than one recording, audio-only clips or b-roll: the preview video cannot be made for these.</summary>
    public bool IsComplex => Overlays.Count > 0 || Clips.Select(c => c.SourceId).Distinct().Count() > 1 || Clips.Any(c => !c.Clip.HasVideo);

    /// <summary>The first clip's analysis (see <see cref="Clips"/> for the others).</summary>
    public AnalysisData? Analysis => Clips[0].Analysis;
    /// <summary>The first clip's heard audio.</summary>
    public HeardAudio? Heard => Clips[0].Heard;

    public static CleanupSession Open(string projectPath, AnalysisCache? cache = null)
    {
        var project = CamtasiaProject.Load(projectPath);
        // A project this tool already wrote carries its cleaned audio as a clip. Cleaning it again would add a second copy
        // of the narration on top of that one, so both would play. The original project has everything needed.
        if (project.FindEarlierCleanedAudio() is { } earlier)
            throw new UnsupportedProjectException(
                $"This project has already been cleaned by Camtasia Cleanup (it contains the cleaned audio \"{earlier}\"). " +
                "Open the original project instead; cleaning this one again would play the narration twice.");
        var clips = project.GetClips();
        return new CleanupSession(project, clips, projectPath, cache ?? new AnalysisCache());
    }

    /// <summary>Points the session at a recording when the path stored in the project no longer exists (the first missing one).</summary>
    public void LocateRecording(string path)
    {
        if (!File.Exists(path)) throw new RecordingNotFoundException(path);
        var missing = Clips.FirstOrDefault(c => !c.RecordingFound) ?? Clips[0];
        foreach (var w in Clips.Where(c => c.SourceId == missing.SourceId)) { w.RecordingPath = path; }
        if (_videoPaths.ContainsKey(missing.SourceId)) _videoPaths[missing.SourceId] = path;
        foreach (var w in Clips) { w.Analysis = null; w.Heard = null; }
        _motions.Clear(); _projectMotion = null;
    }

    // ---- analysis --------------------------------------------------------------------------------------------

    public async Task AnalyzeAsync(IProgress<Progress>? progress = null, bool useCache = true, CancellationToken ct = default)
    {
        if (!RecordingFound) throw new RecordingNotFoundException(MissingRecordings[0]);
        var tools = FfmpegLocator.Locate();

        progress?.Report(new("Reading the recordings…", 0));
        string KeyFor(ClipWork w) => Clips.Count == 1
            ? AnalysisCache.ComputeKey(ProjectPath, w.RecordingPath!)
            : AnalysisCache.ComputeKey(ProjectPath, w.RecordingPath!) + $"-c{w.Index + 1}";

        // What is saved already: each clip's analysis, and each on-screen recording's movement.
        var cached = new Dictionary<int, AnalysisData>();
        if (useCache)
            foreach (var w in Clips)
                if (_cache.TryLoad(KeyFor(w)) is { } hit) cached[w.Index] = hit;
        _motions.Clear(); _projectMotion = null;
        var motionKeys = new Dictionary<long, string>();
        foreach (var (id, path) in _videoPaths)
        {
            if (!File.Exists(path)) continue;                                // b-roll whose recording is gone: its screen changes are simply not seen
            motionKeys[id] = AnalysisCache.ComputeRecordingKey(path);
            if (useCache && _cache.TryLoadMotion(motionKeys[id]) is { } m) _motions[id] = m;
        }
        foreach (var w in Clips)                                             // an older single-clip cache holds the movement strip with the clip
            if (cached.TryGetValue(w.Index, out var hit) && w.Clip.HasVideo && !_motions.ContainsKey(w.SourceId) && hit.Motion.Percent.Length > 0)
            {
                _motions[w.SourceId] = hit.Motion;
                if (motionKeys.TryGetValue(w.SourceId, out var mk)) _cache.SaveMotion(mk, hit.Motion);
            }

        var needAudio = Clips.Where(c => !cached.ContainsKey(c.Index)).GroupBy(c => c.SourceId).ToList();
        var needMotion = motionKeys.Keys.Where(id => !_motions.ContainsKey(id)).ToList();
        int units = needAudio.Count + needMotion.Count;
        if (units == 0)
        {
            foreach (var w in Clips) w.Analysis = WithMotion(cached[w.Index], w, fromCache: true);
            progress?.Report(new("Loaded the saved analysis", 1));
            return;
        }

        // Several ffmpeg runs at once is enough: each already uses several cores.
        using var gate = new SemaphoreSlim(2);
        double done = 0;
        string stage = "Analysing…";
        void Report(string s, double within = 0) { stage = s; progress?.Report(new(stage, 0.05 + 0.85 * Math.Min(1, (done + within) / units))); }
        var results = new Dictionary<int, (HeardAudio Heard, AudioAnalysis Audio, WaveformPeaks Peaks)>();
        var lockObj = new object();

        var tasks = new List<Task>();
        foreach (long id in needMotion)
        {
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    string path = _videoPaths[id];
                    Report("Decoding video…");
                    var info = await MediaDecoder.ProbeAsync(tools, path, ct);
                    if (info.VideoWidth is null) return;
                    var motion = await MediaDecoder.AnalyzeMotionAsync(tools, path, info, null, ct);
                    lock (lockObj) { _motions[id] = motion; done++; }
                    _cache.SaveMotion(motionKeys[id], motion);
                    Report("Decoded video");
                }
                finally { gate.Release(); }
            }, ct));
        }
        foreach (var group in needAudio)
        {
            var clips = group.ToList();
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    Report("Decoding audio…");
                    var streams = new AudioStreams(tools);
                    foreach (var w in clips)
                    {
                        ct.ThrowIfCancellationRequested();
                        string which = Clips.Count > 1 ? $" (clip {w.Index + 1} of {Clips.Count})" : "";
                        var heard = await RenderHeardAsync(w, streams, null, ct);
                        Report("Finding pauses" + which + "…");
                        var audio = AudioAnalyzer.Analyze(heard, w.Clip, ct);
                        Report("Finding clicks" + which + "…");
                        var peaks = WaveformPeaks.Build(heard.Audio);
                        lock (lockObj) results[w.Index] = (heard, audio, peaks);
                    }
                    lock (lockObj) done++;
                }
                finally { gate.Release(); }
            }, ct));
        }
        await Task.WhenAll(tasks);

        foreach (var w in Clips)
        {
            if (results.TryGetValue(w.Index, out var r))
            {
                w.Heard = r.Heard;
                w.Analysis = new AnalysisData { Audio = r.Audio, Motion = _motions.GetValueOrDefault(w.SourceId) ?? new MotionAnalysis(), Peaks = r.Peaks };
            }
            else w.Analysis = WithMotion(cached[w.Index], w, fromCache: true);
        }

        progress?.Report(new("Saving the analysis…", 0.95));
        foreach (var w in Clips)
            if (results.ContainsKey(w.Index)) _cache.Save(KeyFor(w), w.Analysis!);
        progress?.Report(new("Done", 1));
    }

    // ---- decoding what each clip plays ---------------------------------------------------------------------------

    /// <summary>Decodes each (recording, audio stream) once for as long as it is held, so clips that share one do not decode it again.</summary>
    private sealed class AudioStreams(FfmpegTools tools)
    {
        private readonly Dictionary<(string Path, int Stream), AudioBuffer> _decoded = [];

        public async Task<AudioBuffer> GetAsync(string path, int stream, IProgress<double>? progress, CancellationToken ct)
        {
            if (_decoded.TryGetValue((path, stream), out var hit)) return hit;
            var info = await MediaDecoder.ProbeAsync(tools, path, ct);
            if (info.AudioSampleRate is null) throw new UnsupportedProjectException("A recording in this project has no audio track, so there is nothing to clean: " + Path.GetFileName(path));
            var audio = await MediaDecoder.DecodeAudioAsync(tools, path, info, progress, ct, stream);
            _decoded[(path, stream)] = audio;
            return audio;
        }
    }

    /// <summary>The recording an audio-only clip on another track plays, resolved against the project folder.</summary>
    private string? CompanionPath(AudioCompanion c) =>
        Project.FindSource(c.SourceId)?["src"]?.GetValue<string>() is { } src ? Project.ResolveMediaPath(src) : null;

    /// <summary>The clip as heard: its own audio stream, plus each separate audio clip that carries its narration, at its own timing.</summary>
    private async Task<HeardAudio> RenderHeardAsync(ClipWork w, AudioStreams streams, IProgress<double>? progress, CancellationToken ct)
    {
        var own = await streams.GetAsync(w.RecordingPath!, Project.AudioStreamOrdinal(w.SourceId, w.Clip.AudioTrackNumber), progress, ct);
        var others = new Dictionary<AudioCompanion, AudioBuffer>();
        foreach (var c in w.Clip.Companions)
        {
            string path = CompanionPath(c) ?? throw new RecordingNotFoundException("(no path in the project)");
            if (!File.Exists(path)) throw new RecordingNotFoundException(path);
            others[c] = await streams.GetAsync(path, Project.AudioStreamOrdinal(c.SourceId, c.TrackNumber), progress, ct);
        }
        return ClipAudioRenderer.RenderWindow(w.Clip, own, c => others.GetValueOrDefault(c));
    }

    private AnalysisData WithMotion(AnalysisData data, ClipWork w, bool fromCache) =>
        new() { Audio = data.Audio, Motion = _motions.GetValueOrDefault(w.SourceId) ?? data.Motion, Peaks = data.Peaks, FromCache = fromCache };

    /// <summary>Decodes the recordings' audio and renders each clip as heard. Needed for playback, the cleaned waveform and export.</summary>
    public async Task EnsureAudioAsync(IProgress<Progress>? progress = null, CancellationToken ct = default)
    {
        var todo = Clips.Where(c => c.Heard is null).GroupBy(c => c.SourceId).ToList();
        if (todo.Count == 0) return;
        if (!RecordingFound) throw new RecordingNotFoundException(MissingRecordings[0]);
        var tools = FfmpegLocator.Locate();
        int n = 0;
        foreach (var group in todo)
        {
            double at = (double)n++ / todo.Count;
            progress?.Report(new("Decoding audio…", at));
            var streams = new AudioStreams(tools);
            var decodeProgress = new Progress<double>(p => progress?.Report(new("Decoding audio…", at + p / todo.Count)));
            foreach (var w in group) w.Heard = await RenderHeardAsync(w, streams, decodeProgress, ct);
        }
        progress?.Report(new("Audio ready", 1));
    }

    // ---- planning --------------------------------------------------------------------------------------------

    private ProjectMotion Motion => _projectMotion ??= new ProjectMotion(Video, _motions);

    /// <summary>
    /// Percent of the screen changing at <paramref name="seconds"/> into the clip's trim window, looking at whatever is on
    /// screen then (null if unknown). Differs from the clip's own recording when b-roll covers it or it has no picture.
    /// </summary>
    public double? MotionPercentAt(ClipWork clip, double seconds) =>
        Motion.PercentAt(clip.Clip.TimelineStart + seconds * clip.Clip.EditRate);

    /// <summary>True if the clip's picture is not its own recording's: audio-only narration, or b-roll over it.</summary>
    public bool NeedsProjectMotion(ClipWork clip) =>
        !clip.Clip.HasVideo || Video.OverlaysCover(clip.Clip.TimelineStart, clip.Clip.TimelineStart + clip.Clip.MediaDuration);

    /// <summary>Instant: pure arithmetic over the cached analysis of the first clip.</summary>
    public EditPlan Plan(PlanSettings settings, PlanOverrides? overrides = null)
    {
        var a = Analysis ?? throw new InvalidOperationException("Analyse the project before planning.");
        return EditPlanner.Plan(Clip, a.Audio, a.Motion, settings, overrides, NeedsProjectMotion(Clips[0]) ? MovingFor(Clips[0]) : null);
    }

    private Func<double, bool> MovingFor(ClipWork w) => t => Motion.IsMoving(w.Clip.TimelineStart + t * w.Clip.EditRate);

    /// <summary>
    /// Instant: plans every clip. <paramref name="overrides"/> has one entry per clip (the user's ticks for that clip).
    /// A clip with no speech in a project of several clips is left as it is; a single clip with no speech is an error.
    /// </summary>
    public ProjectPlan PlanProject(PlanSettings settings, IReadOnlyList<PlanOverrides>? overrides = null)
    {
        var plans = new List<EditPlan>();
        for (int i = 0; i < Clips.Count; i++)
        {
            var w = Clips[i];
            var a = w.Analysis ?? throw new InvalidOperationException("Analyse the project before planning.");
            var ov = overrides is not null && i < overrides.Count ? overrides[i] : null;
            try { plans.Add(EditPlanner.Plan(w.Clip, a.Audio, a.Motion, settings, ov, NeedsProjectMotion(w) ? MovingFor(w) : null)); }
            catch (NoSpeechException) when (Clips.Count > 1) { plans.Add(EditPlanner.Unchanged(w.Clip)); }
        }
        return new ProjectPlan(plans, Overlays);
    }

    // ---- export ----------------------------------------------------------------------------------------------

    public static string OutputPath(string projectPath, string suffix)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        return Path.Combine(dir, Path.GetFileNameWithoutExtension(projectPath) + "-cleaned" + suffix);
    }

    public Task<ExportResult> ExportAsync(EditPlan plan, ExportOptions options, IProgress<Progress>? progress = null, CancellationToken ct = default) =>
        ExportAsync(new ProjectPlan([plan], Overlays), options, progress, ct);

    public async Task<ExportResult> ExportAsync(ProjectPlan plan, ExportOptions options, IProgress<Progress>? progress = null, CancellationToken ct = default)
    {
        if (plan.Clips.Count != Clips.Count) throw new ArgumentException("The plan does not cover every clip in the project.", nameof(plan));
        await EnsureAudioAsync(progress, ct);

        int n = Clips.Count;
        string projectOut = OutputPath(ProjectPath, ".tscproj");
        var wavOuts = Enumerable.Range(0, n).Select(i => OutputPath(ProjectPath, n == 1 ? "-audio.wav" : $"-audio-{i + 1}.wav")).ToList();
        string csvOut = OutputPath(ProjectPath, "-cutlist.csv");
        string previewOut = OutputPath(ProjectPath, "-preview.mp4");
        foreach (var p in wavOuts.Concat([projectOut, csvOut, previewOut]))
            if (string.Equals(Path.GetFullPath(p), Path.GetFullPath(ProjectPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The output would overwrite the input project.");

        var cleanedClips = new List<AudioBuffer>();                    // each clip's sound as one mix, for the preview
        var wavSets = new List<IReadOnlyList<WavInfo>>();              // each clip's cleaned audio files (more than one when kept apart)
        var written = new List<string>();
        bool anySeparated = false;
        for (int i = 0; i < n; i++)
        {
            string which = n > 1 ? $" (clip {i + 1} of {n})" : "";
            double at = 0.05 + 0.2 * i / n;
            progress?.Report(new("Building the cleaned audio" + which + "…", at));
            var heard = Clips[i].Heard!;
            var clipPlan = plan.Clips[i];
            var stemBuffers = await Task.Run(() => CleanedAudio.BuildStems(heard, clipPlan), ct);
            var cleaned = stemBuffers is null
                ? await Task.Run(() => CleanedAudio.Build(heard, clipPlan), ct)
                : await Task.Run(() => CleanedAudio.Sum(stemBuffers.Select(s => s.Audio).ToList()), ct);
            CleanedAudio.AssertMatchesClip(cleaned, clipPlan);
            cleanedClips.Add(cleaned);

            // Narration on separate audio clips and a sound of its own on the clip (a file played during the recording): keep them
            // as two audio clips, cut and cleaned the same way, so their levels can still be set apart in Camtasia. If only one of
            // them has any sound there is nothing to keep apart and the single file is written as before.
            var stems = new List<(string Name, int Lane, AudioBuffer Audio)>();
            foreach (var (name, audio) in stemBuffers ?? [])
                if (audio.PeakLinear() >= AudibleStemPeak) stems.Add((name, name == HeardStem.NarrationName ? 0 : 1, audio));

            progress?.Report(new("Writing the audio file" + which + "…", at + 0.1 / n));
            var set = new List<WavInfo>();
            if (stems.Count > 1)
            {
                anySeparated = true;
                foreach (var (name, lane, audio) in stems)
                {
                    string wavOut = OutputPath(ProjectPath, (n == 1 ? "-audio-" : $"-audio-{i + 1}-") + name + ".wav");
                    await Task.Run(() => WavIo.Write(wavOut, audio), ct);
                    set.Add(new WavInfo(Path.GetFullPath(wavOut), audio.SampleRate, audio.ChannelCount, audio.Length,
                        LoudnessMeter.IntegratedLufs(audio), audio.PeakLinear(), lane));
                    written.Add(wavOut);
                }
            }
            else
            {
                string wavOut = wavOuts[i];
                await Task.Run(() => WavIo.Write(wavOut, cleaned), ct);
                set.Add(new WavInfo(Path.GetFullPath(wavOut), cleaned.SampleRate, cleaned.ChannelCount, cleaned.Length,
                    LoudnessMeter.IntegratedLufs(cleaned), cleaned.PeakLinear()));
                written.Add(wavOut);
            }
            wavSets.Add(set);
        }

        progress?.Report(new("Writing the project…", 0.25));
        var output = ProjectWriter.BuildSeparated(Project, plan, wavSets);
        var problems = OutputVerifier.Check(output, wavSets.Select(s => (s[0].Samples, s[0].SampleRate)).ToList());
        if (problems.Count > 0)
            throw new InvalidOperationException("The cleaned project failed its own checks and was not written:\n • " + string.Join("\n • ", problems));
        output.Save(projectOut);

        string? csv = null;
        if (options.CutListCsv)
        {
            await File.WriteAllTextAsync(csvOut, CutListCsv.Build(plan), new System.Text.UTF8Encoding(true), ct);
            csv = csvOut;
        }

        string? preview = null, previewNote = null;
        if (options.PreviewMp4 && IsComplex)
            previewNote = "No preview video: this project has several recordings, audio-only clips or b-roll, which the preview does not support. Open the cleaned project in Camtasia to watch it.";
        else if (options.PreviewMp4)
        {
            var tools = FfmpegLocator.Locate();
            // The preview has one soundtrack: the clips' cleaned audio joined in order (gaps between clips are left out).
            string joinedWav = wavOuts[0];
            string? temp = null;
            if (n > 1 || anySeparated)
            {
                temp = Path.Combine(Path.GetTempPath(), "CamtasiaCleanup-" + Guid.NewGuid().ToString("N") + ".wav");
                var all = AudioBuffer.Concat(cleanedClips);
                await Task.Run(() => WavIo.Write(temp, all), ct);
                joinedWav = temp;
            }
            try
            {
                await PreviewRenderer.RenderAsync(tools, RecordingPath!, plan.Clips, joinedWav, previewOut,
                    new Progress<(string Stage, double Fraction)>(p => progress?.Report(new(p.Stage, 0.3 + 0.7 * p.Fraction))), ct);
            }
            finally { if (temp is not null) try { File.Delete(temp); } catch (IOException) { } }
            preview = previewOut;
        }

        progress?.Report(new("Done", 1));
        return new ExportResult(projectOut, written[0], csv, preview, Path.GetDirectoryName(projectOut)!, plan.OriginalSeconds, plan.CleanedSeconds, written, previewNote);
    }

    /// <summary>A cleaned stem quieter than this (-60 dBFS peak) counts as silence: it is not written as an audio clip of its own.</summary>
    private const double AudibleStemPeak = 0.001;
}
