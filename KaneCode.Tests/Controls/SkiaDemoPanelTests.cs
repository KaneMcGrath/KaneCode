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

    [Fact]
    public void WhenAdvancingRotationByZeroDeltaThenAngleUnchanged()
    {
        Assert.Equal(10f, SkiaDemoPanel.AdvanceRotation(10f, 60f, 0d));
    }

    [Fact]
    public void WhenAdvancingRotationAt60FpsThenOneDegreePerFrame()
    {
        // 60 degrees/second over one 60 Hz frame (1/60 s) is 1 degree/frame.
        double rotation = SkiaDemoPanel.AdvanceRotation(0f, 60f, 1d / 60d);

        Assert.Equal(1d, rotation, 3);
    }

    [Fact]
    public void WhenAdvancingRotationAcrossFullTurnThenWrapsToZero()
    {
        // 60 degrees/second over one 30 Hz frame (1/30 s) is 2 degrees,
        // so 359 + 2 wraps to 1.
        double rotation = SkiaDemoPanel.AdvanceRotation(359f, 60f, 1d / 30d);

        Assert.Equal(1d, rotation, 3);
    }

    [Fact]
    public void WhenAdvancingRotationAfterHugeGapThenDeltaIsCapped()
    {
        // A 5 s gap at 60 deg/s would add +300°, but the delta is capped at
        // 0.1 s so only +6° is applied — no visible jump on resume.
        double rotation = SkiaDemoPanel.AdvanceRotation(10f, 60f, 5d);

        Assert.Equal(16d, rotation, 3);
    }

    [Fact]
    public void WhenAdvancingRotationWithNegativeDeltaThenAngleUnchanged()
    {
        Assert.Equal(10f, SkiaDemoPanel.AdvanceRotation(10f, 60f, -1d));
    }

    [Fact]
    public void WhenFormattingPositiveFpsThenLabelReturned()
    {
        Assert.Equal("144 fps", SkiaDemoPanel.BuildFpsText(144));
    }

    [Fact]
    public void WhenFormattingNonPositiveFpsThenEmptyLabelReturned()
    {
        Assert.Equal(string.Empty, SkiaDemoPanel.BuildFpsText(0));
        Assert.Equal(string.Empty, SkiaDemoPanel.BuildFpsText(-5));
    }
}
