using KaneCode.Services;
using Microsoft.Win32;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KaneCode.Controls;

/// <summary>
/// Demo panel proving the SkiaSharp backend works inside AvalonDock.
/// Template for future Skia panels: declare the CPU surface (SKElement) in
/// XAML, create the GPU surface (SKGLElement) lazily in code-behind after
/// Loaded only after checking WPF acceleration and WGL interop support. Its native
/// OpenGL/Direct3D interop can terminate the process on software-only displays.
/// The same <see cref="DrawScene"/> method renders on both, and PNG export
/// reuses it through <see cref="SkiaBackend.RenderToPng"/> (CPU offscreen).
/// </summary>
public partial class SkiaDemoPanel : UserControl
{
    private const int MinShapeCount = 3;
    private const int MaxShapeCount = 60;
    private const int DefaultShapeCount = 16;

    private static readonly SKColor[] s_palette =
    [
        SKColor.Parse("#BF3000"),
        SKColor.Parse("#4EC9B0"),
        SKColor.Parse("#569CD6"),
        SKColor.Parse("#DCDCAA"),
        SKColor.Parse("#C586C0"),
        SKColor.Parse("#CE9178"),
    ];

    /// <summary>
    /// Angular velocity of the demo scene, in degrees per second. Time-based
    /// instead of a fixed step per tick so the scene keeps the same visual
    /// speed no matter which refresh rate drives the animation.
    /// </summary>
    private const float RotationSpeedDegreesPerSecond = 60f;

    /// <summary>
    /// Largest accepted gap between animation frames, in seconds. Guards
    /// against a huge jump when the app stalls or the window comes back after
    /// being hidden: without a cap a single oversized delta would spin the
    /// scene by an arbitrary amount instead of continuing smoothly.
    /// </summary>
    private const double MaxFrameDeltaSeconds = 0.1;

    /// <summary>Cadence at which the measured FPS readout is refreshed.</summary>
    private const double FpsSampleIntervalSeconds = 0.5;

    private SkiaSharp.Views.WPF.SKGLElement? _gpuSurface;
    private float _rotationDegrees;
    private bool _backendReady;
    private bool _gpuFailed;
    private bool _animating;
    private long _lastFrameTicks;
    private long _fpsWindowStartTicks;
    private int _fpsFrameCount;

    public SkiaDemoPanel()
    {
        InitializeComponent();

        Loaded += SkiaDemoPanel_Loaded;
        Unloaded += SkiaDemoPanel_Unloaded;
        IsVisibleChanged += SkiaDemoPanel_IsVisibleChanged;
        SizeChanged += SkiaDemoPanel_SizeChanged;
    }

    /// <summary>
    /// Number of shapes in the demo scene. Clamped to 3..60 so the slider
    /// and future callers cannot request degenerate or huge scenes.
    /// Setting the value redraws the surface.
    /// </summary>
    internal int ShapeCount
    {
        get => ShapeCountSlider is null ? DefaultShapeCount : (int)ShapeCountSlider.Value;
        set => SetShapeCount(value);
    }

    /// <summary>
    /// Current rotation angle in degrees. Exposed for tests.
    /// </summary>
    internal float RotationDegrees => _rotationDegrees;

    /// <summary>
    /// True when the GPU surface is the visible render path.
    /// </summary>
    internal bool IsGpuSurfaceVisible => _gpuSurface?.Visibility == Visibility.Visible;

    /// <summary>
    /// Test seam: reports whether a GPU surface instance currently exists.
    /// </summary>
    internal bool HasGpuSurface => _gpuSurface is not null;

    /// <summary>
    /// Computes the scene frame shared by on-screen and offscreen rendering:
    /// canvas size, center point, and orbit radius. Pure math, no native calls.
    /// </summary>
    internal static DemoSceneFrame ComputeSceneFrame(int canvasWidth, int canvasHeight)
    {
        int safeWidth = Math.Max(1, canvasWidth);
        int safeHeight = Math.Max(1, canvasHeight);
        float radius = Math.Min(safeWidth, safeHeight) * 0.32f;
        return new DemoSceneFrame(safeWidth, safeHeight, safeWidth / 2f, safeHeight / 2f, radius);
    }

