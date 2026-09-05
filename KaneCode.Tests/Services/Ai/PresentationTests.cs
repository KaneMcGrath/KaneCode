using KaneCode.Services.Ai;
using KaneCode.Services.Ai.Tools;
using System.IO;
using System.Text.Json;

namespace KaneCode.Tests.Services.Ai;

public sealed class PresentationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "KaneCodePresentationTests", Guid.NewGuid().ToString("N"));
    private readonly PresentationService _service = new();

    public PresentationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public async Task ToolsCreatePresetDeckAndPreserveCurrentSlideOnAppend()
    {
        PresentationNewTool create = new(_service);
        Assert.True((await create.ExecuteAsync(Json("""{"title":"Architecture","theme":"ocean"}"""))).Success);
        PresentationAddSlideTool add = new(_service, () => _directory);
        Assert.True((await add.ExecuteAsync(Json("""{"title":"Welcome"}"""))).Success);
        PresentationSlide? first = _service.Snapshot.CurrentSlide;
        Assert.True((await add.ExecuteAsync(Json("""{"title":"Flow","layout":"flow","blocks":[{"title":"UI","text":"Input"},{"title":"Service","text":"Result","detail":"More context","targetSlide":3}]}"""))).Success);
        Assert.Same(first, _service.Snapshot.CurrentSlide);
        Assert.Equal("title", first!.Layout);
        Assert.Equal("ocean", _service.Snapshot.Theme);
        Assert.True(_service.MoveNext());
        Assert.Equal("More context", _service.Snapshot.CurrentSlide!.Blocks[1].Detail);
        Assert.False(_service.MoveNext());
        Assert.False(_service.GoToSlide(2));
        Assert.True(_service.MoveBack());
    }

    [Theory]
    [InlineData("{\"title\":5}")]
    [InlineData("{\"title\":\"Test\",\"blocks\":null}")]
    [InlineData("{\"title\":\"Test\",\"duration\":\"slow\"}")]
    [InlineData("{\"title\":\"Test\",\"duration\":2}")]
    [InlineData("{\"title\":\"Test\",\"layout\":\"compare\",\"blocks\":[{\"text\":\"One\"}]}")]
    [InlineData("{\"title\":\"Test\",\"layout\":\"media\",\"blocks\":[{\"text\":\"One\"}]}")]
    [InlineData("{\"title\":\"Test\",\"blocks\":[{\"text\":\"One\",\"delay\":9.5}]}")]
    [InlineData("{\"title\":\"Test\",\"blocks\":[{\"text\":\"One\",\"targetSlide\":1.5}]}")]
    [InlineData("{\"title\":\"Test\",\"blocks\":[{\"text\":\"One\",\"animation\":\"spin\"}]}")]
    [InlineData("{\"title\":\"Test\",\"blocks\":[null]}")]
    [InlineData("[]")]
    public async Task MalformedSlidesReturnActionableErrorsWithoutChangingDeck(string json)
    {
        _service.NewPresentation("Test");
        PresentationAddSlideTool add = new(_service, () => _directory);
        ToolCallResult result = await add.ExecuteAsync(Json(json));
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Empty(_service.Snapshot.Slides);
    }

    [Fact]
    public async Task SourceIsCapturedWithCorrectLineNumbersAndSurvivesEdits()
    {
        string path = Path.Combine(_directory, "Example.cs");
        await File.WriteAllLinesAsync(path, Enumerable.Range(1, 30).Select(line => $"// source {line}"));
        _service.NewPresentation("Source");
        PresentationAddSlideTool add = new(_service, () => _directory);
        ToolCallResult result = await add.ExecuteAsync(Json("""{"title":"Match","file":"Example.cs","searchString":"source 15"}"""));
        Assert.True(result.Success, result.Error);
        PresentationBlock block = _service.Snapshot.CurrentSlide!.Blocks[0];
        Assert.Equal(15, block.HighlightLine);
        Assert.Equal(11, block.Line);
        Assert.Equal(12, block.Text.Split('\n').Length);
        Assert.Contains("// source 15", block.Text);
        await File.WriteAllTextAsync(path, "changed");
        Assert.Contains("// source 15", block.Text);
        Assert.Equal(path, block.FilePath);
        ToolCallResult missing = await add.ExecuteAsync(Json("""{"title":"Absent","file":"Example.cs","searchString":"no such text"}"""));
        Assert.False(missing.Success);
        Assert.Contains("Search text not found", missing.Error);
        Assert.Single(_service.Snapshot.Slides);
    }

    [Fact]
    public async Task LegacyArgumentsStillCaptureACodeSlide()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, "Example.cs"), "class Example {}\n");
        _service.NewPresentation("Legacy");
        PresentationAddSlideTool add = new(_service, () => _directory);
        Assert.True((await add.ExecuteAsync(Json("""{"file":"Example.cs","searchString":"class","text":"An example class"}"""))).Success);
        Assert.Equal("code", _service.Snapshot.CurrentSlide!.Layout);
    }

    [Fact]
    public async Task ExternalAndMissingFilesAreRejected()
    {
        _service.NewPresentation("Paths");
        PresentationAddSlideTool add = new(_service, () => _directory);
        Assert.False((await add.ExecuteAsync(Json("""{"title":"Outside","file":"../outside.cs"}"""))).Success);
        ToolCallResult missing = await add.ExecuteAsync(Json("""{"title":"Missing","file":"absent.cs"}"""));
        Assert.Contains("File not found", missing.Error);
        Assert.Empty(_service.Snapshot.Slides);
    }

    [Fact]
    public async Task CancellationAndNoSessionNeverPublishSlides()
    {
        PresentationAddSlideTool add = new(_service, () => _directory);
        Assert.False((await add.ExecuteAsync(Json("""{"title":"Test"}"""))).Success);
        _service.NewPresentation("Test");
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => add.ExecuteAsync(Json("""{"title":"Test"}"""), cancellation.Token));
        Assert.Empty(_service.Snapshot.Slides);
    }

    [Fact]
    public void StaleCompletionsAndClosedDecksAreRejected()
    {
        _service.NewPresentation("Old");
        Guid old = _service.Snapshot.SessionId;
        _service.NewPresentation("New");
        Assert.Throws<InvalidOperationException>(() => _service.AddSlide(new PresentationSlide { Title = "Late" }, old));
        PresentationSnapshot snapshot = _service.Snapshot;
        _service.AddSlide(new PresentationSlide { Title = "Current" }, snapshot.SessionId);
        Assert.Empty(snapshot.Slides);
        _service.Close();
        Assert.Throws<InvalidOperationException>(() => _service.AddSlide(new PresentationSlide { Title = "Late" }, snapshot.SessionId));
        Assert.Null(_service.Snapshot.CurrentSlide);
    }

    [Fact]
    public async Task ConcurrentAppendsAreNotLost()
    {
        _service.NewPresentation("Concurrent");
        Guid session = _service.Snapshot.SessionId;
        await Task.WhenAll(Enumerable.Range(0, 30).Select(index => Task.Run(() =>
            _service.AddSlide(new PresentationSlide { Title = index.ToString() }, session))));
        Assert.Equal(30, _service.Snapshot.Slides.Count);
        Assert.Equal(0, _service.Snapshot.CurrentIndex);
    }

    [Fact]
    public void DeckLimitRejectsAdditionalSlides()
    {
        _service.NewPresentation("Limit");
        Guid session = _service.Snapshot.SessionId;
        for (int i = 0; i < 100; i++) _service.AddSlide(new PresentationSlide { Title = "Slide" }, session);
        Assert.Throws<InvalidOperationException>(() => _service.AddSlide(new PresentationSlide { Title = "Extra" }, session));
        Assert.Equal(100, _service.Snapshot.Slides.Count);
    }

    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY secret SYSTEM 'file:///private'>]><svg>&secret;</svg>")]
    [InlineData("<svg><script>alert(1)</script></svg>")]
    [InlineData("<svg><image href='https://example.com/a.png'/></svg>")]
    [InlineData("<svg><rect fill='url(https://example.com/a)'/></svg>")]
    [InlineData("<svg onload='run()'/>")]
    [InlineData("<svg><style>text {fill:red}</style></svg>")]
    [InlineData("<?xml-stylesheet href='https://example.com/style.css'?><svg/>")]
    [InlineData("<svg><defs><clipPath id='clip'><rect clip-path='url(#clip)' width='10' height='10'/></clipPath></defs><rect clip-path='url(#clip)' width='10' height='10'/></svg>")]
    public void UnsafeSvgIsRejectedBeforeRendering(string svg)
    {
        Assert.ThrowsAny<Exception>(() => PresentationAssets.ValidateSvg(svg));
    }

    [Fact]
    public void StaticSvgWithLocalGradientIsAllowed()
    {
        PresentationAssets.ValidateSvg("<svg><defs><linearGradient id='g'><stop offset='0' stop-color='red'/></linearGradient></defs><rect width='10' height='10' fill='url(#g)'/></svg>");
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public void Dispose() => Directory.Delete(_directory, true);
}
