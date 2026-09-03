using KaneCode.Services;
using Microsoft.Win32;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace KaneCode.Controls;

/// <summary>
/// Demo panel proving the SkiaSharp backend works inside AvalonDock.
/// Template for future Skia panels: declare the CPU surface (SKElement) in
/// XAML, create the GPU surface (SKGLElement) lazily in code-behind after
/// Loaded inside try/catch — its constructor creates a real OpenGL context
/// and throws on machines without GL (crashing startup if declared in XAML).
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

    private readonly DispatcherTimer _animationTimer;
    private SkiaSharp.Views.WPF.SKGLElement? _gpuSurface;
    private float _rotationDegrees;
    private bool _backendReady;
    private bool _gpuFailed;

    public SkiaDemoPanel()
    {
        DispatcherTimer animationTimer = new(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        animationTimer.Tick += AnimationTimer_Tick;
        _animationTimer = animationTimer;

        InitializeComponent();

        Loaded += SkiaDemoPanel_Loaded;
        Unloaded += SkiaDemoPanel_Unloaded;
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

    private void SkiaDemoPanel_Loaded(object sender, RoutedEventArgs e)
    {
        _backendReady = SkiaBackend.EnsureLoaded();
        TryCreateGpuSurface();
        UpdateStatusText();
        UpdateSurfaceVisibility();
        InvalidateActiveSurface();
    }

    private void SkiaDemoPanel_Unloaded(object sender, RoutedEventArgs e)
    {
        _animationTimer.Stop();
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
        if (_animationTimer is null)
        {
            return;
        }

        bool isChecked = sender is CheckBox checkBox
            ? checkBox.IsChecked == true
            : AnimateCheckBox?.IsChecked == true;

        if (isChecked)
        {
            _animationTimer.Start();
        }
        else
        {
            _animationTimer.Stop();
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

    private void AnimationTimer_Tick(object? sender, EventArgs e)
    {
        _rotationDegrees = (_rotationDegrees + 2f) % 360f;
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
    /// real OpenGL context and throws <see cref="OpenTK.Graphics.GraphicsContextException"/>
    /// (or DllNotFoundException / TypeInitializationException) on machines
    /// without working GL — so it must never run during XAML parsing.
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

        try
        {
            SkiaBackend.PreferNativeGpuBackend();

            SkiaSharp.Views.WPF.SKGLElement gpuSurface = new();
            gpuSurface.PaintSurface += GpuSurface_PaintSurface;
            _gpuSurface = gpuSurface;
            GpuHost.Content = gpuSurface;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException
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
