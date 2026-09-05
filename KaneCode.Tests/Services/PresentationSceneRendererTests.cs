using KaneCode.Services;
using KaneCode.Services.Ai;
using KaneCode.Services.Ai.Tools;
using SkiaSharp;
using System.IO;
using System.Text.Json;

namespace KaneCode.Tests.Services;

public sealed class PresentationSceneRendererTests
{
    [Fact]
    public void HitTestingMatchesLetterboxedStageAndIgnoresUnrevealedCards()
    {
        PresentationSlide slide = new()
        {
            Layout = "flow",
            Blocks = [new PresentationBlock { Text = "One", Delay = 1 }, new PresentationBlock { Text = "Two", Delay = 2 }]
        };
        SKRect first = PresentationSceneRenderer.Arrange(slide)[0];
        // 1280x1000 adds 140px above the 720px stage.
        SKPoint point = PresentationSceneRenderer.ToStage(first.MidX, first.MidY + 140, 1280, 1000);
        Assert.Equal(-1, PresentationSceneRenderer.HitTest(slide, point, 0, false));
        Assert.Equal(0, PresentationSceneRenderer.HitTest(slide, point, 3, false));
        Assert.Equal(0, PresentationSceneRenderer.HitTest(slide, point, 0, true));
        Assert.Equal(-1, PresentationSceneRenderer.HitTest(slide, new SKPoint(-10, -10), 3, false));
    }

    [Theory]
    [InlineData("cards", 6)]
    [InlineData("flow", 4)]
    [InlineData("compare", 2)]
    [InlineData("code", 1)]
    [InlineData("media", 1)]
    public void PresetBlocksStayWithinStageAndDoNotOverlap(string layout, int count)
    {
        PresentationSlide slide = new() { Layout = layout, Blocks = Enumerable.Range(0, count).Select(_ => new PresentationBlock()).ToArray() };
        SKRect[] boxes = PresentationSceneRenderer.Arrange(slide);
        for (int i = 0; i < boxes.Length; i++)
        {
            Assert.True(boxes[i].Width > 0 && boxes[i].Height > 0);
            Assert.True(boxes[i].Left >= 0 && boxes[i].Right <= 1280 && boxes[i].Top >= 0 && boxes[i].Bottom <= 720);
            for (int j = i + 1; j < boxes.Length; j++) Assert.False(boxes[i].IntersectsWith(boxes[j]));
        }
    }

    [Fact]
    public void SvgRasterizationPreservesAspectRatio()
    {
        byte[] png = PresentationAssets.RenderSvg("<svg xmlns='http://www.w3.org/2000/svg' width='800' height='300' viewBox='0 0 800 300'><circle cx='150' cy='150' r='100' fill='red'/></svg>");
        using SKBitmap bitmap = SKBitmap.Decode(png);
        Assert.Equal(1280, bitmap.Width);
        Assert.Equal(480, bitmap.Height);
    }

    [Fact]
    public void ImagesAreNormalizedAndKeepTheirAspectRatio()
    {
        Assert.True(SkiaBackend.EnsureLoaded());
        string directory = Path.Combine(Path.GetTempPath(), "KaneCodePresentationAssets", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "image.png");
            using SKSurface surface = SKSurface.Create(new SKImageInfo(2000, 1000));
            surface.Canvas.Clear(SKColors.Coral);
            using SKImage image = surface.Snapshot();
            using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
            using SKBitmap normalized = SKBitmap.Decode(PresentationAssets.LoadImage(path));
            Assert.Equal(1280, normalized.Width);
            Assert.Equal(640, normalized.Height);
            Assert.Equal(SKColors.Coral, normalized.GetPixel(100, 100));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void EveryPresetRendersRealFramesIncludingSvgAndTypewriter()
    {
        Assert.True(SkiaBackend.EnsureLoaded());
        PresentationService service = new();
        PresentationAddSlideTool tool = new(service, () => null);
        string[] scenes =
        [
            """{"title":"Ideas, in motion.","text":"An interactive tour of the KaneCode presentation engine","layout":"title"}""",
            """{"title":"A small interface. A richer explanation.","text":"Agents provide the story. Presets handle composition and motion.","layout":"cards","blocks":[{"title":"Compose","text":"Choose a preset and supply the content.","detail":"A small schema keeps authoring predictable."},{"title":"Animate","text":"Reveal concepts in sequence, with timing that stays under the user's control.","animation":"zoom"},{"title":"Explore","text":"Open explanations, follow branches, and inspect the source."}]}""",
            """{"title":"From request to presentation","text":"Three responsibilities, one coherent walkthrough.","layout":"flow","blocks":[{"title":"Agent","text":"Supplies short, structured content"},{"title":"Compiler","text":"Validates content and captures assets"},{"title":"Stage","text":"Renders frames and handles interactions"}]}""",
            """{"title":"Keep the editor focused","layout":"compare","blocks":[{"title":"Before","text":"Slides opened files and placed explanations over the editor."},{"title":"After","text":"A separate panel plays the walkthrough. Open source is a deliberate action."}]}""",
            """{"title":"A declarative slide","text":"No scripting language or pixel coordinates required.","layout":"code","blocks":[{"kind":"code","title":"A compact tool call","text":"presentation_add_slide({\n    title: \"Request flow\",\n    layout: \"flow\",\n    blocks: [\n        { title: \"UI\", text: \"Accept input\" },\n        { title: \"Service\", text: \"Run work\" }\n    ]\n});","animation":"typewriter"}]}""",
            """{"title":"A reusable visual","layout":"media","blocks":[{"kind":"svg","title":"Two components, one connection","text":"<svg xmlns='http://www.w3.org/2000/svg' width='800' height='300' viewBox='0 0 800 300'><rect x='30' y='80' width='280' height='140' rx='24' fill='#9caeff'/><path d='M340 150H450M430 130L450 150L430 170' stroke='#9caeff' stroke-width='8' fill='none'/><rect x='490' y='80' width='280' height='140' rx='24' fill='#54dec3'/></svg>"}]}"""
        ];
        using PresentationSceneRenderer renderer = new();
        using SKSurface surface = SKSurface.Create(new SKImageInfo(1280, 720));
        string? previewDirectory = Environment.GetEnvironmentVariable("KANECODE_PRESENTATION_PREVIEWS");
        if (previewDirectory is not null) Directory.CreateDirectory(previewDirectory);
        foreach (string scene in scenes)
        {
            PresentationSlide slide = tool.BuildSlide(JsonDocument.Parse(scene).RootElement, CancellationToken.None);
            PresentationSnapshot snapshot = new(Guid.NewGuid(), "THE PRESENTATION ENGINE", "midnight", [slide], 0);
            renderer.Draw(surface.Canvas, new SKImageInfo(1280, 720), snapshot, 0, false);
            using SKImage initial = surface.Snapshot();
            using SKData initialPng = initial.Encode(SKEncodedImageFormat.Png, 100);
            renderer.Draw(surface.Canvas, new SKImageInfo(1280, 720), snapshot, 5, false);
            using SKImage settled = surface.Snapshot();
            using SKData png = settled.Encode(SKEncodedImageFormat.Png, 100);
            Assert.True(png.Size > 10000);
            Assert.False(initialPng.ToArray().SequenceEqual(png.ToArray()));
            if (previewDirectory is not null) File.WriteAllBytes(Path.Combine(previewDirectory, slide.Layout + ".png"), png.ToArray());
        }
    }
}
