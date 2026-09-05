using KaneCode.Services.Ai;
using SkiaSharp;

namespace KaneCode.Services;

/// <summary>A deterministic 1280 x 720 stage shared by playback, hit testing and PNG export.</summary>
internal sealed class PresentationSceneRenderer : IDisposable
{
    internal const float Width = 1280;
    internal const float Height = 720;
    private readonly Dictionary<PresentationBlock, SKBitmap> _images = new(ReferenceEqualityComparer.Instance);
    private readonly SKTypeface _regular = SKTypeface.FromFamilyName("Segoe UI");
    private readonly SKTypeface _bold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
    private readonly SKTypeface _mono = SKTypeface.FromFamilyName("Cascadia Code") ?? SKTypeface.FromFamilyName("Consolas");
    private PresentationSlide? _slide;

    internal static SKRect[] Arrange(PresentationSlide slide)
    {
        int count = slide.Blocks.Count;
        if (count == 0) return [];
        int columns = slide.Layout switch
        {
            "code" or "media" => 1,
            "flow" => count,
            "compare" => 2,
            _ => count <= 3 ? count : (count + 1) / 2
        };
        int rows = (count + columns - 1) / columns;
        float gap = slide.Layout == "flow" ? 36 : 20;
        float width = (1160 - gap * (columns - 1)) / columns;
        float height = (392 - gap * (rows - 1)) / rows;
        return Enumerable.Range(0, count).Select(index => SKRect.Create(
            60 + index % columns * (width + gap), 252 + index / columns * (height + gap), width, height)).ToArray();
    }

    internal static float Entrance(PresentationBlock block, double seconds, bool reducedMotion)
    {
        if (reducedMotion) return 1;
        if (seconds < block.Delay) return 0;
        if (block.Animation == "none") return 1;
        float progress = (float)Math.Clamp((seconds - block.Delay) / 0.8, 0, 1);
        return 1 - MathF.Pow(1 - progress, 3);
    }

    internal static SKPoint ToStage(float x, float y, float width, float height)
    {
        float scale = Math.Min(width / Width, height / Height);
        if (scale <= 0) return new SKPoint(-1, -1);
        return new SKPoint((x - (width - Width * scale) / 2) / scale, (y - (height - Height * scale) / 2) / scale);
    }

    internal static int HitTest(PresentationSlide slide, SKPoint point, double seconds, bool reducedMotion)
    {
        SKRect[] bounds = Arrange(slide);
        for (int i = 0; i < bounds.Length; i++)
        {
            // Only settled cards are interactive, matching their final geometry.
            if (Entrance(slide.Blocks[i], seconds, reducedMotion) >= 0.99f && bounds[i].Contains(point)) return i;
        }
        return -1;
    }

