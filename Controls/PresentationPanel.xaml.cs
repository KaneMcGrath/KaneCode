using KaneCode.Services;
using KaneCode.Services.Ai;
using Microsoft.Win32;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KaneCode.Controls;

/// <summary>Independent presentation player; all rendering and player state belongs to the UI dispatcher.</summary>
public partial class PresentationPanel : UserControl, IDisposable
{
    private PresentationService? _service;
    private PresentationSnapshot _snapshot = new(Guid.Empty, null, "midnight", [], -1);
    private PresentationSceneRenderer? _renderer;
    private bool _updating;
    private bool _running;
    private bool _autoAdvance;
    private bool _hooked;
    private bool _disposed;
    private double _seconds;
    private long _lastTicks;
    private int _hovered = -1;

    internal event EventHandler<PresentationBlock>? OpenSourceRequested;

    public PresentationPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => UpdateFrameHook();
    }

    internal void Bind(PresentationService service)
    {
        if (_service is not null) _service.SlideChanged -= OnSlideChanged;
        _service = service;
        _service.SlideChanged += OnSlideChanged;
        UpdateDeck();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        if (SkiaBackend.EnsureLoaded()) _renderer ??= new PresentationSceneRenderer();
        BackendError.Visibility = _renderer is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateDeck();
        UpdateFrameHook();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnhookFrames();
        _renderer?.Dispose();
        _renderer = null;
    }

    private void OnSlideChanged(object? sender, EventArgs e)
    {
        if (_disposed || Dispatcher.HasShutdownStarted) return;
        // Never synchronously invoke the UI from an agent thread: tools may be awaited by the UI.
        if (Dispatcher.CheckAccess()) UpdateDeck();
        else Dispatcher.BeginInvoke(new Action(UpdateDeck));
    }

    private void UpdateDeck()
    {
        if (_disposed || _service is null) return;
        PresentationSnapshot next = _service.Snapshot;
        bool changed = next.SessionId != _snapshot.SessionId || !ReferenceEquals(next.CurrentSlide, _snapshot.CurrentSlide);
        bool newSession = next.SessionId != _snapshot.SessionId;
        _snapshot = next;
        if (changed)
        {
            _seconds = 0;
            _hovered = -1;
            _lastTicks = Stopwatch.GetTimestamp();
            if (newSession) _autoAdvance = false;
            _running = next.CurrentSlide is not null;
            _renderer?.ResetAssets();
            BuildDetails();
        }
        _updating = true;
        DeckTitle.Text = next.Title ?? "Presentation";
        SlidePicker.ItemsSource = next.Slides;
        SlidePicker.SelectedIndex = next.CurrentIndex;
        Timeline.Maximum = next.CurrentSlide?.Duration ?? 10;
        Timeline.IsEnabled = next.CurrentSlide is not null;
        BackButton.IsEnabled = next.CurrentIndex > 0;
        NextButton.IsEnabled = next.CurrentIndex >= 0 && next.CurrentIndex < next.Slides.Count - 1;
        PlayButton.IsEnabled = next.CurrentSlide is not null;
        _updating = false;
        StatusText.Text = next.CurrentSlide is null ? "Slides appear as the agent adds them. View > Presentation reopens this panel."
            : $"Slide {next.CurrentIndex + 1} of {next.Slides.Count} · Click cards for details · Left/Right: navigate · Space: play/pause";
        UpdateTransport();
        Surface.InvalidateVisual();
        UpdateFrameHook();
    }

    private void UpdateFrameHook()
    {
        bool needed = !_disposed && IsLoaded && IsVisible && _running && _snapshot.CurrentSlide is not null;
        if (!needed) { UnhookFrames(); return; }
        if (_hooked) return;
        _lastTicks = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnFrame;
        _hooked = true;
    }

    private void UnhookFrames()
    {
        if (!_hooked) return;
        CompositionTarget.Rendering -= OnFrame;
        _hooked = false;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        long ticks = Stopwatch.GetTimestamp();
        double delta = Math.Clamp((double)(ticks - _lastTicks) / Stopwatch.Frequency, 0, 0.1);
        _lastTicks = ticks;
        AdvancePlayback(delta);
    }

    internal void AdvancePlayback(double deltaSeconds)
    {
        PresentationSlide? slide = _snapshot.CurrentSlide;
        if (!_running || slide is null) return;
        _seconds = Math.Min(slide.Duration, _seconds + Math.Max(0, deltaSeconds));
        if (_autoAdvance && _seconds >= slide.Duration)
        {
            if (_service?.MoveNext() == true) return;
            _autoAdvance = false;
            _running = false;
        }
        else if (!_autoAdvance && _seconds >= EntranceEnd(slide)) _running = false;
        UpdateTransport();
        Surface.InvalidateVisual();
        UpdateFrameHook();
    }

    private double EntranceEnd(PresentationSlide slide) => ReducedMotion.IsChecked == true ? 0
        : Math.Max(0.8, slide.Blocks.Select(block => block.Delay + 1.2).DefaultIfEmpty(0).Max());

    private void UpdateTransport()
    {
        _updating = true;
        Timeline.Value = _seconds;
        TimeText.Text = $"{_seconds:0.0} / {Timeline.Maximum:0.#}s";
        PlayButton.Content = _autoAdvance ? "Pause" : "Play";
        _updating = false;
    }

    private void Surface_PaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        _renderer?.Draw(e.Surface.Canvas, e.Info, _snapshot, _seconds, ReducedMotion.IsChecked == true, _hovered);
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlayback();

    private void TogglePlayback()
    {
        if (_snapshot.CurrentSlide is null) return;
        _autoAdvance = !_autoAdvance;
        _running = _autoAdvance;
        if (_autoAdvance && _seconds >= _snapshot.CurrentSlide.Duration) _seconds = 0;
        UpdateTransport();
        UpdateFrameHook();
    }

    private void Pause()
    {
        _autoAdvance = false;
        _running = false;
        UpdateTransport();
        UpdateFrameHook();
    }

    private void Back_Click(object sender, RoutedEventArgs e) { Pause(); _service?.MoveBack(); }
    private void Next_Click(object sender, RoutedEventArgs e) { Pause(); _service?.MoveNext(); }
    private void Replay_Click(object sender, RoutedEventArgs e)
    {
        _seconds = 0;
        _running = _snapshot.CurrentSlide is not null;
        UpdateTransport();
        Surface.InvalidateVisual();
        UpdateFrameHook();
    }

    private void Timeline_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || Surface is null) return;
        Pause();
        _seconds = e.NewValue;
        UpdateTransport();
        Surface.InvalidateVisual();
    }

    private void SlidePicker_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || SlidePicker.SelectedIndex < 0) return;
        Pause();
        _service?.GoToSlide(SlidePicker.SelectedIndex);
    }

    private void ReducedMotion_Changed(object sender, RoutedEventArgs e)
    {
        Surface?.InvalidateVisual();
    }

    private int HitTest(MouseEventArgs e)
    {
        if (_snapshot.CurrentSlide is null) return -1;
        Point point = e.GetPosition(Surface);
        SKPoint stage = PresentationSceneRenderer.ToStage((float)point.X, (float)point.Y, (float)Surface.ActualWidth, (float)Surface.ActualHeight);
        return PresentationSceneRenderer.HitTest(_snapshot.CurrentSlide, stage, _seconds, ReducedMotion.IsChecked == true);
    }

    private void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        int hovered = HitTest(e);
        if (_hovered == hovered) return;
        _hovered = hovered;
        Surface.Cursor = hovered >= 0 ? Cursors.Hand : Cursors.Arrow;
        Surface.InvalidateVisual();
    }

    private void Surface_MouseLeave(object sender, MouseEventArgs e)
    {
        _hovered = -1;
        Surface.InvalidateVisual();
    }

    private void Surface_Click(object sender, MouseButtonEventArgs e)
    {
        Focus();
        int index = HitTest(e);
        if (index < 0 || _snapshot.CurrentSlide is null) return;
        Pause();
        PresentationBlock block = _snapshot.CurrentSlide.Blocks[index];
        if (block.TargetSlide is int target) JumpTo(target);
        else
        {
            BuildDetails(block);
            DetailsHost.Visibility = Visibility.Visible;
            DetailsHost.ScrollToTop();
        }
    }

    private void JumpTo(int target)
    {
        Pause();
        if (_service?.GoToSlide(target - 1) != true)
            StatusText.Text = $"Slide {target} has not been added yet. Try this branch once the agent finishes building the deck.";
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        BuildDetails();
        DetailsHost.Visibility = DetailsHost.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BuildDetails(PresentationBlock? selected = null)
    {
        DetailsContent.Children.Clear();
        PresentationSlide? slide = _snapshot.CurrentSlide;
        if (slide is null) return;
        AddReadableText(slide.Title + "\n" + slide.Text);
        IEnumerable<PresentationBlock> blocks = selected is null ? slide.Blocks : [selected];
        foreach (PresentationBlock block in blocks)
        {
            AddReadableText(block.Title + "\n" + block.Text + (block.Detail.Length > 0 ? "\n\n" + block.Detail : ""));
            if (block.FilePath is not null)
            {
                Button source = new() { Content = $"Open source · {Path.GetFileName(block.FilePath)}:{Math.Max(block.Line, block.HighlightLine)}", HorizontalAlignment = HorizontalAlignment.Left };
                source.Click += (_, _) => { Pause(); OpenSourceRequested?.Invoke(this, block); };
                DetailsContent.Children.Add(source);
            }
            if (block.TargetSlide is int target)
            {
                Button branch = new() { Content = $"Go to slide {target}", HorizontalAlignment = HorizontalAlignment.Left };
                branch.Click += (_, _) => JumpTo(target);
                DetailsContent.Children.Add(branch);
            }
        }
    }

    private void AddReadableText(string text)
    {
        TextBox content = new()
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(0, 4, 0, 10)
        };
        content.SetResourceReference(ForegroundProperty, "ErrorListForeground");
        DetailsContent.Children.Add(content);
    }

    private void Panel_KeyDown(object sender, KeyEventArgs e)
    {
        // Native controls retain their own space/arrow behavior.
        if (e.OriginalSource is TextBox or ComboBox or Slider or Button or CheckBox) return;
        if (e.Key == Key.Space) TogglePlayback();
        else if (e.Key == Key.Right) { Pause(); _service?.MoveNext(); }
        else if (e.Key == Key.Left) { Pause(); _service?.MoveBack(); }
        else return;
        e.Handled = true;
    }

    private void End_Click(object sender, RoutedEventArgs e) => _service?.Close();

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        if (_renderer is null || _snapshot.CurrentSlide is null) return;
        SaveFileDialog dialog = new() { FileName = $"slide-{_snapshot.CurrentIndex + 1}.png", Filter = "PNG image (*.png)|*.png", DefaultExt = ".png" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            byte[]? png = SkiaBackend.RenderToPng(1920, 1080, (canvas, info) =>
                _renderer.Draw(canvas, info, _snapshot, _seconds, ReducedMotion.IsChecked == true));
            if (png is null) throw new IOException("Could not render the current frame.");
            File.WriteAllBytes(dialog.FileName, png);
            StatusText.Text = $"Exported {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Export failed: {ex.Message}";
        }
    }

    public void Dispose()
    {
        _disposed = true;
        UnhookFrames();
        if (_service is not null) _service.SlideChanged -= OnSlideChanged;
        _renderer?.Dispose();
        _renderer = null;
    }
}
