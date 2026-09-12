using KaneCode.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KaneCode.Tests.Services;

/// <summary>
/// Tests for the target framework ordering used by the New Project dialog to
/// pre-select the newest framework.
/// </summary>
public class TemplateEngineServiceTests
{
    private static List<string> SortNewestFirst(IEnumerable<string> monikers)
    {
        List<string> sorted = monikers.ToList();
        sorted.Sort((left, right) => TemplateEngineService.CompareFrameworkMonikers(right, left));
        return sorted;
    }

    [Theory]
    [InlineData("net10.0", "net9.0")]
    [InlineData("net9.0", "net8.0")]
    [InlineData("net10.0", "net8.0")]
    [InlineData("net6.0", "net5.0")]
    [InlineData("net5.0", "netcoreapp3.1")]
    [InlineData("netcoreapp3.1", "netstandard2.0")]
    [InlineData("net5.0", "net48")]
    public void Compute_WhenNewerFirstThenResultIsPositive(string newer, string older)
    {
        Assert.True(TemplateEngineService.CompareFrameworkMonikers(newer, older) > 0);
        Assert.True(TemplateEngineService.CompareFrameworkMonikers(older, newer) < 0);
    }

    [Theory]
    [InlineData("net8.0", "net8.0")]
    [InlineData("NET8.0", "net8.0")]
    public void Compute_WhenSameVersionThenResultIsZero(string left, string right)
    {
        Assert.Equal(0, TemplateEngineService.CompareFrameworkMonikers(left, right));
    }

    [Fact]
    public void Compute_WhenPlatformSuffixPresentThenSuffixIsIgnoredForVersion()
    {
        // The version parts drive the ordering, so a platform-suffixed moniker only
        // ever ties on version (and is then separated deterministically by name).
        Assert.True(TemplateEngineService.CompareFrameworkMonikers("net8.0-windows", "net7.0-windows") > 0);
        Assert.True(TemplateEngineService.CompareFrameworkMonikers("net10.0-windows", "net9.0") > 0);
        Assert.True(TemplateEngineService.CompareFrameworkMonikers("net8.0", "net8.0-windows") < 0);
        Assert.Equal(
            -Math.Sign(TemplateEngineService.CompareFrameworkMonikers("net8.0-windows", "net8.0")),
            Math.Sign(TemplateEngineService.CompareFrameworkMonikers("net8.0", "net8.0-windows")));
    }

    [Fact]
    public void Compute_WhenDotNetFrameworkCompactMonikersThenVersionsCompareNumerically()
    {
        Assert.True(TemplateEngineService.CompareFrameworkMonikers("net48", "net472") > 0);
        Assert.True(TemplateEngineService.CompareFrameworkMonikers("net472", "net471") > 0);
        Assert.True(TemplateEngineService.CompareFrameworkMonikers("net48", "net35") > 0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Compute_WhenLeftIsMissingThenItSortsOldest(string? missing)
    {
        Assert.True(TemplateEngineService.CompareFrameworkMonikers(missing, "net8.0") < 0);
        Assert.True(TemplateEngineService.CompareFrameworkMonikers("net8.0", missing) > 0);
    }

    [Fact]
    public void SortNewestFirst_ShowsHighestVersionFirst()
    {
        List<string> sorted = SortNewestFirst(["net6.0", "net10.0", "netstandard2.0", "net8.0", "net48", "net9.0"]);

        Assert.Equal(["net10.0", "net9.0", "net8.0", "net6.0", "net48", "netstandard2.0"], sorted);
    }

    [Fact]
    public void SortNewestFirst_WhenMultipleWindowsTfmsThenHighestVersionIsFirst()
    {
        List<string> sorted = SortNewestFirst(["net8.0-windows", "net10.0-windows", "net9.0-windows"]);

        Assert.Equal(["net10.0-windows", "net9.0-windows", "net8.0-windows"], sorted);
    }
}