    public void Draw(SKCanvas canvas, SKImageInfo info, PresentationSnapshot snapshot, double seconds, bool reducedMotion, int hovered = -1)
    {
        Palette palette = Palette.For(snapshot.Theme);
        canvas.Clear(palette.Background);
        float scale = Math.Min(info.Width / Width, info.Height / Height);
        canvas.Save();
        canvas.Translate((info.Width - Width * scale) / 2, (info.Height - Height * scale) / 2);
        canvas.Scale(scale);
        canvas.ClipRect(SKRect.Create(0, 0, Width, Height));
        using SKPaint paint = new() { IsAntialias = true };
        using SKShader gradient = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(Width, Height),
            new SKColor[] { palette.Background, palette.Surface }, null, SKShaderTileMode.Clamp);
        paint.Shader = gradient;
        canvas.DrawRect(0, 0, Width, Height, paint);
        paint.Shader = null;
        paint.Color = palette.Accent.WithAlpha(24);
        canvas.DrawCircle(1150, 20, 280, paint);
        canvas.DrawCircle(1210, 80, 190, paint);
        paint.Color = palette.Accent;
        canvas.DrawRoundRect(60, 48, 42, 6, 3, 3, paint);
        DrawText(canvas, (snapshot.Title ?? "PRESENTATION").ToUpperInvariant(), SKRect.Create(116, 33, 950, 35), 16, palette.Muted, _bold);
        PresentationSlide? slide = snapshot.CurrentSlide;
        if (slide is null)
        {
            ResetAssets();
            DrawText(canvas, snapshot.Title ?? "Ideas, in motion.", SKRect.Create(90, 245, 1100, 150), 64, palette.Text, _bold);
            DrawText(canvas, "Ask your agent for a codebase walkthrough. Slides appear here as they are created.", SKRect.Create(90, 410, 1000, 110), 28, palette.Muted, _regular);
            canvas.Restore();
            return;
        }
        if (!ReferenceEquals(_slide, slide))
        {
            ResetAssets();
            _slide = slide;
            foreach (PresentationBlock block in slide.Blocks)
            {
                if (block.ImageData is not null && SKBitmap.Decode(block.ImageData) is SKBitmap bitmap)
                    _images.Add(block, bitmap);
            }
        }
        float titleProgress = reducedMotion ? 1 : (float)Math.Clamp(seconds / 0.65, 0, 1);
        canvas.Save();
        canvas.Translate(0, (1 - titleProgress) * 16);
        if (slide.Layout == "title")
        {
            DrawText(canvas, slide.Title, SKRect.Create(90, 225, 1100, 190), 72, palette.Text.WithAlpha((byte)(255 * titleProgress)), _bold);
            DrawText(canvas, slide.Text, SKRect.Create(94, 435, 1050, 165), 30, palette.Muted.WithAlpha((byte)(255 * titleProgress)), _regular);
        }
        else
        {
            DrawText(canvas, slide.Title, SKRect.Create(60, 84, 1160, 105), 44, palette.Text.WithAlpha((byte)(255 * titleProgress)), _bold);
            DrawText(canvas, slide.Text, SKRect.Create(62, 190, 1156, 54), 22, palette.Muted.WithAlpha((byte)(255 * titleProgress)), _regular);
        }
        canvas.Restore();
        SKRect[] boxes = Arrange(slide);
        for (int i = 0; i < boxes.Length; i++)
        {
            PresentationBlock block = slide.Blocks[i];
            float progress = Entrance(block, seconds, reducedMotion);
            if (progress <= 0) continue;
            SKRect box = boxes[i];
            if (slide.Layout == "flow" && i > 0)
            {
                paint.Color = palette.Accent.WithAlpha((byte)(255 * progress));
                paint.StrokeWidth = 3;
                float x = box.Left - 28;
                float y = box.MidY;
                canvas.DrawLine(x, y, x + 18, y, paint);
                canvas.DrawLine(x + 12, y - 6, x + 18, y, paint);
                canvas.DrawLine(x + 12, y + 6, x + 18, y, paint);
            }
            canvas.Save();
            if (block.Animation == "rise") canvas.Translate(0, (1 - progress) * 24);
            if (block.Animation == "zoom") canvas.Scale(0.92f + progress * 0.08f, 0.92f + progress * 0.08f, box.MidX, box.MidY);
            using SKPaint opacity = new() { Color = SKColors.White.WithAlpha((byte)(255 * progress)) };
            if (progress < 1) canvas.SaveLayer(opacity);
            else canvas.Save();
            paint.Color = hovered == i ? palette.Hover : palette.Surface;
            canvas.DrawRoundRect(box, 18, 18, paint);
            paint.Color = palette.Accent;
            canvas.DrawRoundRect(SKRect.Create(box.Left + 22, box.Top + 24, 5, 22), 2, 2, paint);
            DrawText(canvas, block.Title, SKRect.Create(box.Left + 40, box.Top + 20, box.Width - 60, 54), 23, palette.Text, _bold);
            SKRect body = SKRect.Create(box.Left + 24, box.Top + 82, box.Width - 48, box.Height - 120);
            canvas.Save();
            canvas.ClipRect(body);
            string bodyText = block.Text;
            if (block.Animation == "typewriter" && !reducedMotion)
            {
                int length = (int)(bodyText.Length * Math.Clamp((seconds - block.Delay) / 1.2, 0, 1));
                if (length > 0 && length < bodyText.Length && char.IsHighSurrogate(bodyText[length - 1])) length--;
                bodyText = bodyText[..length];
            }
            if (_images.TryGetValue(block, out SKBitmap? image))
            {
                float imageScale = Math.Min(body.Width / image.Width, body.Height / image.Height);
                SKRect target = SKRect.Create(body.MidX - image.Width * imageScale / 2, body.MidY - image.Height * imageScale / 2, image.Width * imageScale, image.Height * imageScale);
                canvas.DrawBitmap(image, target, new SKSamplingOptions(SKFilterMode.Linear));
            }
            else if (block.Kind == "code") DrawCode(canvas, block, bodyText, body, palette);
            else DrawText(canvas, bodyText, body, block.Kind == "metric" ? 56 : 24, palette.Text, block.Kind == "metric" ? _bold : _regular);
            canvas.Restore();
            string hint = block.TargetSlide is int targetSlide ? $"Explore slide {targetSlide}  →" : block.Detail.Length > 0 ? "Click to explore  +" : block.FilePath is not null ? "View excerpt / open source  ↗" : "View full text  +";
            DrawText(canvas, hint, SKRect.Create(box.Left + 24, box.Bottom - 31, box.Width - 48, 24), 14, palette.Accent, _regular);
            canvas.Restore();
            canvas.Restore();
        }
        DrawText(canvas, $"{snapshot.CurrentIndex + 1:00} / {snapshot.Slides.Count:00}", SKRect.Create(60, 674, 200, 26), 16, palette.Muted, _bold);
        DrawText(canvas, "Click a card to explore · Space to play / pause", SKRect.Create(755, 674, 465, 26), 16, palette.Muted, _regular);
        canvas.Restore();
    }

    private void DrawCode(SKCanvas canvas, PresentationBlock block, string text, SKRect box, Palette palette)
    {
        string[] lines = text.Split('\n');
        float size = Math.Min(20, box.Height / Math.Max(1, lines.Length) / 1.35f);
        size = Math.Max(11, size);
        using SKPaint paint = new() { IsAntialias = true };
        using SKFont font = new(_mono, size);
        for (int index = 0; index < lines.Length; index++)
        {
            float y = box.Top + index * size * 1.35f;
            if (y + size > box.Bottom) break;
            if (block.Line + index == block.HighlightLine)
            {
                paint.Color = palette.Accent.WithAlpha(35);
                canvas.DrawRoundRect(SKRect.Create(box.Left, y, box.Width, size * 1.35f), 3, 3, paint);
            }
            paint.Color = palette.Muted;
            canvas.DrawText((block.Line + index).ToString(), box.Left + 4, y + size, SKTextAlign.Left, font, paint);
            paint.Color = lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal) ? palette.Accent : palette.Text;
            string line = Ellipsize(lines[index], box.Width - 55, font);
            canvas.DrawText(line, box.Left + 55, y + size, SKTextAlign.Left, font, paint);
        }
    }

    private static string Ellipsize(string text, float width, SKFont font)
    {
        if (font.MeasureText(text) <= width) return text;
        int low = 0;
        int high = text.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (font.MeasureText(text[..middle] + "…") <= width) low = middle;
            else high = middle - 1;
        }
        if (low > 0 && char.IsHighSurrogate(text[low - 1])) low--;
        return text[..low] + "…";
    }

    private static void DrawText(SKCanvas canvas, string text, SKRect box, float size, SKColor color, SKTypeface typeface)
    {
        if (text.Length == 0 || box.Height <= 0) return;
        using SKFont font = new(typeface, size);
        using SKPaint paint = new() { IsAntialias = true, Color = color };
        List<string> lines = [];
        foreach (string paragraph in text.Replace("\r", "").Split('\n'))
        {
            string current = "";
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && font.MeasureText(candidate) > box.Width)
                {
                    lines.Add(current);
                    current = word;
                }
                else current = candidate;
            }
            lines.Add(current);
        }
        int maxLines = Math.Max(1, (int)(box.Height / (size * 1.25f)));
        canvas.Save();
        canvas.ClipRect(box);
        for (int i = 0; i < Math.Min(lines.Count, maxLines); i++)
        {
            string line = lines[i];
            if (i == maxLines - 1 && lines.Count > maxLines) line += " …";
            canvas.DrawText(Ellipsize(line, box.Width, font), box.Left, box.Top + size + i * size * 1.25f, SKTextAlign.Left, font, paint);
        }
        canvas.Restore();
    }

    public void ResetAssets()
    {
        foreach (SKBitmap bitmap in _images.Values) bitmap.Dispose();
        _images.Clear();
        _slide = null;
    }

    public void Dispose()
    {
        ResetAssets();
        _regular.Dispose();
        _bold.Dispose();
        _mono.Dispose();
    }

    private sealed record Palette(SKColor Background, SKColor Surface, SKColor Hover, SKColor Text, SKColor Muted, SKColor Accent)
    {
        public static Palette For(string theme) => theme switch
        {
            "paper" => new(SKColor.Parse("#F1F3F7"), SKColors.White, SKColor.Parse("#E8EEFF"), SKColor.Parse("#19243B"), SKColor.Parse("#52617A"), SKColor.Parse("#385FD6")),
            "ocean" => new(SKColor.Parse("#071F2B"), SKColor.Parse("#123746"), SKColor.Parse("#1A4959"), SKColor.Parse("#EFFBFF"), SKColor.Parse("#A8CAD6"), SKColor.Parse("#54DEC3")),
            _ => new(SKColor.Parse("#101322"), SKColor.Parse("#20263B"), SKColor.Parse("#2B3551"), SKColor.Parse("#F4F6FF"), SKColor.Parse("#AEBAD4"), SKColor.Parse("#9CAEFF"))
        };
    }
}
