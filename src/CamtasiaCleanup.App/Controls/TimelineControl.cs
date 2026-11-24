using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using CamtasiaCleanup.Engine.Audio;

namespace CamtasiaCleanup.App.Controls;

public enum OverlayKind { Cut, Click, ScreenChange, Check }

public readonly record struct TimelineOverlay(double Start, double End, OverlayKind Kind);

/// <summary>A stretch of the timeline, in seconds on whatever the timeline is showing (Original or Cleaned).</summary>
public readonly record struct TimelineSpan(double Start, double End);

/// <summary>
/// The timeline: motion strip, waveform (drawn as bars) and ruler, each on its own <see cref="DrawingVisual"/>, plus
/// overlays and the playhead. The waveform comes from precomputed min/max peaks (never raw samples); a small pyramid of
/// coarser levels keeps zoomed-out redraws cheap. Wheel zooms around the pointer, Shift+wheel scrolls, click or drag sets
/// the playhead. All colours and sizes are dependency properties that the theme (Themes/Dark.xaml) sets.
/// </summary>
public sealed class TimelineControl : FrameworkElement
{
    public const double MotionStepSeconds = 0.1;

    private readonly VisualCollection _visuals;
    private readonly DrawingVisual _motion = new(), _wave = new(), _overlays = new(), _selection = new(), _ruler = new(), _playhead = new();
    private List<WaveformPeaks> _levels = [];
    private double _peakScale = 1;
    private double _viewStart, _viewSeconds;
    private bool _dragging;

    public TimelineControl()
    {
        _visuals = new VisualCollection(this) { _motion, _wave, _overlays, _selection, _ruler, _playhead };
        ClipToBounds = true;
        Focusable = false;
        Cursor = Cursors.IBeam;
    }

    // ---- data -----------------------------------------------------------------------------------------------------

    public static readonly DependencyProperty PeaksProperty = DependencyProperty.Register(nameof(Peaks), typeof(WaveformPeaks), typeof(TimelineControl),
        new FrameworkPropertyMetadata(null, (d, e) => ((TimelineControl)d).OnPeaksChanged()));
    public static readonly DependencyProperty DurationProperty = DependencyProperty.Register(nameof(Duration), typeof(double), typeof(TimelineControl),
        new FrameworkPropertyMetadata(0.0, (d, e) => ((TimelineControl)d).OnDurationChanged()));
    public static readonly DependencyProperty OverlaysProperty = DependencyProperty.Register(nameof(Overlays), typeof(IReadOnlyList<TimelineOverlay>), typeof(TimelineControl),
        new FrameworkPropertyMetadata(null, (d, e) => ((TimelineControl)d).DrawOverlays()));
    /// <summary>The item picked in the Actions list: drawn as a box around that stretch of the waveform.</summary>
    public static readonly DependencyProperty SelectionProperty = DependencyProperty.Register(nameof(Selection), typeof(TimelineSpan?), typeof(TimelineControl),
        new FrameworkPropertyMetadata(null, (d, e) => ((TimelineControl)d).DrawSelection()));
    public static readonly DependencyProperty MotionStripProperty = DependencyProperty.Register(nameof(MotionStrip), typeof(float[]), typeof(TimelineControl),
        new FrameworkPropertyMetadata(null, (d, e) => ((TimelineControl)d).DrawMotion()));
    public static readonly DependencyProperty PlayheadProperty = DependencyProperty.Register(nameof(Playhead), typeof(double), typeof(TimelineControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((TimelineControl)d).DrawPlayhead()));
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(nameof(Message), typeof(string), typeof(TimelineControl),
        new FrameworkPropertyMetadata("", (d, e) => ((TimelineControl)d).DrawWave()));
    /// <summary>Draws the waveform in the Cleaned colour.</summary>
    public static readonly DependencyProperty IsCleanedProperty = DependencyProperty.Register(nameof(IsCleaned), typeof(bool), typeof(TimelineControl),
        new FrameworkPropertyMetadata(false, (d, e) => ((TimelineControl)d).DrawWave()));

