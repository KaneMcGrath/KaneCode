using KaneCode.Services;
using SkiaSharp;

namespace KaneCode.Tests.Services;

public sealed class SkiaBackendTests
{
    [Fact]
    public void NativeInteropProbeCanRunTwiceOnUiThreadWithoutLeavingCurrentContext()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                bool first = SkiaGpuSupport.IsAvailable(out string? firstReason);
                bool second = SkiaGpuSupport.IsAvailable(out string? secondReason);
                Assert.Equal(first, second);
                Assert.Equal(firstReason, secondReason);
                Assert.Equal(first, firstReason is null);
                Assert.Null(OpenTK.Graphics.GraphicsContext.CurrentContext);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Graphics capability probe timed out.");
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    [Theory]
    [InlineData(0x00000000, false)]
    [InlineData(0x00010000, true)]
    [InlineData(0x00020000, true)]
    public void HardwareGraphicsAvailabilityFollowsWpfRenderTier(int renderTier, bool expected)
    {
        Assert.Equal(expected, SkiaBackend.HasHardwareGraphics(renderTier));
    }

    [Fact]
    public void WhenCreateImageInfoWithValidSizeThenDimensionsPreserved()
    {
        SKImageInfo info = SkiaBackend.CreateImageInfo(320, 200);

        Assert.Equal(320, info.Width);
        Assert.Equal(200, info.Height);
    }

    [Fact]
    public void WhenCreateImageInfoWithZeroOrNegativeThenClampedToOne()
    {
        SKImageInfo zeroInfo = SkiaBackend.CreateImageInfo(0, 0);
        SKImageInfo negativeInfo = SkiaBackend.CreateImageInfo(-40, -7);

        Assert.Equal(1, zeroInfo.Width);
        Assert.Equal(1, zeroInfo.Height);
        Assert.Equal(1, negativeInfo.Width);
        Assert.Equal(1, negativeInfo.Height);
    }

    [Fact]
    public void WhenCreateImageInfoWithHugeSizeThenClampedTo4096()
    {
        SKImageInfo info = SkiaBackend.CreateImageInfo(99999, 50000);

        Assert.Equal(4096, info.Width);
        Assert.Equal(4096, info.Height);
    }

    [Fact]
    public void WhenBackendNameRequestedThenCpuRasterMentioned()
    {
        string backendName = SkiaBackend.BackendName;

        Assert.Contains("SKElement", backendName, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenCpuBackendNameRequestedThenCpuRasterMentioned()
    {
        Assert.Contains("SKElement", SkiaBackend.CpuBackendName, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenGpuBackendNameRequestedThenGlElementMentioned()
    {
        Assert.Contains("SKGLElement", SkiaBackend.GpuBackendName, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenEnsureLoadedCalledTwiceThenResultIsConsistent()
    {
        bool first = SkiaBackend.EnsureLoaded();
        bool second = SkiaBackend.EnsureLoaded();

        Assert.Equal(first, second);
        if (first)
        {
            Assert.NotEqual("unknown", SkiaBackend.Version);
        }
    }

    [Fact]
    public void WhenMarkGpuActiveThenRenderModeIsGpu()
    {
        try
        {
            SkiaBackend.MarkGpuActive();

            Assert.Equal(SkiaRenderMode.Gpu, SkiaBackend.ActiveRenderMode);
            Assert.True(SkiaBackend.IsGpuAccelerated);
            Assert.Null(SkiaBackend.GpuFailureReason);
            Assert.Contains("SKGLElement", SkiaBackend.ActiveBackendName, StringComparison.Ordinal);
        }
        finally
        {
            SkiaBackend.ResetRenderModeForTesting();
        }
    }

    [Fact]
    public void WhenMarkCpuFallbackThenRenderModeIsCpuAndReasonStored()
    {
        try
        {
            SkiaBackend.MarkGpuActive();
            SkiaBackend.MarkCpuFallback("no GL context");

            Assert.Equal(SkiaRenderMode.Cpu, SkiaBackend.ActiveRenderMode);
            Assert.False(SkiaBackend.IsGpuAccelerated);
            Assert.Equal("no GL context", SkiaBackend.GpuFailureReason);
            Assert.Contains("SKElement", SkiaBackend.ActiveBackendName, StringComparison.Ordinal);
        }
        finally
        {
            SkiaBackend.ResetRenderModeForTesting();
        }
    }

    [Fact]
    public void WhenResetRenderModeThenCpuAndNoReason()
    {
        try
        {
            SkiaBackend.MarkGpuActive();

            SkiaBackend.ResetRenderModeForTesting();

            Assert.Equal(SkiaRenderMode.Cpu, SkiaBackend.ActiveRenderMode);
            Assert.Null(SkiaBackend.GpuFailureReason);
        }
        finally
        {
            SkiaBackend.ResetRenderModeForTesting();
        }
    }

    [Fact]
    public void WhenPreferNativeGpuBackendCalledTwiceThenResultIsStableAndNeverThrows()
    {
        // The native (WGL) OpenTK backend is required for SKGLElement: OpenTK's
        // default SDL2 factory cannot build a shared GL context on a WPF window.
        // The selection helper must be idempotent and must never throw, so a
        // headless/GL-less machine still falls back to CPU instead of crashing.
        bool first = SkiaBackend.PreferNativeGpuBackend();
        bool second = SkiaBackend.PreferNativeGpuBackend();

        Assert.Equal(first, second);
    }

    [Fact]
    public void WhenRenderToPngWithNullDrawThenThrows()
    {
        Assert.Throws<ArgumentNullException>(() => SkiaBackend.RenderToPng(64, 64, null!));
    }

    [Fact]
    public void WhenRenderToPngWithSmallSceneThenResultMatchesBackendAvailability()
    {
        bool backendReady = SkiaBackend.EnsureLoaded();

        byte[]? pngBytes = SkiaBackend.RenderToPng(64, 48, (canvas, info) =>
        {
            canvas.Clear(SKColors.Red);
        });

        if (!backendReady)
        {
            Assert.Null(pngBytes);
            return;
        }

        Assert.NotNull(pngBytes);
        Assert.True(pngBytes.Length > 8);
        byte[] expectedSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.Equal(expectedSignature, pngBytes[..8]);
    }
}
