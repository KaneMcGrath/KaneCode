using SkiaSharp;

namespace KaneCode.Services;

/// <summary>
/// Central backend for all SkiaSharp rendering in KaneCode.
/// Ensures the native libSkiaSharp library loads, exposes the backend
/// version/name for status UI, and provides an offscreen render helper
/// that future custom panels can reuse (thumbnails, export, tests).
/// </summary>
internal static class SkiaBackend
{
    private static readonly object s_initLock = new();
    private static bool s_initialized;
    private static bool s_loadSucceeded;
    private static string s_version = "unknown";

    /// <summary>
    /// The WPF view used for on-screen rendering.
    /// SKElement uses CPU raster rendering into a WriteableBitmap, which works
    /// without an OpenGL context (unlike SKGLControl).
    /// </summary>
    internal static string BackendName => "SKElement (CPU raster)";

    /// <summary>
    /// Version of the loaded SkiaSharp managed assembly (e.g. "4.151.2").
    /// "unknown" until <see cref="EnsureLoaded"/> has run.
    /// </summary>
    internal static string Version => s_version;

    /// <summary>
    /// Probes the native libSkiaSharp library by creating a tiny offscreen surface.
    /// Safe to call multiple times and from any thread. Returns false when the
    /// native library cannot be loaded (missing runtime identifier, single-file
    /// publish issue, etc.).
    /// </summary>
    internal static bool EnsureLoaded()
    {
        lock (s_initLock)
        {
            if (s_initialized)
            {
                return s_loadSucceeded;
            }

            s_initialized = true;

            try
            {
                SKImageInfo probeInfo = new(8, 8);
                using (SKSurface? probeSurface = SKSurface.Create(probeInfo))
                {
                    if (probeSurface is null)
                    {
                        s_loadSucceeded = false;
                        return false;
                    }

                    probeSurface.Canvas.Clear(SKColors.Transparent);
                    probeSurface.Canvas.Flush();
                }

                string? assemblyVersion = typeof(SKCanvas).Assembly.GetName().Version?.ToString();
                s_version = string.IsNullOrWhiteSpace(assemblyVersion) ? "unknown" : assemblyVersion;
                s_loadSucceeded = true;
                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException
                or TypeInitializationException
                or InvalidOperationException)
            {
                s_loadSucceeded = false;
                return false;
            }
        }
    }

    /// <summary>
    /// Builds a clamped, non-empty <see cref="SKImageInfo"/> for offscreen rendering.
    /// Width/height are clamped to 1..4096 so bad input cannot allocate huge surfaces.
    /// Pure struct construction — does not require the native library.
    /// </summary>
    internal static SKImageInfo CreateImageInfo(int width, int height)
    {
        int safeWidth = Math.Clamp(width, 1, 4096);
        int safeHeight = Math.Clamp(height, 1, 4096);
        return new SKImageInfo(safeWidth, safeHeight);
    }

    /// <summary>
    /// Renders offscreen with the supplied draw callback and returns the PNG-encoded
    /// bytes. Shared by panels that need export/thumbnail support.
    /// Returns null when the native backend is unavailable or the draw callback fails.
    /// </summary>
    internal static byte[]? RenderToPng(int width, int height, Action<SKCanvas, SKImageInfo> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);

        if (!EnsureLoaded())
        {
            return null;
        }

        try
        {
            SKImageInfo info = CreateImageInfo(width, height);
            using (SKSurface? surface = SKSurface.Create(info))
            {
                if (surface is null)
                {
                    return null;
                }

                draw(surface.Canvas, info);
                surface.Canvas.Flush();

                using (SKImage snapshot = surface.Snapshot())
                using (SKData encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100))
                {
                    return encoded.ToArray();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}