    public WaveformPeaks? Peaks { get => (WaveformPeaks?)GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public double Duration { get => (double)GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public IReadOnlyList<TimelineOverlay>? Overlays { get => (IReadOnlyList<TimelineOverlay>?)GetValue(OverlaysProperty); set => SetValue(OverlaysProperty, value); }
    /// <summary>Percent of the screen that changed, one value per 0.1 s of this timeline.</summary>
    public TimelineSpan? Selection { get => (TimelineSpan?)GetValue(SelectionProperty); set => SetValue(SelectionProperty, value); }
    public float[]? MotionStrip { get => (float[]?)GetValue(MotionStripProperty); set => SetValue(MotionStripProperty, value); }
    public double Playhead { get => (double)GetValue(PlayheadProperty); set => SetValue(PlayheadProperty, value); }
    public string Message { get => (string)GetValue(MessageProperty); set => SetValue(MessageProperty, value); }
    public bool IsCleaned { get => (bool)GetValue(IsCleanedProperty); set => SetValue(IsCleanedProperty, value); }

    // ---- theme-supplied brushes and sizes -----------------------------------------------------------------------------

    private static DependencyProperty Prop<T>(string name, T def, bool affectsLayout = false, Action<TimelineControl>? draw = null)
    {
        var flags = affectsLayout ? FrameworkPropertyMetadataOptions.AffectsMeasure : FrameworkPropertyMetadataOptions.None;
        return DependencyProperty.Register(name, typeof(T), typeof(TimelineControl),
            new FrameworkPropertyMetadata(def, flags, (d, e) => { var c = (TimelineControl)d; (draw ?? (x => x.RedrawAll()))(c); }));
    }

    public static readonly DependencyProperty BackgroundProperty = Prop<Brush?>(nameof(Background), null);
    public static readonly DependencyProperty WaveOriginalBrushProperty = Prop<Brush?>(nameof(WaveOriginalBrush), null);
    public static readonly DependencyProperty WaveCleanedBrushProperty = Prop<Brush?>(nameof(WaveCleanedBrush), null);
    public static readonly DependencyProperty PlayheadBrushProperty = Prop<Brush?>(nameof(PlayheadBrush), null);
    public static readonly DependencyProperty CutBrushProperty = Prop<Brush?>(nameof(CutBrush), null);
    public static readonly DependencyProperty ClickBrushProperty = Prop<Brush?>(nameof(ClickBrush), null);
    public static readonly DependencyProperty ScreenChangeBrushProperty = Prop<Brush?>(nameof(ScreenChangeBrush), null);
    public static readonly DependencyProperty SelectionBrushProperty = Prop<Brush?>(nameof(SelectionBrush), null, draw: c => c.DrawSelection());
    public static readonly DependencyProperty CheckBrushProperty = Prop<Brush?>(nameof(CheckBrush), null);
    public static readonly DependencyProperty RulerBrushProperty = Prop<Brush?>(nameof(RulerBrush), null);
    public static readonly DependencyProperty GuideBrushProperty = Prop<Brush?>(nameof(GuideBrush), null);
    public static readonly DependencyProperty MotionTrackBrushProperty = Prop<Brush?>(nameof(MotionTrackBrush), null);
    public static readonly DependencyProperty ScreenChangeOverlayOpacityProperty = Prop(nameof(ScreenChangeOverlayOpacity), 0.28);
    public static readonly DependencyProperty CheckOverlayOpacityProperty = Prop(nameof(CheckOverlayOpacity), 0.45);
    public static readonly DependencyProperty RulerHeightProperty = Prop(nameof(RulerHeight), 20.0, affectsLayout: true);
    public static readonly DependencyProperty MotionStripHeightProperty = Prop(nameof(MotionStripHeight), 10.0, affectsLayout: true);
    public static readonly DependencyProperty WaveformHeightProperty = Prop(nameof(WaveformHeight), 220.0, affectsLayout: true);
    public static readonly DependencyProperty SectionGapProperty = Prop(nameof(SectionGap), 6.0, affectsLayout: true);
    public static readonly DependencyProperty PlayheadThicknessProperty = Prop(nameof(PlayheadThickness), 2.0);
    public static readonly DependencyProperty BarWidthProperty = Prop(nameof(BarWidth), 3.0);
    public static readonly DependencyProperty BarGapProperty = Prop(nameof(BarGap), 1.5);
    public static readonly DependencyProperty RulerFontSizeProperty = Prop(nameof(RulerFontSize), 12.0);
    public static readonly DependencyProperty MessageFontSizeProperty = Prop(nameof(MessageFontSize), 14.0);

    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? WaveOriginalBrush { get => (Brush?)GetValue(WaveOriginalBrushProperty); set => SetValue(WaveOriginalBrushProperty, value); }
    public Brush? WaveCleanedBrush { get => (Brush?)GetValue(WaveCleanedBrushProperty); set => SetValue(WaveCleanedBrushProperty, value); }
    public Brush? PlayheadBrush { get => (Brush?)GetValue(PlayheadBrushProperty); set => SetValue(PlayheadBrushProperty, value); }
    public Brush? CutBrush { get => (Brush?)GetValue(CutBrushProperty); set => SetValue(CutBrushProperty, value); }
    public Brush? ClickBrush { get => (Brush?)GetValue(ClickBrushProperty); set => SetValue(ClickBrushProperty, value); }
    public Brush? ScreenChangeBrush { get => (Brush?)GetValue(ScreenChangeBrushProperty); set => SetValue(ScreenChangeBrushProperty, value); }
    public Brush? SelectionBrush { get => (Brush?)GetValue(SelectionBrushProperty); set => SetValue(SelectionBrushProperty, value); }
    public Brush? CheckBrush { get => (Brush?)GetValue(CheckBrushProperty); set => SetValue(CheckBrushProperty, value); }
    public Brush? RulerBrush { get => (Brush?)GetValue(RulerBrushProperty); set => SetValue(RulerBrushProperty, value); }
    public Brush? GuideBrush { get => (Brush?)GetValue(GuideBrushProperty); set => SetValue(GuideBrushProperty, value); }
    public Brush? MotionTrackBrush { get => (Brush?)GetValue(MotionTrackBrushProperty); set => SetValue(MotionTrackBrushProperty, value); }
    public double ScreenChangeOverlayOpacity { get => (double)GetValue(ScreenChangeOverlayOpacityProperty); set => SetValue(ScreenChangeOverlayOpacityProperty, value); }
    public double CheckOverlayOpacity { get => (double)GetValue(CheckOverlayOpacityProperty); set => SetValue(CheckOverlayOpacityProperty, value); }
    public double RulerHeight { get => (double)GetValue(RulerHeightProperty); set => SetValue(RulerHeightProperty, value); }
    public double MotionStripHeight { get => (double)GetValue(MotionStripHeightProperty); set => SetValue(MotionStripHeightProperty, value); }
    public double WaveformHeight { get => (double)GetValue(WaveformHeightProperty); set => SetValue(WaveformHeightProperty, value); }
    public double SectionGap { get => (double)GetValue(SectionGapProperty); set => SetValue(SectionGapProperty, value); }
    public double PlayheadThickness { get => (double)GetValue(PlayheadThicknessProperty); set => SetValue(PlayheadThicknessProperty, value); }
    public double BarWidth { get => (double)GetValue(BarWidthProperty); set => SetValue(BarWidthProperty, value); }
    public double BarGap { get => (double)GetValue(BarGapProperty); set => SetValue(BarGapProperty, value); }
    public double RulerFontSize { get => (double)GetValue(RulerFontSizeProperty); set => SetValue(RulerFontSizeProperty, value); }
    public double MessageFontSize { get => (double)GetValue(MessageFontSizeProperty); set => SetValue(MessageFontSizeProperty, value); }

    public double ViewStart => _viewStart;
    public double ViewSeconds => _viewSeconds;

    public event EventHandler? ViewChanged;
    /// <summary>The user clicked or dragged to a new playhead position.</summary>
    public event EventHandler<double>? PlayheadMoved;

    // ---- view ---------------------------------------------------------------------------------------------------------

    public void SetView(double start, double seconds)
    {
        double d = Math.Max(Duration, 0.001);
        seconds = Math.Clamp(seconds, Math.Min(0.25, d), d);
        start = Math.Clamp(start, 0, Math.Max(0, d - seconds));
        if (start == _viewStart && seconds == _viewSeconds) return;
        _viewStart = start; _viewSeconds = seconds;
        RedrawAll();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FitAll() => SetView(0, Duration);

    /// <summary>Scrolls (without changing zoom) so that <paramref name="t"/> is comfortably in view.</summary>
    public void Reveal(double t, bool center = false)
    {
        if (center || t < _viewStart || t > _viewStart + _viewSeconds * 0.95)
            SetView(t - _viewSeconds * (center ? 0.5 : 0.1), _viewSeconds);
    }

    private void OnDurationChanged()
    {
        if (_viewSeconds <= 0 || _viewSeconds > Duration * 1.0001) { _viewStart = 0; _viewSeconds = Duration; }
        else _viewStart = Math.Clamp(_viewStart, 0, Math.Max(0, Duration - _viewSeconds));
        RedrawAll();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPeaksChanged()
    {
        _levels = [];
        _peakScale = 1;
        if (Peaks is { } p && p.Count > 0)
        {
            _levels.Add(p);
            for (int factor = 8; factor <= 4096 && p.Count / factor > 8; factor *= 8) _levels.Add(p.Reduce(factor));
            _levels.Reverse();                                       // coarsest first
            double max = 0.02;
            foreach (var (lo, hi) in p.Min.Zip(p.Max)) max = Math.Max(max, Math.Max(Math.Abs(lo), Math.Abs(hi)));
            _peakScale = 1.0 / max;
        }
        DrawWave();
    }

    // ---- layout: motion strip, waveform, ruler (top to bottom) ------------------------------------------------------

    private double MotionTop => 0;
    private double WaveTop => MotionStripHeight + SectionGap;
    private double WaveBottom => WaveTop + Math.Max(0, ActualHeight - WaveTop - SectionGap - RulerHeight);
    private double RulerTop => WaveBottom + SectionGap;

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = MotionStripHeight + SectionGap + WaveformHeight + SectionGap + RulerHeight;
        return new Size(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, height);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RedrawAll();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Background is { } bg) dc.DrawRectangle(bg, null, new Rect(0, 0, ActualWidth, ActualHeight));
    }

    private double X(double t) => (t - _viewStart) / Math.Max(_viewSeconds, 1e-9) * ActualWidth;
    private double TimeAt(double x) => _viewStart + x / Math.Max(ActualWidth, 1) * _viewSeconds;

    private void RedrawAll()
    {
        InvalidateVisual();
        DrawMotion(); DrawWave(); DrawOverlays(); DrawSelection(); DrawRuler(); DrawPlayhead();
    }

    private Typeface Face => new(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private void DrawRuler()
    {
        using var dc = _ruler.RenderOpen();
        if (ActualWidth < 10 || _viewSeconds <= 0 || RulerBrush is not { } brush) return;
        double[] steps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 20, 30, 60, 120, 300, 600, 1800];
        double step = steps.FirstOrDefault(s => s / _viewSeconds * ActualWidth >= 90, steps[^1]);
        for (double t = Math.Ceiling(_viewStart / step) * step; t <= _viewStart + _viewSeconds + 1e-9; t += step)
        {
            string label = step < 1 ? $"{(int)(t / 60)}:{t % 60:00.0}" : $"{(int)(t / 60)}:{(int)Math.Round(t % 60):00}";
            var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, RulerFontSize, brush, Dpi);
            double x = Math.Clamp(X(t) - text.Width / 2, 0, Math.Max(0, ActualWidth - text.Width));
            dc.DrawText(text, new Point(x, RulerTop + 2));
        }
    }

    private void DrawMotion()
    {
        using var dc = _motion.RenderOpen();
        if (ActualWidth < 2) return;
        if (MotionTrackBrush is { } track) dc.DrawRoundedRectangle(track, null, new Rect(0, MotionTop, ActualWidth, MotionStripHeight), 2, 2);
        var strip = MotionStrip;
        if (strip is null || strip.Length == 0 || _viewSeconds <= 0 || ScreenChangeBrush is not { } brush) return;
        for (int px = 0; px < (int)ActualWidth; px++)
        {
            int a = (int)Math.Floor(TimeAt(px) / MotionStepSeconds), b = Math.Max(a + 1, (int)Math.Ceiling(TimeAt(px + 1) / MotionStepSeconds));
            if (b <= 0 || a >= strip.Length) continue;
            float v = 0;
            for (int i = Math.Max(0, a); i < Math.Min(strip.Length, b); i++) v = Math.Max(v, strip[i]);
            if (v <= 0.05f) continue;
            dc.PushOpacity(0.35 + 0.65 * Math.Clamp(v / 4f, 0, 1));
            dc.DrawRectangle(brush, null, new Rect(px, MotionTop, 1, MotionStripHeight));
            dc.Pop();
        }
    }

    private void DrawWave()
    {
        using var dc = _wave.RenderOpen();
        double top = WaveTop, h = WaveBottom - WaveTop;
        if (ActualWidth < 2 || h < 4) return;
        double mid = top + h / 2;

        if (_levels.Count == 0 || _viewSeconds <= 0)
        {
            if (GuideBrush is { } guide) dc.DrawLine(new Pen(guide, 1), new Point(0, mid), new Point(ActualWidth, mid));
            if (!string.IsNullOrEmpty(Message) && RulerBrush is { } muted)
                dc.DrawText(new FormattedText(Message, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, MessageFontSize, muted, Dpi),
                    new Point(16, mid - MessageFontSize));
            return;
        }

        double spp = _viewSeconds / ActualWidth;                      // seconds per pixel
        var level = _levels.FirstOrDefault(l => l.BucketSeconds <= spp) ?? _levels[^1];
        double bs = level.BucketSeconds, pitch = BarWidth + BarGap;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (double px = 0; px < ActualWidth; px += pitch)
            {
                double t0 = TimeAt(px), t1 = TimeAt(px + BarWidth);
                int a = Math.Max((int)Math.Floor(t0 / bs), 0), b = Math.Min(Math.Max(a + 1, (int)Math.Ceiling(t1 / bs)), level.Count);
                if (b <= a) continue;
                float lo = float.MaxValue, hi = float.MinValue;
                for (int i = a; i < b; i++) { if (level.Min[i] < lo) lo = level.Min[i]; if (level.Max[i] > hi) hi = level.Max[i]; }
                double amp = Math.Clamp(Math.Max(Math.Abs(lo), Math.Abs(hi)) * _peakScale, 0, 1);
                double half = Math.Max(1, amp * h / 2);                // quiet stretches still leave a 2 px dot, so the centre line reads as dotted
                ctx.BeginFigure(new Point(px, mid - half), true, true);
                ctx.LineTo(new Point(px + BarWidth, mid - half), false, false);
                ctx.LineTo(new Point(px + BarWidth, mid + half), false, false);
                ctx.LineTo(new Point(px, mid + half), false, false);
            }
        }
        geo.Freeze();
        var brush = IsCleaned ? WaveCleanedBrush : WaveOriginalBrush;
        if (brush is not null) dc.DrawGeometry(brush, null, geo);
    }

