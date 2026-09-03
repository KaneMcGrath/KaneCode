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
        string status = SkiaDemoPanel.BuildStatusText(true, "4.151.2", "SKElement (CPU raster)");

        Assert.Contains("4.151.2", status, StringComparison.Ordinal);
        Assert.Contains("SKElement", status, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenBuildingUnavailableStatusTextThenFallbackMessageReturned()
    {
        string status = SkiaDemoPanel.BuildStatusText(false, "unknown", "SKElement (CPU raster)");

        Assert.Equal("SkiaSharp native backend unavailable", status);
    }
}
