using SkiaSharp;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace KaneCode.Services.Ai;

/// <summary>Loads bounded, self-contained assets once, never from the animation loop.</summary>
internal static class PresentationAssets
{
    public static byte[] LoadImage(string path)
    {
        if (!SkiaBackend.EnsureLoaded()) throw new InvalidOperationException("The image rendering backend is unavailable.");
        if (new FileInfo(path).Length > 8 * 1024 * 1024)
            throw new ArgumentException("Images must be smaller than 8 MB.");
        using SKData data = SKData.Create(path);
        using SKCodec codec = SKCodec.Create(data) ?? throw new ArgumentException("Unsupported or invalid image file.");
        if ((long)codec.Info.Width * codec.Info.Height > 16_000_000)
            throw new ArgumentException("Images must contain at most 16 million pixels.");
        using SKBitmap bitmap = SKBitmap.Decode(codec) ?? throw new ArgumentException("Could not decode image.");
        float scale = Math.Min(1, Math.Min(1280f / bitmap.Width, 720f / bitmap.Height));
        using SKSurface surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale))));
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale(scale);
        surface.Canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    public static byte[] RenderSvg(string svg)
    {
        ValidateSvg(svg);
        using MemoryStream input = new(Encoding.UTF8.GetBytes(svg));
        Svg.SvgDocument document = Svg.SvgDocument.Open<Svg.SvgDocument>(input);
        System.Drawing.SizeF dimensions = document.GetDimensions();
        if (!float.IsFinite(dimensions.Width) || !float.IsFinite(dimensions.Height) || dimensions.Width <= 0 || dimensions.Height <= 0)
            throw new ArgumentException("SVG must have positive, finite width and height or a viewBox.");
        float scale = Math.Min(1280f / dimensions.Width, 720f / dimensions.Height);
        int width = Math.Max(1, (int)(dimensions.Width * scale));
        int height = Math.Max(1, (int)(dimensions.Height * scale));
        // Bound both dimensions and preserve aspect ratio before entering the SVG rasterizer.
        using System.Drawing.Bitmap bitmap = document.Draw(width, height)
            ?? throw new ArgumentException("SVG has no drawable content. Supply width, height and viewBox.");
        using MemoryStream output = new();
        bitmap.Save(output, System.Drawing.Imaging.ImageFormat.Png);
        return output.ToArray();
    }

    internal static void ValidateSvg(string svg)
    {
        if (string.IsNullOrWhiteSpace(svg) || svg.Length > 100000)
            throw new ArgumentException("SVG must contain 1-100000 characters.");
        using StringReader input = new(svg);
        using XmlReader reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 100000
        });
        XDocument document = XDocument.Load(reader);
        if (document.DescendantNodes().OfType<XProcessingInstruction>().Any())
            throw new ArgumentException("SVG processing instructions and external stylesheets are not supported.");
        HashSet<string> allowed = new(StringComparer.Ordinal)
        {
            "svg", "g", "defs", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
            "text", "tspan", "title", "desc", "linearGradient", "radialGradient", "stop", "clipPath"
        };
        if (document.Root?.Name.LocalName != "svg") throw new ArgumentException("Expected an SVG root element.");
        Dictionary<string, XElement> identifiers = new(StringComparer.Ordinal);
        foreach (XElement element in document.Root.DescendantsAndSelf())
        {
            if (element.Attribute("id") is XAttribute id && !identifiers.TryAdd(id.Value, element))
                throw new ArgumentException("SVG element IDs must be unique.");
        }
        int elements = 0;
        foreach (XElement element in document.Root.DescendantsAndSelf())
        {
            if (++elements > 1000 || element.Ancestors().Take(33).Count() > 32 || !allowed.Contains(element.Name.LocalName))
                throw new ArgumentException("SVG supports up to 1000 static shape, text and gradient elements; scripts, images, styles and external resources are not supported.");
            foreach (XAttribute attribute in element.Attributes())
            {
                string name = attribute.Name.LocalName;
                string value = attribute.Value;
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name is "href" or "src" or "style" or "base"
                    || value.Contains("url", StringComparison.OrdinalIgnoreCase) && !System.Text.RegularExpressions.Regex.IsMatch(value, @"^url\(#[a-zA-Z0-9_-]+\)$"))
                    throw new ArgumentException("SVG must be self-contained. Use presentation block animations and direct fill/stroke attributes.");
                if (value.StartsWith("url(#", StringComparison.Ordinal))
                {
                    string identifier = value[5..^1];
                    if (!identifiers.TryGetValue(identifier, out XElement? target))
                        throw new ArgumentException($"SVG reference does not exist: {identifier}");
                    bool gradient = name is "fill" or "stroke" && target.Name.LocalName is "linearGradient" or "radialGradient";
                    bool clipping = name == "clip-path" && target.Name.LocalName == "clipPath"
                        && !element.AncestorsAndSelf().Any(ancestor => ancestor.Name.LocalName == "clipPath");
                    if (!gradient && !clipping)
                        throw new ArgumentException("SVG references must be fills/strokes to gradients or non-recursive clip paths.");
                }
            }
        }
    }
}