    private void DrawOverlays()
    {
        using var dc = _overlays.RenderOpen();
        var list = Overlays;
        if (list is null || ActualWidth < 2 || _viewSeconds <= 0) return;
        double top = WaveTop, h = WaveBottom - WaveTop;
        double viewEnd = _viewStart + _viewSeconds;
        // blue underneath, then red, then the narrow bright ones on top so a click is never hidden by a cut
        foreach (var kind in new[] { OverlayKind.ScreenChange, OverlayKind.Cut, OverlayKind.Check, OverlayKind.Click })
        {
            var (brush, opacity) = kind switch
            {
                OverlayKind.Cut => (CutBrush, 1.0),
                OverlayKind.Click => (ClickBrush, 1.0),
                OverlayKind.ScreenChange => (ScreenChangeBrush, ScreenChangeOverlayOpacity),
                _ => (CheckBrush, CheckOverlayOpacity),
            };
            if (brush is null) continue;
            foreach (var o in list)
            {
                if (o.Kind != kind || o.End < _viewStart || o.Start > viewEnd) continue;
                double x0 = X(o.Start), w = Math.Max(kind is OverlayKind.Click or OverlayKind.Check ? 2 : 1, X(o.End) - x0);
                dc.PushOpacity(opacity);
                dc.DrawRectangle(brush, null, new Rect(x0, top, w, h));
                dc.Pop();
                if (kind == OverlayKind.Check) dc.DrawRectangle(brush, null, new Rect(x0, top, w, 3));
            }
        }
    }

