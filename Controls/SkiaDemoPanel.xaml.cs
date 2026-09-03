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
/// Renders animated rotating shapes with <see cref="SkiaBackend"/> colors
/// and supports PNG export through the shared offscreen renderer.
/// Future custom panels can copy this pattern: SKElement + PaintSurface.
/// </summary>
public partial class SkiaDemoPanel : UserControl
{
    private const int MinShapeCount = 3;
    private const int MaxShapeCount = 60;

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
    private float _rotationDegrees;
    private bool _backendReady;

    public SkiaDemoPanel()
    {
        _animationTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _animationTimer.Tick += AnimationTimer_Tick;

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
        get => ShapeCountSlider is null ? 16 : (int)ShapeCountSlider.Value;
        set => SetShapeCount(value);
    }

    /// <summary>
    /// Current rotation angle in degrees. Exposed for tests.
    /// </summary>
    internal float RotationDegrees => _rotationDegrees;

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

    private void SkiaDemoPanel_Loaded(object sender, RoutedEventArgs e)
    {
        _backendReady = SkiaBackend.EnsureLoaded();
        StatusText.Text = BuildStatusText(_backendReady, SkiaBackend.Version, SkiaBackend.BackendName);
        SkiaSurface?.InvalidateVisual();
    }

    private void SkiaDemoPanel_Unloaded(object sender, RoutedEventArgs e)
    {
        _animationTimer.Stop();
    }

    private void SkiaDemoPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SkiaSurface?.InvalidateVisual();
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

        SkiaSurface?.InvalidateVisual();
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

    private void AnimationTimer_Tick(object? sender, EventArgs e)
    {
        _rotationDegrees = (_rotationDegrees + 2f) % 360f;
        SkiaSurface?.InvalidateVisual();
    }

    private void RedrawButton_Click(object sender, RoutedEventArgs e)
    {
        _rotationDegrees = (_rotationDegrees + 15f) % 360f;
        SkiaSurface?.InvalidateVisual();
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

    private void SkiaSurface_PaintSurface(object? sender, SKPaintSurfaceEventArgs e)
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
    /// Draws the demo scene: theme-aware background, a ring of rotating rounded
    /// rects from the shared palette, a center circle, and a caption.
    /// Also used for offscreen PNG export so both paths stay in sync.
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
