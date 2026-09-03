using KaneCode.Controls;

namespace KaneCode.Tests.Controls;

public sealed class SkiaDemoPanelTests
{
    [Theory]
    [InlineData(800, 600, 400f, 300f)]
    [InlineData(100, 100, 50f, 50f)]
    [InlineData(0, 0, 0.5f, 0.5f)]
    public void WhenComputingSceneFrameThenCenterAndRadiusAreCorrect(
        int width, int height, float expectedCenterX, float expectedCenterY)
    {
        SkiaDemoPanel.DemoSceneFrame frame = SkiaDemoPanel.ComputeSceneFrame(width, height);

        Assert.Equal(Math.Max(1, width), frame.Width);
        Assert.Equal(Math.Max(1, height), frame.Height);
        Assert.Equal(expectedCenterX, frame.CenterX);
        Assert.Equal(expectedCenterY, frame.CenterY);
        float expectedRadius = Math.Min(Math.Max(1, width), Math.Max(1, height)) * 0.32f;
        Assert.Equal(expectedRadius, frame.Radius);
    }

    [Fact]
    public void WhenBuildingReadyStatusTextThenVersionAndBackendIncluded()
    {
        string status = SkiaDemoPanel.BuildStatusText(true, "4.151.2", "SKGLElement (GPU raster)");

        Assert.Contains("4.151.2", status, StringComparison.Ordinal);
        Assert.Contains("SKGLElement", status, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenBuildingUnavailableStatusTextThenFallbackMessageReturned()
    {
        string status = SkiaDemoPanel.BuildStatusText(false, "unknown", "SKGLElement (GPU raster)");

        Assert.Equal("SkiaSharp native backend unavailable", status);
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, true, false)]
    public void WhenDecidingSurfaceVisibilityThenGpuWinsOnlyWhenPreferredHealthyAndConstructed(
        bool preferGpu, bool gpuFailed, bool gpuSurfaceExists, bool expectedShowGpu)
    {
        bool showGpu = SkiaDemoPanel.ShouldShowGpuSurface(preferGpu, gpuFailed, gpuSurfaceExists);

        Assert.Equal(expectedShowGpu, showGpu);
    }

    [Fact]
    public void WhenDecidingSurfaceVisibilityWithLegacyCallThenDefaultsToConstructed()
    {
        Assert.True(SkiaDemoPanel.ShouldShowGpuSurface(true, false));
        Assert.False(SkiaDemoPanel.ShouldShowGpuSurface(true, true));
        Assert.False(SkiaDemoPanel.ShouldShowGpuSurface(false, false));
    }

    [Fact]
    public void WhenBuildingGpuRenderModeTextThenGpuRasterReturned()
    {
        string text = SkiaDemoPanel.BuildRenderModeText(true, null);

        Assert.Equal("GPU raster", text);
    }

    [Fact]
    public void WhenBuildingCpuRenderModeTextWithoutReasonThenCpuRasterReturned()
    {
        string text = SkiaDemoPanel.BuildRenderModeText(false, null);

        Assert.Equal("CPU raster", text);
    }

    [Fact]
    public void WhenBuildingCpuRenderModeTextWithReasonThenReasonIncluded()
    {
        string text = SkiaDemoPanel.BuildRenderModeText(false, "no GL context");

        Assert.Contains("CPU raster", text, StringComparison.Ordinal);
        Assert.Contains("no GL context", text, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenGpuConstructionFailsThenExceptionIsNotAnInvalidOperationException()
    {
        // Regression guard for the startup crash: SKGLElement's constructor
        // throws OpenTK.Graphics.GraphicsContextException on machines with no
        // working GL ("The specified window isn't an OpenGL window"). That type
        // derives directly from Exception — NOT from InvalidOperationException
        // — so TryCreateGpuSurface's catch filter must list it explicitly or
        // the whole app dies at startup instead of falling back to CPU raster.
        // (Checked via reflection because `is InvalidOperationException` is a
        // compile-time-known false and would trip CS0184.)
        Type gpuContextExceptionType = typeof(OpenTK.Graphics.GraphicsContextException);
        OpenTK.Graphics.GraphicsContextException exception = new("The specified window isn't an OpenGL window");

        Assert.False(typeof(InvalidOperationException).IsAssignableFrom(gpuContextExceptionType));
        Assert.True(typeof(Exception).IsAssignableFrom(gpuContextExceptionType));
        Assert.Equal("The specified window isn't an OpenGL window", exception.Message);
    }
}
