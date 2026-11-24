using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CamtasiaCleanup.App.Controls;
using CamtasiaCleanup.App.Services;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;
using CamtasiaCleanup.Engine.Dsp;
using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Project;
using CamtasiaCleanup.Engine.Session;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace CamtasiaCleanup.App.ViewModels;

public enum ViewMode { Original, Cleaned }

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly UserSettings _user = UserSettings.Load();
    private List<PlanOverrides> _overrides = [new()];          // one set of ticks per clip
    private bool _ticksExported;                               // the current ticks are what was last exported, so nothing is lost by opening another project
    private readonly AudioPlayer _player = new();
    private readonly DispatcherTimer _timer;
    private CleanupSession? _session;
    private ProjectPlan? _projectPlan;
    private int _activeClip;

    /// <summary>The clip being shown. Settings and export cover every clip; the timeline and list show this one.</summary>
    private ClipWork? ActiveWork => _session is { } s && _activeClip < s.Clips.Count ? s.Clips[_activeClip] : null;
    private EditPlan? ActivePlan => _projectPlan is { } p && _activeClip < p.Clips.Count ? p.Clips[_activeClip] : null;
    private CancellationTokenSource? _cts;
    private AudioBuffer? _cleaned;
    private WaveformPeaks? _cleanedPeaks;
    private int _cleanedVersion;
    private bool _applyingSettings;

    public MainViewModel()
    {
        ApplySettings(_user.Plan);
        ExportCutList = _user.ExportCutList;
        ExportPreview = _user.ExportPreview;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => { if (_player.IsPlaying) Playhead = _player.PositionSeconds; };
        _player.Finished += (_, _) => { IsPlaying = false; _timer.Stop(); };
        TimelineMessage = "Open a Camtasia project to begin";
    }

    /// <summary>Raised when the timeline should scroll to show a moment (centered).</summary>
    public event EventHandler<double>? RevealRequested;

    public ObservableCollection<ActionRow> Rows { get; } = [];

    // ---- project ------------------------------------------------------------------------------------------------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProject))] private string _projectName = "No project open";
    [ObservableProperty] private string _projectMeta = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AnalyzeCommand))] private bool _recordingFound = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasWarning))] private string _warningText = "";
    public bool HasWarning => WarningText.Length > 0;
    private string _projectWarning = "";

    public bool HasProject => _session is not null;
    public bool ShowRecordingBanner => HasProject && !RecordingFound;

    // ---- settings -----------------------------------------------------------------------------------------------

    [ObservableProperty] private double _pauseThreshold = 0.8;
    [ObservableProperty] private double _keepAfter = 0.2;
    [ObservableProperty] private double _keepBefore = 0.2;
    [ObservableProperty] private bool _protectScreen = true;
    [ObservableProperty] private bool _trimStartEnd = true;
    [ObservableProperty] private bool _removeClicks = true;
    [ObservableProperty] private bool _removeTaps = true;
    [ObservableProperty] private bool _removeSwallows = true;
    [ObservableProperty] private double _swallowThreshold = CamtasiaCleanup.Engine.Analysis.DetectionRules.SwallowDefaultPeakDb;
    [ObservableProperty] private double _edgeSwallowDrop = CamtasiaCleanup.Engine.Analysis.DetectionRules.EdgeDefaultDropDb;
    [ObservableProperty] private bool _flagChecks = true;
    [ObservableProperty] private bool _silenceGaps;

    partial void OnPauseThresholdChanged(double value) => SettingsChanged();
    partial void OnKeepAfterChanged(double value) => SettingsChanged();
    partial void OnKeepBeforeChanged(double value) => SettingsChanged();
    partial void OnProtectScreenChanged(bool value) => SettingsChanged();
    partial void OnTrimStartEndChanged(bool value) => SettingsChanged();
    partial void OnRemoveClicksChanged(bool value) => SettingsChanged();
    partial void OnRemoveTapsChanged(bool value) => SettingsChanged();
    partial void OnRemoveSwallowsChanged(bool value) => SettingsChanged();
    partial void OnSwallowThresholdChanged(double value) => SettingsChanged();
    partial void OnEdgeSwallowDropChanged(double value) => SettingsChanged();
    partial void OnFlagChecksChanged(bool value) => SettingsChanged();
    partial void OnSilenceGapsChanged(bool value) => SettingsChanged();

    private PlanSettings CurrentSettings => new()
    {
        PauseThreshold = Math.Round(PauseThreshold, 2), KeepAfter = Math.Round(KeepAfter, 2), KeepBefore = Math.Round(KeepBefore, 2),
        ProtectScreenChanges = ProtectScreen, TrimStartEnd = TrimStartEnd, RemoveClicks = RemoveClicks, RemoveTaps = RemoveTaps, RemoveSwallows = RemoveSwallows, SwallowThresholdDb = Math.Round(SwallowThreshold), EdgeSwallowDropDb = Math.Round(EdgeSwallowDrop), FlagChecks = FlagChecks, SilenceGaps = SilenceGaps,
    };

    private void ApplySettings(PlanSettings s)
    {
        _applyingSettings = true;
        PauseThreshold = s.PauseThreshold; KeepAfter = s.KeepAfter; KeepBefore = s.KeepBefore;
        ProtectScreen = s.ProtectScreenChanges; TrimStartEnd = s.TrimStartEnd; RemoveClicks = s.RemoveClicks; RemoveTaps = s.RemoveTaps; RemoveSwallows = s.RemoveSwallows; SwallowThreshold = s.SwallowThresholdDb; EdgeSwallowDrop = s.EdgeSwallowDropDb; FlagChecks = s.FlagChecks; SilenceGaps = s.SilenceGaps;
        _applyingSettings = false;
    }

    private void SettingsChanged()
    {
        if (_applyingSettings) return;
        _user.Plan = CurrentSettings;
        _user.Save();
        Replan();
    }

    [RelayCommand]
    private void ResetSettings()
    {
        ApplySettings(PlanSettings.Default);
        SettingsChanged();
    }

    // ---- analysis -----------------------------------------------------------------------------------------------

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(ExportCommand), nameof(OpenProjectCommand))] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _isAnalysed;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ExportCommand))] private bool _hasPlan;

    private bool CanAnalyze() => HasProject && RecordingFound && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        if (_session is null) return;
        StopPlayback();
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            StatusText = "Starting…"; ProgressValue = 0;
            await _session.AnalyzeAsync(new Progress<Progress>(p => { StatusText = p.Stage; ProgressValue = p.Fraction * 100; }), useCache: true, _cts.Token);
            IsAnalysed = true;
            StatusText = ActiveWork!.Analysis!.FromCache ? "Loaded the saved analysis" : "Analysis complete";
            ProgressValue = 100;
            Replan();
            _ = LoadAudioInBackgroundAsync();
        }
        catch (OperationCanceledException) { StatusText = "Cancelled"; ProgressValue = 0; }
        catch (Exception ex) { StatusText = "Analysis failed"; ProgressValue = 0; Fail("Could not analyse this project", ex); }
        finally { IsBusy = false; _cts?.Dispose(); _cts = null; }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    private async Task LoadAudioInBackgroundAsync()
    {
        if (_session is null) return;
        try
        {
            if (_session.Clips.Any(c => c.Heard is null)) StatusText = "Decoding audio for playback…";
            await _session.EnsureAudioAsync();
            StatusText = IsAnalysed ? "Ready" : StatusText;
            if (IsCleanedMode) _ = RebuildCleanedAsync();
        }
        catch (Exception ex) { Fail("Could not read the recording's audio", ex); }
    }

    // ---- opening ------------------------------------------------------------------------------------------------

    private bool CanOpen() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenProject()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open a Camtasia project", Filter = "Camtasia projects (*.tscproj)|*.tscproj|All files (*.*)|*.*",
            InitialDirectory = _user.LastFolder is { } f && Directory.Exists(f) ? f : null,
        };
        if (dlg.ShowDialog() == true) OpenProjectPath(dlg.FileName);
    }

    public void OpenProjectPath(string path)
    {
        var owner = Application.Current?.MainWindow;
        if (IsBusy)
        {
            MessageDialog.Notice(owner, "Please wait", "Wait for the analysis or export to finish before opening another project.");
            return;
        }
        // Starting on another project throws away the ticks and unticks made on this one, unless they were exported.
        if (_session is not null && !_ticksExported && _overrides.Any(o => o.HasChanges) &&
            !MessageDialog.Confirm(owner, "Open another project?",
                $"You have changed which edits are ticked in {ProjectName}. Opening {Path.GetFileName(path)} will discard those changes.",
                "Open and discard", "Keep working"))
            return;
        try
        {
            StopPlayback();
            var session = CleanupSession.Open(path);
            _session = session; _projectPlan = null; _activeClip = 0; _cleaned = null; _cleanedPeaks = null;
            _overrides = session.Clips.Select(_ => new PlanOverrides()).ToList(); _ticksExported = false;
            IsAnalysed = false; HasPlan = false; Rows.Clear(); SummaryTitle = ""; SummaryDetail = ""; ActiveCount = ""; ClipNote = "";
            ClipTabs.Clear();
            if (session.Clips.Count > 1)
                foreach (var w in session.Clips) ClipTabs.Add(new ClipTab(w.Index, ClipLabel(w.Clip), SelectClip) { IsActive = w.Index == 0 });
            OnPropertyChanged(nameof(HasMultipleClips));
            ProjectName = Path.GetFileName(path);
            ProjectMeta = BuildMeta(session);
            RecordingFound = session.RecordingFound;
            _projectWarning = string.Join("  ", session.Notes.Concat(session.Clips.SelectMany(c => c.Clip.Warnings)).Concat(session.Overlays.SelectMany(o => o.Warnings)).Distinct());
            if (session.Overlays.Count > 0)
                _projectWarning = (_projectWarning + "  " + $"{Plural(session.Overlays.Count, "clip")} on other tracks (or without sound) will be moved and cut with the first track, not cleaned.").Trim();
            WarningText = _projectWarning;
            StatusText = RecordingFound ? "Press Analyse to begin" : "The recording could not be found";
            ProgressValue = 0;
            TimelinePeaks = null; TimelineDuration = session.Clip.DurationSeconds; TimelineOverlays = null; TimelineMotion = null;
            TimelineMessage = "Press Analyse to draw the waveform";
            Playhead = 0;
            _user.LastFolder = Path.GetDirectoryName(path); _user.Save();
            OnPropertyChanged(nameof(HasProject)); OnPropertyChanged(nameof(ShowRecordingBanner));
            AnalyzeCommand.NotifyCanExecuteChanged();
            ExportDone = false;
        }
        catch (Exception ex) when (ex is UnsupportedProjectException or ProjectFormatException)
        {
            Fail("This project can't be cleaned", ex);
        }
        catch (Exception ex) { Fail("Could not open the project", ex); }
    }

    private static string BuildMeta(CleanupSession session)
    {
        string length = CutListCsv.Mmss(session.Clips.Sum(c => c.Clip.DurationSeconds));
        if (session.Clips.Count > 1) length += $"  ·  {session.Clips.Count} clips";
        if (session.RecordingPath is not { } rec) return $"{length}  ·  no recording path in the project";
        string where = Path.GetDirectoryName(rec) ?? "";
        return $"{length}  ·  {Path.GetFileName(rec)}  ·  {where}" + (session.RecordingFound ? "" : "  (not found)");
    }

    partial void OnRecordingFoundChanged(bool value) => OnPropertyChanged(nameof(ShowRecordingBanner));

    [RelayCommand]
    private void LocateRecording()
    {
        if (_session is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Locate the recording", Filter = "Recordings (*.trec;*.mp4;*.mov;*.avi)|*.trec;*.mp4;*.mov;*.avi|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            _session.LocateRecording(dlg.FileName);
            ProjectMeta = BuildMeta(_session);
            RecordingFound = true;
            IsAnalysed = false; HasPlan = false;
            StatusText = "Press Analyse to begin";
            AnalyzeCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex) { Fail("That file can't be used", ex); }
    }

    // ---- planning and display -----------------------------------------------------------------------------------

    [ObservableProperty] private string _summaryTitle = "";
    [ObservableProperty] private string _summaryDetail = "";
    [ObservableProperty] private string _activeCount = "";
    [ObservableProperty] private RowFilter _filter = RowFilter.All;

    partial void OnFilterChanged(RowFilter value) => RebuildRows();

    private void Replan()
    {
        if (ActiveWork?.Analysis is null) return;
        try
        {
            _projectPlan = _session.PlanProject(CurrentSettings, _overrides);
        }
        catch (NoSpeechException ex)
        {
            Fail("No speech found", ex);
            return;
        }
        HasPlan = true;
        _cleaned = null; _cleanedPeaks = null;
        _cleanedVersion++;

        var p = _projectPlan;
        var here = ActivePlan!;
        SummaryTitle = $"{FormatSeconds(p.OriginalSeconds)} → {FormatSeconds(p.CleanedSeconds)}";
        SummaryDetail = $"{Plural(p.PausesShortened, "pause")} shortened  ·  {Plural(p.ClicksRemoved, "click")} removed  ·  {p.ChecksToReview} to check";
        ActiveCount = $"{here.Actions.Count(a => a.Included)} of {here.Actions.Count} active";
        ClipNote = here.Unchanged ? "No speech was found in this clip, so it is left as it is." : "";
        RebuildRows();
        UpdateTimeline();
        if (IsCleanedMode) _ = RebuildCleanedAsync();
    }

    private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    public static string FormatSeconds(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Round(s));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private void RebuildRows()
    {
        if (ActivePlan is null) return;
        bool Show(EditAction a) => Filter switch
        {
            RowFilter.Cuts => a.Kind is ActionKind.Cut or ActionKind.Trim,
            RowFilter.Clicks => a.Kind == ActionKind.Click,
            RowFilter.Checks => a.Kind == ActionKind.Check,
            _ => true,
        };
        var wanted = ActivePlan.Actions.Where(Show).ToList();

        // Same rows as before? Update them in place so the list does not jump while a box is being ticked.
        if (wanted.Count == Rows.Count && wanted.Select(a => a.Key).SequenceEqual(Rows.Select(r => r.Key)))
        {
            for (int i = 0; i < wanted.Count; i++) Rows[i].Update(wanted[i]);
            return;
        }
        string? selected = SelectedRow?.Key;
        Rows.Clear();
        foreach (var a in wanted) Rows.Add(new ActionRow(a, OnRowToggled));
        _auditionSuppressed = true;
        SelectedRow = Rows.FirstOrDefault(r => r.Key == selected);
        _auditionSuppressed = false;
    }

    private void OnRowToggled(ActionRow row)
    {
        _overrides[_activeClip].Set(row.Key, row.Included);
        _ticksExported = false;
        Replan();
    }

    // ---- clips --------------------------------------------------------------------------------------------------

    public ObservableCollection<ClipTab> ClipTabs { get; } = [];
    public bool HasMultipleClips => ClipTabs.Count > 1;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasClipNote))] private string _clipNote = "";
    public bool HasClipNote => ClipNote.Length > 0;

    private static string ClipLabel(ClipModel c)
    {
        double start = (double)c.TimelineStart / c.EditRate;
        return $"Clip {c.Index + 1}  ·  {CutListCsv.Mmss(start)}";
    }

    private void SelectClip(ClipTab tab)
    {
        if (tab.Index == _activeClip || _session is null || tab.Index >= _session.Clips.Count) return;
        StopPlayback();
        _activeClip = tab.Index;
        _cleaned = null; _cleanedPeaks = null; _cleanedVersion++;
        Playhead = 0;
        _auditionSuppressed = true;
        SelectedRow = null;
        _auditionSuppressed = false;
        if (ActivePlan is null)
        {
            TimelineDuration = ActiveWork!.Clip.DurationSeconds;
            return;
        }
        ClipNote = ActivePlan.Unchanged ? "No speech was found in this clip, so it is left as it is." : "";
        ActiveCount = $"{ActivePlan.Actions.Count(a => a.Included)} of {ActivePlan.Actions.Count} active";
        RebuildRows();
        UpdateTimeline();
        if (IsCleanedMode) _ = RebuildCleanedAsync();
        RevealRequested?.Invoke(this, 0);
    }

    // ---- timeline -----------------------------------------------------------------------------------------------

    [ObservableProperty] private WaveformPeaks? _timelinePeaks;
    [ObservableProperty] private double _timelineDuration;
    [ObservableProperty] private IReadOnlyList<TimelineOverlay>? _timelineOverlays;
    /// <summary>The stretch to box on the waveform: the row picked in the Actions list, on the timeline being shown.</summary>
    [ObservableProperty] private TimelineSpan? _timelineSelection;
    [ObservableProperty] private float[]? _timelineMotion;
    [ObservableProperty] private string _timelineMessage = "";
    [ObservableProperty] private double _playhead;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCleanedMode)), NotifyPropertyChangedFor(nameof(PlayheadText))] private ViewMode _viewMode = ViewMode.Original;
    public bool IsCleanedMode => ViewMode == ViewMode.Cleaned;

    partial void OnViewModeChanged(ViewMode value)
    {
        bool cleaned = value == ViewMode.Cleaned;
        if (ActivePlan is null) return;
        StopPlayback();
        // Keep the playhead on the same moment of the recording.
        Playhead = cleaned ? ActivePlan.TimeMap.OriginalToCleaned(Playhead) : ActivePlan.TimeMap.CleanedToOriginal(Playhead);
        UpdateTimeline();
        if (cleaned) _ = RebuildCleanedAsync();
        RevealRequested?.Invoke(this, Playhead);
    }

    private double ToMode(double originalSeconds) => IsCleanedMode && ActivePlan is not null ? ActivePlan.TimeMap.OriginalToCleaned(originalSeconds) : originalSeconds;

    private void UpdateTimeline()
    {
        if (ActivePlan is null || ActiveWork?.Analysis is null) return;
        var a = ActiveWork!.Analysis!;
        TimelineDuration = IsCleanedMode ? ActivePlan.CleanedSeconds : ActivePlan.OriginalSeconds;
        TimelinePeaks = IsCleanedMode ? _cleanedPeaks : a.Peaks;
        TimelineMessage = IsCleanedMode && _cleanedPeaks is null
            ? (ActiveWork!.Heard is null ? "Decoding audio…" : "Building the cleaned waveform…") : "";

        var overlays = new List<TimelineOverlay>();
        foreach (var act in ActivePlan.Actions)
        {
            var kind = act.Kind switch { ActionKind.Click => OverlayKind.Click, ActionKind.Check => OverlayKind.Check, _ => OverlayKind.Cut };
            if (kind == OverlayKind.Cut)
            {
                if (!act.Included || IsCleanedMode) continue;               // cuts have no width once removed
                overlays.Add(new(act.Start, act.End, kind));
            }
            else if (kind == OverlayKind.Check)
                overlays.Add(new(ToMode(act.Start), ToMode(act.End), kind));
            else if (act.Included)
                overlays.Add(new(ToMode(act.Start), Math.Max(ToMode(act.End), ToMode(act.Start)), kind));
        }
        foreach (var (s, e) in ScreenChangeSpans()) overlays.Add(new(ToMode(s), ToMode(e), OverlayKind.ScreenChange));
        TimelineOverlays = overlays;
        UpdateSelectionBox();
        TimelineMotion = BuildMotionStrip();
        Playhead = Math.Clamp(Playhead, 0, TimelineDuration);
    }

    /// <summary>Stretches of on-screen movement that fall inside a pause long enough to be cut: the parts that get protected.</summary>
    private IEnumerable<(double Start, double End)> ScreenChangeSpans()
    {
        if (ActivePlan is null || ActiveWork?.Analysis is not { } a || !ActivePlan.Settings.ProtectScreenChanges) yield break;
        var speech = a.Audio.Speech;
        for (int k = 0; k + 1 < speech.Count; k++)
        {
            double e = speech[k].End, s = speech[k + 1].Start;
            if (s - e <= ActivePlan.Settings.PauseThreshold) continue;
            double? runStart = null;
            for (double t = e; t < s; t += TimelineControl.MotionStepSeconds)
            {
                bool moving = _session!.MotionPercentAt(ActiveWork!, t) is > DetectionRules.MotionPercent;
                if (moving && runStart is null) runStart = t;
                else if (!moving && runStart is not null) { yield return (runStart.Value, t); runStart = null; }
            }
            if (runStart is not null) yield return (runStart.Value, s);
        }
    }

    private float[]? BuildMotionStrip()
    {
        if (ActivePlan is null || ActiveWork is null || _session is null) return null;
        int n = (int)Math.Ceiling(TimelineDuration / TimelineControl.MotionStepSeconds);
        var values = new double[n];
        for (int i = 0; i < n; i++)
        {
            double t = i * TimelineControl.MotionStepSeconds;
            double orig = IsCleanedMode ? ActivePlan.TimeMap.CleanedToOriginal(t) : t;
            if (_session.MotionPercentAt(ActiveWork, orig) is { } percent) values[i] = percent;
        }
        if (values.All(v => v == 0)) return null;
        // A median over 3 steps drops single-frame flicker (cursor blink, clock) so only real movement shows.
        return SlidingMedian.Filter(values, 3).Select(v => (float)v).ToArray();
    }

    private async Task RebuildCleanedAsync()
    {
        if (ActivePlan is null || ActiveWork?.Heard is not { } heard) return;
        int version = ++_cleanedVersion;
        var plan = ActivePlan;
        var buffer = await Task.Run(() => CleanedAudio.BuildMix(heard, plan));
        var peaks = await Task.Run(() => WaveformPeaks.Build(buffer));
        if (version != _cleanedVersion) return;                          // the plan changed while we were building
        _cleaned = buffer; _cleanedPeaks = peaks;
        if (IsCleanedMode) UpdateTimeline();
    }

    // ---- playback -----------------------------------------------------------------------------------------------

    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private ActionRow? _selectedRow;
    private bool _auditionSuppressed;

    public string PlayheadText => $"{(IsCleanedMode ? "Cleaned" : "Original")}  ·  {CutListCsv.Mmss(Playhead)} / {CutListCsv.Mmss(TimelineDuration)}";
    partial void OnPlayheadChanged(double value) => OnPropertyChanged(nameof(PlayheadText));
    partial void OnTimelineDurationChanged(double value) => OnPropertyChanged(nameof(PlayheadText));

    /// <summary>The user clicked or dragged the timeline. If audio is playing it carries on from the new spot.</summary>
    public void Seek(double seconds)
    {
        Playhead = seconds;
        if (IsPlaying) PlayRange(seconds, null);
    }

    private AudioBuffer? CurrentAudio => IsCleanedMode ? _cleaned : ActiveWork?.Heard?.Audio;

    private void StopPlayback()
    {
        _player.Stop();
        _timer.Stop();
        IsPlaying = false;
    }

    [RelayCommand]
    public void TogglePlay()
    {
        if (IsPlaying) { Playhead = _player.PositionSeconds; StopPlayback(); return; }
        PlayRange(Playhead >= TimelineDuration - 0.05 ? 0 : Playhead, null);
    }

    private void PlayRange(double start, double? end)
    {
        var audio = CurrentAudio;
        if (audio is null)
        {
            StatusText = IsCleanedMode ? "The cleaned audio is still being built…" : "The audio is still loading…";
            return;
        }
        Playhead = start;
        _player.Play(audio, start, end);
        IsPlaying = true;
        _timer.Start();
    }

    /// <summary>Boxes the selected row on the waveform (in the Original or Cleaned view, whichever is showing), or clears the box.</summary>
    private void UpdateSelectionBox()
    {
        if (SelectedRow is not { } row || ActivePlan is null) { TimelineSelection = null; return; }
        double a = ToMode(row.Start), b = ToMode(row.End);
        TimelineSelection = new TimelineSpan(Math.Min(a, b), Math.Max(a, b));
    }

    partial void OnSelectedRowChanged(ActionRow? value)
    {
        UpdateSelectionBox();                                     // even when the row is only being restored after a re-plan, not played
        if (value is null || _auditionSuppressed || ActivePlan is null) return;
        // Show the item and play from one second before it to one second after.
        double a = ToMode(value.Start), b = ToMode(value.End);
        double from = Math.Max(0, a - 1), to = Math.Min(TimelineDuration, Math.Max(a, b) + 1);
        RevealRequested?.Invoke(this, (a + b) / 2);
        PlayRange(from, to);
    }

    // ---- export -------------------------------------------------------------------------------------------------

    [ObservableProperty] private bool _exportCutList;
    [ObservableProperty] private bool _exportPreview;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ExportCommand))] private bool _isExporting;
    [ObservableProperty] private bool _exportDone;
    [ObservableProperty] private bool _hasPreview;
    private ExportResult? _lastExport;

    partial void OnExportCutListChanged(bool value) { _user.ExportCutList = value; _user.Save(); }
    partial void OnExportPreviewChanged(bool value) { _user.ExportPreview = value; _user.Save(); }

    private bool CanExport() => HasPlan && !IsBusy && !IsExporting;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (_session is null || _projectPlan is null) return;
        StopPlayback();
        IsExporting = true; IsBusy = true; ExportDone = false;
        _cts = new CancellationTokenSource();
        try
        {
            var result = await _session.ExportAsync(_projectPlan, new ExportOptions(ExportCutList, ExportPreview),
                new Progress<Progress>(p => { StatusText = p.Stage; ProgressValue = p.Fraction * 100; }), _cts.Token);
            _lastExport = result;
            HasPreview = result.PreviewPath is not null;
            ExportDone = true; _ticksExported = true;
            StatusText = $"Exported {FormatSeconds(result.OriginalSeconds)} → {FormatSeconds(result.CleanedSeconds)}";
            WarningText = result.PreviewNote is null ? _projectWarning : (_projectWarning + "  " + result.PreviewNote).Trim();
            ProgressValue = 100;
        }
        catch (OperationCanceledException) { StatusText = "Export cancelled"; ProgressValue = 0; }
        catch (Exception ex) { StatusText = "Export failed"; ProgressValue = 0; Fail("The export did not finish", ex); }
        finally { IsExporting = false; IsBusy = false; _cts?.Dispose(); _cts = null; }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (_lastExport is null) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastExport.ProjectPath}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private void PlayPreview()
    {
        if (_lastExport?.PreviewPath is { } p) Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
    }

    // ---- errors -------------------------------------------------------------------------------------------------

    private void Fail(string title, Exception ex) => ErrorDialog.Show(Application.Current?.MainWindow, title, ex);

    public void Dispose()
    {
        _cts?.Cancel();
        _player.Dispose();
        _timer.Stop();
    }
}
