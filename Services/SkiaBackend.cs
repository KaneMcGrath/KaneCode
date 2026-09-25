using SkiaSharp;

namespace KaneCode.Services;

/// <summary>
/// Which raster path is currently driving on-screen Skia rendering.
/// </summary>
internal enum SkiaRenderMode
{
    /// <summary>CPU raster via SKElement. Always available.</summary>
    Cpu,

    /// <summary>GPU raster via SKGLElement. Used when a GL context could be created.</summary>
    Gpu
}

/// <summary>
/// Central backend for all SkiaSharp rendering in KaneCode.
/// Ensures the native libSkiaSharp library loads, tracks whether the GPU
/// path is active, and provides an offscreen CPU render helper that future
/// custom panels can reuse (thumbnails, export, tests).
///
/// Template for future panels: host an SKGLElement (GPU) plus a collapsed
/// SKElement (CPU fallback). Check <see cref="SkiaGpuSupport"/> before creating
/// any SKGLElement. Call <see cref="MarkGpuActive"/> from the GL
/// paint handler and <see cref="MarkCpuFallback"/> when the GL context
/// cannot be created. Draw with the same scene method on both surfaces.
/// Offscreen export stays on <see cref="RenderToPng"/> (CPU) — GPU
/// offscreen would need a current GL context and is not worth it.
/// </summary>
internal static class SkiaBackend
{
    private static readonly object s_initLock = new();
    private static bool s_initialized;
    private static bool s_loadSucceeded;
    private static string s_version = "unknown";
    private static SkiaRenderMode s_activeRenderMode = SkiaRenderMode.Cpu;
    private static string? s_gpuFailureReason;
    private static bool s_openTkBackendConfigured;
    private static bool s_nativeOpenTkBackendActive;

    /// <summary>
    /// The CPU view used for on-screen rendering and fallback.
    /// SKElement uses CPU raster rendering into a WriteableBitmap, which works
    /// without an OpenGL context.
    /// </summary>
    internal static string CpuBackendName => "SKElement (CPU raster)";

    /// <summary>
    /// The GPU view used for on-screen rendering when a GL context is available.
    /// SKGLElement renders through the GPU via OpenGL.
    /// </summary>
    internal static string GpuBackendName => "SKGLElement (GPU raster)";

    /// <summary>
    /// GLWpfControl shares a Direct3D device with OpenGL. On WPF tier 0 there
    /// is no hardware graphics acceleration, and its native interop call can
    /// terminate the process before a managed fallback can run.
    /// </summary>
    internal static bool HasHardwareGraphics(int wpfRenderTier) => (wpfRenderTier >> 16) > 0;

    /// <summary>
    /// Legacy name kept for compatibility. Prefer <see cref="ActiveBackendName"/>.
    /// </summary>
    internal static string BackendName => CpuBackendName;

    /// <summary>
    /// Display name of the currently active render path.
    /// </summary>
    internal static string ActiveBackendName =>
        s_activeRenderMode == SkiaRenderMode.Gpu ? GpuBackendName : CpuBackendName;

    /// <summary>
    /// The currently active on-screen render path. Starts as Cpu until the
    /// first successful GPU paint calls <see cref="MarkGpuActive"/>.
    /// </summary>
    internal static SkiaRenderMode ActiveRenderMode => s_activeRenderMode;

    /// <summary>True once a GPU frame has painted successfully.</summary>
    internal static bool IsGpuAccelerated => s_activeRenderMode == SkiaRenderMode.Gpu;

    /// <summary>
    /// Why the GPU path was abandoned, if <see cref="MarkCpuFallback"/> was called.
    /// Null when the GPU path is active or was never attempted.
    /// </summary>
    internal static string? GpuFailureReason => s_gpuFailureReason;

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
    /// Records that a GPU frame painted successfully. Switches
    /// <see cref="ActiveRenderMode"/> to Gpu and clears any failure reason.
    /// Called by a panel's SKGLElement paint handler.
    /// </summary>
    internal static void MarkGpuActive()
    {
        lock (s_initLock)
        {
            s_activeRenderMode = SkiaRenderMode.Gpu;
            s_gpuFailureReason = null;
        }
    }

    /// <summary>
    /// Records that the GPU path failed and the panel fell back to CPU.
    /// Switches <see cref="ActiveRenderMode"/> back to Cpu.
    /// </summary>
    internal static void MarkCpuFallback(string? reason = null)
    {
        lock (s_initLock)
        {
            s_activeRenderMode = SkiaRenderMode.Cpu;
            s_gpuFailureReason = reason;
        }
    }

    /// <summary>
    /// Resets GPU tracking state. Test-only so render-mode tests stay
    /// independent of execution order. Does not reset native load probing.
    /// </summary>
    internal static void ResetRenderModeForTesting()
    {
        lock (s_initLock)
        {
            s_activeRenderMode = SkiaRenderMode.Cpu;
            s_gpuFailureReason = null;
        }
    }

    /// <summary>
    /// Selects the OpenTK platform backend that SKGLElement (and any other
    /// GLWpfControl-based surface) will use when it creates its GL context.
    ///
    /// OpenTK 3.3.x defaults to its SDL2 factory. SDL2 can only create a GL
    /// context on a window it created itself, but GLWpfControl shares a context
    /// with WPF's interop window, so the SDL2 path throws
    /// "The specified window isn't an OpenGL window" on every machine — GPU or
    /// not. Forcing <see cref="OpenTK.PlatformBackend.PreferNative"/> makes
    /// OpenTK use the native Windows (WGL/WinFactory) path, which works with the
    /// installed GPU driver.
    ///
    /// Safe to call any number of times and from any thread; only the first call
    /// has an effect. Returns true when the native (WGL) backend is active.
    /// Call this before constructing any SKGLElement.
    /// </summary>
    internal static bool PreferNativeGpuBackend()
    {
        lock (s_initLock)
        {
            if (s_openTkBackendConfigured)
            {
                return s_nativeOpenTkBackendActive;
            }

            s_openTkBackendConfigured = true;

            try
            {
                OpenTK.ToolkitOptions options = new()
                {
                    Backend = OpenTK.PlatformBackend.PreferNative
                };
                OpenTK.Toolkit.Init(options);
                s_nativeOpenTkBackendActive = true;
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException
                or OpenTK.Graphics.GraphicsContextException
                or DllNotFoundException
                or TypeInitializationException)
            {
                // Native WGL is unavailable (no driver, headless session, etc.).
                // The caller must not construct SKGLElement after this failure.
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
    /// Renders offscreen on the CPU with the supplied draw callback and returns
    /// the PNG-encoded bytes. Shared by panels that need export/thumbnail support.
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