    /// <summary>
    /// A box around the selected item, full waveform height, a little wider than the item and never narrower than
    /// <see cref="MinSelectionWidth"/> so a 2 ms click or a cut with no width (in the Cleaned view) can still be found. A faint fill
    /// makes it read at a glance; the outline is thick enough to see when zoomed far out.
    /// </summary>
    private void DrawSelection()
    {
        using var dc = _selection.RenderOpen();
        if (Selection is not { } span || SelectionBrush is not { } brush || ActualWidth < 2 || _viewSeconds <= 0) return;
        double viewEnd = _viewStart + _viewSeconds;
        if (span.End < _viewStart || span.Start > viewEnd) return;

        double top = WaveTop, h = WaveBottom - WaveTop;
        double x0 = X(span.Start) - SelectionPadding, x1 = X(span.End) + SelectionPadding;
        if (x1 - x0 < MinSelectionWidth) { double mid = (x0 + x1) / 2; x0 = mid - MinSelectionWidth / 2; x1 = mid + MinSelectionWidth / 2; }
        double t = SelectionThickness;
        var box = new Rect(x0 + t / 2, top + t / 2, Math.Max(1, x1 - x0 - t), Math.Max(1, h - t));
        dc.PushOpacity(0.14);
        dc.DrawRectangle(brush, null, box);
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(brush, t) { LineJoin = PenLineJoin.Round }, box, 2, 2);
    }

    private const double SelectionPadding = 3, MinSelectionWidth = 12, SelectionThickness = 2;

    private void DrawPlayhead()
    {
        using var dc = _playhead.RenderOpen();
        if (ActualWidth < 2 || _viewSeconds <= 0 || PlayheadBrush is not { } brush) return;
        double t = Playhead;
        if (t < _viewStart || t > _viewStart + _viewSeconds) return;
        double thickness = PlayheadThickness, x = Math.Round(X(t) - thickness / 2) + thickness / 2;
        dc.DrawRectangle(brush, null, new Rect(x - thickness / 2, 0, thickness, WaveBottom));
        dc.DrawRoundedRectangle(brush, null, new Rect(x - 4, 0, 8, 4), 1, 1);     // small cap on the motion strip
    }

    // ---- interaction ------------------------------------------------------------------------------------------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Duration <= 0) return;
        _dragging = true;
        CaptureMouse();
        MovePlayhead(e.GetPosition(this).X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) MovePlayhead(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _dragging = false;
        ReleaseMouseCapture();
    }

    private void MovePlayhead(double x)
    {
        double t = Math.Clamp(TimeAt(x), 0, Duration);
        Playhead = t;
        PlayheadMoved?.Invoke(this, t);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Duration <= 0) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            SetView(_viewStart - Math.Sign(e.Delta) * _viewSeconds * 0.15, _viewSeconds);
        }
        else
        {
            double anchorX = e.GetPosition(this).X, anchorT = TimeAt(anchorX), frac = anchorX / Math.Max(ActualWidth, 1);
            double newSeconds = Math.Clamp(_viewSeconds * (e.Delta > 0 ? 0.8 : 1.25), 0.25, Math.Max(Duration, 0.25));
            SetView(anchorT - frac * newSeconds, newSeconds);
        }
        e.Handled = true;
    }
}