    /// <summary>
    /// Builds the status line shown in the panel header.
    /// </summary>
    internal static string BuildStatusText(bool backendReady, string version, string backendName)
    {
        return backendReady
            ? $"SkiaSharp {version} · {backendName}"
            : "SkiaSharp native backend unavailable";
    }

    /// <summary>
    /// Text for the render-mode badge. Pure function so it can be unit-tested.
    /// </summary>
    internal static string BuildRenderModeText(bool isGpu, string? failureReason)
    {
        if (isGpu)
        {
            return "GPU raster";
        }

        return string.IsNullOrWhiteSpace(failureReason)
            ? "CPU raster"
            : $"CPU raster ({failureReason})";
    }

    /// <summary>
    /// Decides which surface should be visible. GPU wins when the user prefers
    /// it, no GPU failure was recorded, and a GPU surface instance exists
    /// (construction itself can throw on GL-less machines). CPU is the safe
    /// fallback. Pure function so it can be unit-tested.
    /// </summary>
    internal static bool ShouldShowGpuSurface(bool preferGpu, bool gpuFailed, bool gpuSurfaceExists = true)
    {
        return preferGpu && !gpuFailed && gpuSurfaceExists;
    }

    /// <summary>
    /// Advances a rotation angle by a time-based amount: degreesPerSecond over
    /// deltaSeconds, wrapped to 0..360. The delta is clamped to
    /// [0, <see cref="MaxFrameDeltaSeconds"/>] so a paused/stalled app resumes
    /// without a visible jump. Pure function so it can be unit-tested.
    /// </summary>
    internal static float AdvanceRotation(float currentDegrees, float degreesPerSecond, double deltaSeconds)
    {
        double cappedDelta = Math.Clamp(deltaSeconds, 0.0, MaxFrameDeltaSeconds);
        return (currentDegrees + (float)(degreesPerSecond * cappedDelta)) % 360f;
    }

    /// <summary>
    /// Formats the measured animation frame rate for the header readout.
    /// Empty string until the first sample completes. Pure function so it can
    /// be unit-tested.
    /// </summary>
    internal static string BuildFpsText(int framesPerSecond)
    {
        return framesPerSecond > 0 ? $"{framesPerSecond} fps" : string.Empty;
    }

    private void SkiaDemoPanel_Loaded(object sender, RoutedEventArgs e)
    {
        _backendReady = SkiaBackend.EnsureLoaded();
        if (!SkiaBackend.HasHardwareGraphics(RenderCapability.Tier))
        {
            // DXOpenDeviceNV can access-violate on a software-only display.
            // This cannot be recovered by the catch in TryCreateGpuSurface.
            PreferGpuCheckBox.IsChecked = false;
            PreferGpuCheckBox.IsEnabled = false;
            PreferGpuCheckBox.ToolTip = "GPU rendering requires hardware graphics acceleration.";
            SkiaBackend.MarkCpuFallback("hardware graphics unavailable");
        }
        else
        {
            PreferGpuCheckBox.IsEnabled = true;
            PreferGpuCheckBox.ToolTip = "Use GPU raster when available, fall back to CPU raster otherwise.";
            if (PreferGpuCheckBox.IsChecked == true)
            {
                TryCreateGpuSurface();
            }
        }
        UpdateStatusText();
        UpdateSurfaceVisibility();
        InvalidateActiveSurface();

        // The panel may have been unloaded (e.g. dock tab hidden) while the
        // Animate checkbox was still checked; Unloaded detached the render
        // hook, so re-attach it now that the panel is visible again.
        if (AnimateCheckBox?.IsChecked == true)
        {
            StartAnimation();
        }
    }

    private void SkiaDemoPanel_Unloaded(object sender, RoutedEventArgs e)
    {
        StopAnimation();
    }

