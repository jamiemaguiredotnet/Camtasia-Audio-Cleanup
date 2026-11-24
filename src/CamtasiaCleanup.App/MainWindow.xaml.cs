using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CamtasiaCleanup.App.ViewModels;

namespace CamtasiaCleanup.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private bool _syncingScroll;

    public MainWindow()
    {
        InitializeComponent();
        // 1400x900 by default, but never taller or wider than the screen's usable area.
        var work = SystemParameters.WorkArea;
        Width = Math.Min(Width, work.Width);
        Height = Math.Min(Height, work.Height);
        DataContext = _vm;
        _vm.RevealRequested += (_, t) => Timeline.Reveal(t, center: true);
        _vm.PropertyChanged += OnViewModelChanged;
        Closed += (_, _) => _vm.Dispose();
        Loaded += (_, _) => FitInsideWorkArea();

        // "Open with" / command line: a .tscproj path as the first argument.
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && File.Exists(args[1]) && args[1].EndsWith(".tscproj", StringComparison.OrdinalIgnoreCase))
            Loaded += (_, _) => _vm.OpenProjectPath(args[1]);
    }

    /// <summary>Windows may place a 1400x900 window so its bottom sits under the taskbar; pull it back up (and shrink if needed).</summary>
    private void FitInsideWorkArea()
    {
        var work = SystemParameters.WorkArea;
        if (Top + Height > work.Bottom) Top = Math.Max(work.Top, work.Bottom - Height);
        if (Top + Height > work.Bottom) Height = Math.Max(MinHeight, work.Bottom - Top);
        if (Left + Width > work.Right) Left = Math.Max(work.Left, work.Right - Width);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Follow the playhead while audio plays.
        if (e.PropertyName == nameof(MainViewModel.Playhead) && _vm.IsPlaying) Timeline.Reveal(_vm.Playhead);
    }

    // ---- drag and drop anywhere on the window -------------------------------------------------------------------

    private static string? DroppedProject(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.FirstOrDefault(f => f.EndsWith(".tscproj", StringComparison.OrdinalIgnoreCase))
            : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedProject(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DroppedProject(e) is { } path) _vm.OpenProjectPath(path);
        e.Handled = true;
    }

    // ---- keyboard -------------------------------------------------------------------------------------------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Keyboard.FocusedElement is TextBox) return;
        _vm.TogglePlay();
        e.Handled = true;
    }

    // ---- timeline <-> scroll bar ----------------------------------------------------------------------------------

    private void OnPlayheadMoved(object? sender, double seconds) => _vm.Seek(seconds);

    private void OnViewChanged(object? sender, EventArgs e)
    {
        _syncingScroll = true;
        double max = Math.Max(0, Timeline.Duration - Timeline.ViewSeconds);
        HScroll.Maximum = max;
        HScroll.ViewportSize = Timeline.ViewSeconds;
        HScroll.LargeChange = Timeline.ViewSeconds * 0.9;
        HScroll.SmallChange = Timeline.ViewSeconds * 0.1;
        HScroll.Value = Math.Min(Timeline.ViewStart, max);
        // Only offer the scroll bar once zoomed in (Hidden keeps its space, so nothing below it jumps).
        HScroll.Visibility = max > 0.001 ? Visibility.Visible : Visibility.Hidden;
        _syncingScroll = false;
    }

    private void OnScrollChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_syncingScroll) Timeline.SetView(e.NewValue, Timeline.ViewSeconds);
    }

    private void OnFit(object sender, RoutedEventArgs e) => Timeline.FitAll();
}