    /// <summary>
    /// Keeps the render-frame loop attached only while the panel is actually
    /// on screen: animating a hidden dock tab would otherwise force WPF to
    /// produce frames at the refresh rate for nothing. Re-attaches when the
    /// panel becomes visible again if Animate is still checked.
    /// </summary>
    private void SkiaDemoPanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            if (AnimateCheckBox?.IsChecked == true)
            {
                StartAnimation();
            }
        }
        else
        {
            StopAnimation();
        }
    }

    private void SkiaDemoPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        InvalidateActiveSurface();
    }

    private void SetShapeCount(int value)
    {
        if (ShapeCountSlider is null)
        {
            return;
        }

        ShapeCountSlider.Value = Math.Clamp(value, MinShapeCount, MaxShapeCount);
    }

    private void ShapeCountSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Fires during InitializeComponent (Minimum/Value coercion) before
        // named fields are assigned, so guard against nulls.
        if (ShapeCountText is not null)
        {
            int count = (int)Math.Round(e.NewValue);
            ShapeCountText.Text = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        }

        InvalidateActiveSurface();
    }

    private void AnimateCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        bool isChecked = sender is CheckBox checkBox
            ? checkBox.IsChecked == true
            : AnimateCheckBox?.IsChecked == true;

        if (isChecked)
        {
            StartAnimation();
        }
        else
        {
            StopAnimation();
        }
    }

    /// <summary>
    /// Begins per-frame animation. The loop is driven by
    /// <see cref="CompositionTarget.Rendering"/>, which WPF raises in sync
    /// with the compositor's frame cadence — i.e. the monitor's refresh rate —
    /// rather than by a fixed-interval DispatcherTimer. Each event advances
    /// the rotation by the real elapsed time and invalidates the active
    /// surface, so one Skia frame is produced per display frame. Detaching the
    /// hook when idle keeps WPF from rendering continuously for no reason.
    /// </summary>
    private void StartAnimation()
    {
        if (_animating)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        _lastFrameTicks = now;
        _fpsWindowStartTicks = now;
        _fpsFrameCount = 0;
        _animating = true;

        CompositionTarget.Rendering += OnRenderingFrame;

        if (FpsText is not null)
        {
            FpsText.Text = string.Empty;
            FpsText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Stops per-frame animation: detaches the render hook and hides the FPS
    /// readout. Safe to call when not animating.
    /// </summary>
    private void StopAnimation()
    {
        if (!_animating)
        {
            return;
        }

        _animating = false;
        CompositionTarget.Rendering -= OnRenderingFrame;

        if (FpsText is not null)
        {
            FpsText.Text = string.Empty;
            FpsText.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Advances the scene once per compositor frame and requests a repaint.
    /// Rotation is advanced by elapsed wall-clock time (not a fixed step) so
    /// the visual speed is identical at 60, 120, 144 Hz, etc. The FPS readout
    /// is refreshed every <see cref="FpsSampleIntervalSeconds"/> so the user
    /// can confirm the animation is tracking the monitor's refresh rate.
    /// </summary>
    private void OnRenderingFrame(object? sender, EventArgs e)
    {
        if (!_animating)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double deltaSeconds = (double)(now - _lastFrameTicks) / Stopwatch.Frequency;
        _lastFrameTicks = now;

        _rotationDegrees = AdvanceRotation(_rotationDegrees, RotationSpeedDegreesPerSecond, deltaSeconds);
        InvalidateActiveSurface();

        _fpsFrameCount++;
        double sampleElapsed = (double)(now - _fpsWindowStartTicks) / Stopwatch.Frequency;
        if (sampleElapsed >= FpsSampleIntervalSeconds && _fpsFrameCount > 0 && FpsText is not null)
        {
            FpsText.Text = BuildFpsText((int)Math.Round(_fpsFrameCount / sampleElapsed));
            _fpsFrameCount = 0;
            _fpsWindowStartTicks = now;
        }
    }

    private void PreferGpuCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        bool preferGpu = PreferGpuCheckBox?.IsChecked != false;
        if (preferGpu)
        {
            // Turning GPU back on after a failure retries construction once:
            // clear the failure flag so ShouldShowGpuSurface can consider GPU
            // again, then rebuild the surface. If GL is still missing the
            // constructor throws again and FallbackToCpu re-records the flag.
            _gpuFailed = false;
            if (_gpuSurface is null)
            {
                TryCreateGpuSurface();
            }
        }

        UpdateSurfaceVisibility();
        UpdateStatusText();
        InvalidateActiveSurface();
    }

    private void RedrawButton_Click(object sender, RoutedEventArgs e)
    {
        _rotationDegrees = (_rotationDegrees + 15f) % 360f;
        InvalidateActiveSurface();
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_backendReady && !SkiaBackend.EnsureLoaded())
        {
            MessageBox.Show(Window.GetWindow(this),
                "The SkiaSharp native backend is unavailable, so PNG export is disabled.",
                "Skia Demo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveFileDialog dialog = new()
        {
            FileName = "skia-demo.png",
            Filter = "PNG image (*.png)|*.png",
            DefaultExt = ".png"
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        int count = ShapeCount;
        float rotation = _rotationDegrees;
        int width = Math.Max(1, (int)ActualWidth);
        int height = Math.Max(1, (int)ActualHeight);

        byte[]? pngBytes = SkiaBackend.RenderToPng(width, height, (canvas, info) =>
        {
            DrawScene(canvas, info, count, rotation);
        });

        if (pngBytes is null)
        {
            MessageBox.Show(Window.GetWindow(this),
                "PNG export failed.",
                "Skia Demo", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            File.WriteAllBytes(dialog.FileName, pngBytes);
            StatusText.Text = $"Exported {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(Window.GetWindow(this),
                $"Could not write the PNG file:\n{ex.Message}",
                "Skia Demo", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Lazily creates the GPU surface. SKGLElement's constructor creates a
    /// real OpenGL context and can fail inside native code on machines without
    /// WGL interop support. Check the WPF render tier and WGL capabilities first;
    /// a native access violation cannot be caught as a managed fallback.
    ///
    /// Before constructing it, OpenTK is told to use its native Windows (WGL)
    /// backend via <see cref="SkiaBackend.PreferNativeGpuBackend"/>. Without
    /// that, OpenTK 3.3.x defaults to its SDL2 factory, which cannot create a
    /// shared GL context for WPF's interop window and throws "The specified
    /// window isn't an OpenGL window" on every machine (GPU or not).
    /// Returns true when the surface was created.
    /// </summary>
    private bool TryCreateGpuSurface()
    {
        if (_gpuSurface is not null || GpuHost is null)
        {
            return _gpuSurface is not null;
        }

        if (!SkiaBackend.HasHardwareGraphics(RenderCapability.Tier))
        {
            FallbackToCpu("hardware graphics unavailable");
            return false;
        }

        try
        {
            if (!SkiaGpuSupport.IsAvailable(out string? reason))
            {
                FallbackToCpu(reason ?? "OpenGL/Direct3D interop unavailable");
                return false;
            }

            SkiaSharp.Views.WPF.SKGLElement gpuSurface = new();
            gpuSurface.PaintSurface += GpuSurface_PaintSurface;
            _gpuSurface = gpuSurface;
            GpuHost.Content = gpuSurface;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or PlatformNotSupportedException
            or System.ComponentModel.Win32Exception
            or OpenTK.Graphics.GraphicsContextException
            or DllNotFoundException
            or TypeInitializationException
            or System.Reflection.TargetInvocationException)
        {
            // SKGLElement's constructor creates a real GL context and throws
            // OpenTK.Graphics.GraphicsContextException when no working GL is
            // available. That type derives directly from Exception — NOT from
            // InvalidOperationException as earlier comments assumed — so it has
            // to be listed explicitly or the whole app crashes at startup on
            // GL-less machines instead of falling back to CPU raster.
            FallbackToCpu("no GL context");
            return false;
        }
    }

    /// <summary>
    /// Destroys the GPU surface after a mid-session GL failure so a dead
    /// context is never painted again. The user can retry via Prefer GPU.
    /// </summary>
    private void DestroyGpuSurface()
    {
        if (_gpuSurface is null)
        {
            return;
        }

        _gpuSurface.PaintSurface -= GpuSurface_PaintSurface;
        try
        {
            _gpuSurface.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or OpenTK.Graphics.GraphicsContextException
            or ObjectDisposedException)
        {
            // Disposing a half-initialized or already-lost GL context may
            // throw; the CPU surface is up, so we just drop the reference.
        }

        _gpuSurface = null;
        if (GpuHost is not null)
        {
            GpuHost.Content = null;
        }
    }

    /// <summary>
    /// GPU paint handler. A successful paint marks the GPU path active.
    /// If the element has no GRContext (no GL available), fall back to CPU.
    /// </summary>
    private void GpuSurface_PaintSurface(object? sender, SKPaintGLSurfaceEventArgs e)
    {
        if (!SkiaBackend.EnsureLoaded())
        {
            e.Surface.Canvas.Clear(SKColors.Transparent);
            return;
        }

        SkiaSharp.Views.WPF.SKGLElement? gpuElement = sender as SkiaSharp.Views.WPF.SKGLElement ?? _gpuSurface;
        if (gpuElement?.GRContext is null)
        {
            // No GL context behind this surface, so it can never be painted.
            // FallbackToCpu hides it, shows + invalidates the CPU surface,
            // which renders the scene on its own next pass.
            FallbackToCpu("no GL context");
            DestroyGpuSurface();
            ClearSurfaceSafely(e.Surface);
            return;
        }

        try
        {
            _backendReady = true;
            DrawScene(e.Surface.Canvas, e.Info, ShapeCount, _rotationDegrees);
            SkiaBackend.MarkGpuActive();
            UpdateStatusText();
            UpdateRenderModeText();
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or OpenTK.Graphics.GraphicsContextException
            or ObjectDisposedException
            or ArgumentException)
        {
            // Context loss or GL teardown while painting: never let it escape
            // to the dispatcher. Destroy the dead surface and switch to CPU.
            FallbackToCpu("paint failed");
            DestroyGpuSurface();
            ClearSurfaceSafely(e.Surface);
        }
    }

    /// <summary>
    /// Clears a GPU surface that may be backed by a dead GL context. The scene
    /// itself is never drawn here — after a fallback the CPU surface renders it
    /// — because touching a lost context during a paint can throw a second time
    /// and crash the app.
    /// </summary>
    private static void ClearSurfaceSafely(SkiaSharp.SKSurface? surface)
    {
        try
        {
            surface?.Canvas.Clear(SkiaSharp.SKColors.Transparent);
            surface?.Canvas.Flush();
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or OpenTK.Graphics.GraphicsContextException
            or ObjectDisposedException)
        {
            // Surface is gone; the CPU fallback has already been activated.
        }
    }

    /// <summary>
    /// CPU paint handler. Always available; used as the fallback surface.
    /// </summary>
    private void CpuSurface_PaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        if (!SkiaBackend.EnsureLoaded())
        {
            e.Surface.Canvas.Clear(SKColors.Transparent);
            return;
        }

        _backendReady = true;
        DrawScene(e.Surface.Canvas, e.Info, ShapeCount, _rotationDegrees);
    }

    /// <summary>
    /// Switches to the CPU surface after a GPU failure. Safe to call from
    /// the GL paint handler: hides the GPU element, shows the CPU element,
    /// records the reason in <see cref="SkiaBackend"/>, and refreshes UI.
    /// </summary>
    private void FallbackToCpu(string reason)
    {
        if (!_gpuFailed)
        {
            _gpuFailed = true;
        }

        SkiaBackend.MarkCpuFallback(reason);
        UpdateSurfaceVisibility();
        UpdateStatusText();
        UpdateRenderModeText();
        CpuSurface?.InvalidateVisual();
    }

    /// <summary>
    /// Shows the GPU or CPU surface based on user preference, GPU health, and
    /// whether a GPU surface instance exists. Future panels copy this: prefer
    /// GPU, collapse on failure, never crash.
    /// </summary>
    private void UpdateSurfaceVisibility()
    {
        bool preferGpu = PreferGpuCheckBox?.IsChecked != false;
        bool showGpu = ShouldShowGpuSurface(preferGpu, _gpuFailed, _gpuSurface is not null);

        if (_gpuSurface is not null)
        {
            _gpuSurface.Visibility = showGpu ? Visibility.Visible : Visibility.Collapsed;
        }

        if (GpuHost is not null)
        {
            GpuHost.Visibility = showGpu ? Visibility.Visible : Visibility.Collapsed;
        }

        if (CpuSurface is not null)
        {
            CpuSurface.Visibility = showGpu ? Visibility.Collapsed : Visibility.Visible;
        }

        UpdateRenderModeText();
    }

    private void UpdateRenderModeText()
    {
        if (RenderModeText is null)
        {
            return;
        }

        bool preferGpu = PreferGpuCheckBox?.IsChecked != false;
        bool showGpu = ShouldShowGpuSurface(preferGpu, _gpuFailed, _gpuSurface is not null);
        RenderModeText.Text = BuildRenderModeText(showGpu, SkiaBackend.GpuFailureReason);
    }

    private void UpdateStatusText()
    {
        if (StatusText is null)
        {
            return;
        }

        bool preferGpu = PreferGpuCheckBox?.IsChecked != false;
        bool showGpu = ShouldShowGpuSurface(preferGpu, _gpuFailed, _gpuSurface is not null);
        string backendName = showGpu ? SkiaBackend.GpuBackendName : SkiaBackend.CpuBackendName;
        StatusText.Text = BuildStatusText(_backendReady, SkiaBackend.Version, backendName);
    }

    private void InvalidateActiveSurface()
    {
        bool preferGpu = PreferGpuCheckBox?.IsChecked != false;
        if (ShouldShowGpuSurface(preferGpu, _gpuFailed, _gpuSurface is not null))
        {
            _gpuSurface?.InvalidateVisual();
        }
        else
        {
            CpuSurface?.InvalidateVisual();
        }
    }

    /// <summary>
    /// Draws the demo scene: theme-aware background, a ring of rotating rounded
    /// rects from the shared palette, a center circle, and a caption.
    /// Shared by the GPU surface, the CPU surface, and offscreen PNG export
    /// so all three paths stay in sync.
    /// </summary>
    internal void DrawScene(SKCanvas canvas, SKImageInfo info, int shapeCount, float rotationDegrees)
    {
        ArgumentNullException.ThrowIfNull(canvas);

        int count = Math.Clamp(shapeCount, MinShapeCount, MaxShapeCount);
        DemoSceneFrame frame = ComputeSceneFrame(info.Width, info.Height);

        canvas.Clear(GetBackgroundColor());

        using (SKPaint shapePaint = new() { IsAntialias = true })
        {
            for (int i = 0; i < count; i++)
            {
                float angle = rotationDegrees + (360f / count * i);
                double radians = angle * Math.PI / 180.0;
                float x = frame.CenterX + (float)(Math.Cos(radians) * frame.Radius);
                float y = frame.CenterY + (float)(Math.Sin(radians) * frame.Radius);
                float size = Math.Max(8f, frame.Radius * 0.42f);

                shapePaint.Color = s_palette[i % s_palette.Length];
                SKRect rect = new(x - size / 2f, y - size / 2f, x + size / 2f, y + size / 2f);

                canvas.Save();
                canvas.RotateDegrees(angle, x, y);
                canvas.DrawRoundRect(rect, size * 0.25f, size * 0.25f, shapePaint);
                canvas.Restore();
            }
        }

        using (SKPaint ringPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(2f, frame.Radius * 0.03f),
            Color = s_palette[2]
        })
        {
            canvas.DrawCircle(frame.CenterX, frame.CenterY, frame.Radius * 1.18f, ringPaint);
        }

        using (SKPaint centerPaint = new() { IsAntialias = true, Color = s_palette[0] })
        {
            canvas.DrawCircle(frame.CenterX, frame.CenterY, Math.Max(6f, frame.Radius * 0.18f), centerPaint);
        }

        float captionSize = Math.Clamp(frame.Radius * 0.16f, 12f, 28f);
        using (SKPaint textPaint = new()
        {
            IsAntialias = true,
            Color = GetForegroundColor()
        })
        using (SKFont textFont = new(
            SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright),
            captionSize))
        {
            canvas.DrawText($"SkiaSharp · {count} shapes", frame.CenterX, frame.Height - captionSize, SKTextAlign.Center, textFont, textPaint);
        }

        canvas.Flush();
    }

    private SKColor GetBackgroundColor()
    {
        if (TryFindResource("EditorBackground") is System.Windows.Media.SolidColorBrush background)
        {
            return new SKColor(background.Color.R, background.Color.G, background.Color.B);
        }

        return new SKColor(0x1E, 0x1E, 0x1E);
    }

    private SKColor GetForegroundColor()
    {
        if (TryFindResource("EditorForeground") is System.Windows.Media.SolidColorBrush foreground)
        {
            return new SKColor(foreground.Color.R, foreground.Color.G, foreground.Color.B);
        }

        return new SKColor(0xD4, 0xD4, 0xD4);
    }

    /// <summary>Scene geometry shared by on-screen and offscreen rendering.</summary>
    internal sealed record DemoSceneFrame(int Width, int Height, float CenterX, float CenterY, float Radius);
}
