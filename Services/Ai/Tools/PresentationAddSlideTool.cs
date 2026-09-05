using System.IO;
using System.Text.Json;

namespace KaneCode.Services.Ai.Tools;

/// <summary>Compiles a small declarative slide into a self-contained scene before publishing it.</summary>
internal sealed class PresentationAddSlideTool : IAgentTool
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "maxLength": 120, "description": "Short slide headline." },
            "text": { "type": "string", "maxLength": 600, "description": "Optional subtitle or explanation. Plain text." },
            "layout": { "type": "string", "enum": ["title", "cards", "flow", "compare", "code", "media"], "description": "Automatic composition. title: headline only; cards: 1-6 concepts; flow: 2-4 connected steps; compare: 2 sides; code: one excerpt; media: one image/SVG. Inferred when omitted." },
            "duration": { "type": "number", "minimum": 3, "maximum": 120, "description": "Seconds during playback; default 10. User can always pause, seek and replay." },
            "file": { "type": "string", "description": "Shortcut: project file to capture as a code block. Do not combine with blocks." },
            "searchString": { "type": "string", "description": "Exact text to locate in file. Matching line is highlighted. Fails with a useful error if absent." },
            "blocks": {
              "type": "array", "maxItems": 6,
              "items": {
                "type": "object",
                "properties": {
                  "kind": { "type": "string", "enum": ["text", "code", "image", "svg", "metric"], "description": "Default text. metric shows a large value from text. image uses a project file; svg uses inline SVG text." },
                  "title": { "type": "string", "maxLength": 80 },
                  "text": { "type": "string", "maxLength": 100000, "description": "Body or inline code (up to 2000 characters), metric value (24), or inline SVG (100000)." },
                  "detail": { "type": "string", "maxLength": 4000, "description": "Optional explanation revealed when clicked. Also available in the accessible transcript." },
                  "file": { "type": "string", "description": "Project-local source or image file. Source is captured now; Open source is an explicit user action." },
                  "searchString": { "type": "string" },
                  "startLine": { "type": "integer", "minimum": 1, "description": "First source line, default 1, or centered around searchString." },
                  "lineCount": { "type": "integer", "minimum": 1, "maximum": 18, "description": "Source lines to capture, default 12." },
                  "animation": { "type": "string", "enum": ["rise", "fade", "zoom", "typewriter", "none"], "description": "Default rise, staggered automatically." },
                  "delay": { "type": "number", "minimum": 0, "maximum": 110, "description": "Seconds before entrance. Default stagger is 0.7 seconds per block." },
                  "targetSlide": { "type": "integer", "minimum": 1, "maximum": 100, "description": "Optional click-to-jump destination (1-based). May refer to a slide added later." }
                },
                "additionalProperties": false
              }
            }
          },
          "required": ["title"],
          "additionalProperties": false
        }
        """).RootElement.Clone();

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "bin", "obj", "node_modules", "packages"
    };
    private readonly PresentationService _service;
    private readonly Func<string?> _projectRootProvider;

    public PresentationAddSlideTool(PresentationService presentationService, Func<string?> projectRootProvider)
    {
        _service = presentationService;
        _projectRootProvider = projectRootProvider;
    }

    public string Name => "presentation_add_slide";
    public string Category => "Presentation";
    public string Description =>
        "Adds an animated slide to the dedicated Presentation panel. Call presentation_new first. " +
        "Choose a preset and supply content; layout, colors, sizing and motion are automatic. " +
        "Examples: {title:'Architecture',layout:'flow',blocks:[{title:'UI',text:'Accepts input'},{title:'Service',text:'Runs work'}]}; " +
        "{title:'Entry point',file:'Program.cs',searchString:'Main'}. " +
        "Use detail for click-to-reveal explanations, targetSlide for branches. No scripting needed.";
    public JsonElement ParametersSchema => Schema;

    public async Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        PresentationSnapshot snapshot = _service.Snapshot;
        if (snapshot.Title is null)
            return ToolCallResult.Fail("No active presentation. Call presentation_new first.");
        try
        {
            // Decoding assets and reading source must not block the WPF dispatcher.
            PresentationSlide slide = await Task.Run(() => BuildSlide(arguments, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            int number = _service.AddSlide(slide, snapshot.SessionId);
            return ToolCallResult.Ok($"Slide {number} added: {slide.Title} ({slide.Layout}, {slide.Duration:0.#}s).");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or NotSupportedException or System.Xml.XmlException
            or System.Runtime.InteropServices.ExternalException or FormatException)
        {
            return ToolCallResult.Fail(ex.Message);
        }
    }

    internal PresentationSlide BuildSlide(JsonElement arguments, CancellationToken cancellationToken)
    {
        if (arguments.ValueKind != JsonValueKind.Object) throw new ArgumentException("Slide must be an object.");
        string text = ReadString(arguments, "text", 600);
        string title = ReadString(arguments, "title", 120);
        // Accept the previous file/searchString/text call shape for existing conversations.
        if (title.Length == 0) title = text.Length > 80 ? text[..77] + "..." : text;
        if (title.Length == 0) throw new ArgumentException("Provide a title.");
        double duration = ReadNumber(arguments, "duration", 10, 3, 120);
        List<PresentationBlock> blocks = [];
        if (arguments.TryGetProperty("blocks", out JsonElement blockArray))
        {
            if (blockArray.ValueKind != JsonValueKind.Array || blockArray.GetArrayLength() > 6)
                throw new ArgumentException("blocks must be an array with at most 6 items.");
            if (ReadString(arguments, "file").Length > 0)
                throw new ArgumentException("Use either file or blocks, not both.");
            foreach (JsonElement block in blockArray.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                blocks.Add(BuildBlock(block, blocks.Count, cancellationToken));
            }
        }
        else if (ReadString(arguments, "file").Length > 0)
        {
            blocks.Add(BuildBlock(arguments, 0, cancellationToken, "code"));
        }
        string defaultLayout = blocks.Count == 0 ? "title"
            : blocks.Count == 1 && blocks[0].Kind == "code" ? "code"
            : blocks.Count == 1 && blocks[0].ImageData is not null ? "media" : "cards";
        string layout = ReadChoice(arguments, "layout", defaultLayout, "title", "cards", "flow", "compare", "code", "media");
        bool valid = layout switch
        {
            "title" => blocks.Count == 0,
            "compare" => blocks.Count == 2,
            "flow" => blocks.Count is >= 2 and <= 4,
            "code" => blocks.Count == 1 && blocks[0].Kind == "code",
            "media" => blocks.Count == 1 && blocks[0].ImageData is not null,
            _ => blocks.Count is >= 1 and <= 6
        };
        if (!valid) throw new ArgumentException($"Content does not fit layout '{layout}'. Use title with no blocks, compare with 2, flow with 2-4, code/media with one matching block, or cards with 1-6.");
        if (blocks.Any(block => block.Delay + 1.2 > duration))
            throw new ArgumentException("Every block must finish entering before duration. Increase duration or reduce delay.");
        return new PresentationSlide { Title = title, Text = text, Layout = layout, Duration = duration, Blocks = blocks.AsReadOnly() };
    }

    private PresentationBlock BuildBlock(JsonElement input, int index, CancellationToken cancellationToken, string? forcedKind = null)
    {
        if (input.ValueKind != JsonValueKind.Object) throw new ArgumentException("Each block must be an object.");
        string kind = forcedKind ?? ReadChoice(input, "kind", "text", "text", "code", "image", "svg", "metric");
        string title = ReadString(input, "title", forcedKind is null ? 80 : 120);
        string text = ReadString(input, "text", kind == "svg" ? 100000 : 2000);
        string file = ReadString(input, "file");
        string? resolvedPath = null;
        byte[]? imageData = null;
        int firstLine = ReadInteger(input, "startLine", 1, 1, int.MaxValue);
        int highlightLine = 0;
        if (kind == "code" && file.Length > 0)
        {
            resolvedPath = ResolveFile(file);
            if (new FileInfo(resolvedPath).Length > 2 * 1024 * 1024)
                throw new ArgumentException("Source files must be smaller than 2 MB.");
            string[] lines = File.ReadAllLines(resolvedPath);
            cancellationToken.ThrowIfCancellationRequested();
            string search = ReadString(input, "searchString");
            int count = ReadInteger(input, "lineCount", 12, 1, 18);
            if (search.Length > 0)
            {
                int match = Array.FindIndex(lines, line => line.Contains(search, StringComparison.OrdinalIgnoreCase));
                if (match < 0) throw new ArgumentException($"Search text not found in {file}: {search}. Read the file and use an existing string or startLine.");
                highlightLine = match + 1;
                if (!input.TryGetProperty("startLine", out _)) firstLine = Math.Max(1, highlightLine - count / 3);
            }
            if (firstLine > lines.Length) throw new ArgumentException($"startLine is past the end of {file} ({lines.Length} lines).");
            if (highlightLine > 0 && (highlightLine < firstLine || (long)highlightLine >= (long)firstLine + count))
                throw new ArgumentException("The search match is outside the requested excerpt. Omit startLine to center the excerpt on the match.");
            text = string.Join("\n", lines.Skip(firstLine - 1).Take(count).Select(line => line.Replace("\t", "    ")));
            if (text.Length > 20000) throw new ArgumentException("The source excerpt is too large. Choose fewer lines or a smaller excerpt.");
            if (title.Length == 0) title = Path.GetFileName(resolvedPath);
        }
        else if (kind == "image")
        {
            if (file.Length == 0) throw new ArgumentException("An image block requires a project-local file.");
            imageData = PresentationAssets.LoadImage(ResolveFile(file));
            if (title.Length == 0) title = Path.GetFileName(file);
        }
        else if (kind == "svg")
        {
            imageData = PresentationAssets.RenderSvg(text);
            text = "";
        }
        else if (file.Length > 0)
        {
            throw new ArgumentException("file is supported only for code and image blocks.");
        }
        if (kind == "code" && file.Length == 0 && text.Split('\n').Length > 18)
            throw new ArgumentException("Inline code must contain at most 18 lines.");
        if (kind == "metric" && text.Length > 24) throw new ArgumentException("Metric text must be at most 24 characters.");
        if (imageData is null && text.Length == 0 && title.Length == 0)
            throw new ArgumentException("A block needs title or text.");
        return new PresentationBlock
        {
            Kind = kind, Title = title, Text = text,
            Detail = ReadString(input, "detail", 4000),
            Animation = ReadChoice(input, "animation", "rise", "rise", "fade", "zoom", "typewriter", "none"),
            Delay = ReadNumber(input, "delay", 0.5 + index * 0.7, 0, 110),
            TargetSlide = input.TryGetProperty("targetSlide", out _) ? ReadInteger(input, "targetSlide", 1, 1, 100) : null,
            FilePath = resolvedPath, Line = firstLine, HighlightLine = highlightLine, ImageData = imageData
        };
    }

    private string ResolveFile(string file)
    {
        string path = AgentToolPathResolver.ResolveFilePathOrFileName(_projectRootProvider, file, SkippedDirectories);
        string root = Path.TrimEndingDirectorySeparator(AgentToolPathResolver.GetProjectRootDirectory(_projectRootProvider));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Presentation assets must stay inside the loaded project.");
        if (!File.Exists(path)) throw new FileNotFoundException($"File not found: {file}");
        // Reject junctions/symlinks so project-local names cannot load external content.
        for (FileSystemInfo? entry = new FileInfo(path); entry is not null; entry = entry is FileInfo info ? info.Directory : ((DirectoryInfo)entry).Parent)
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Presentation assets cannot use symbolic links or junctions.");
            if (string.Equals(entry.FullName, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return path;
    }

    internal static string ReadString(JsonElement input, string name, int maxLength = 4096)
    {
        if (!input.TryGetProperty(name, out JsonElement value)) return "";
        if (value.ValueKind != JsonValueKind.String) throw new ArgumentException($"{name} must be a string.");
        string result = value.GetString()!.Trim();
        if (result.Length > maxLength) throw new ArgumentException($"{name} must be at most {maxLength} characters.");
        return result;
    }

    internal static string ReadChoice(JsonElement input, string name, string fallback, params string[] choices)
    {
        string value = ReadString(input, name);
        if (value.Length == 0) return fallback;
        if (!choices.Contains(value)) throw new ArgumentException($"{name} must be one of: {string.Join(", ", choices)}.");
        return value;
    }

    private static double ReadNumber(JsonElement input, string name, double fallback, double min, double max)
    {
        if (!input.TryGetProperty(name, out JsonElement value)) return fallback;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double result)
            || !double.IsFinite(result) || result < min || result > max)
            throw new ArgumentException($"{name} must be between {min} and {max}.");
        return result;
    }

    private static int ReadInteger(JsonElement input, string name, int fallback, int min, int max)
    {
        double value = ReadNumber(input, name, fallback, min, max);
        if (value != Math.Truncate(value)) throw new ArgumentException($"{name} must be an integer.");
        return (int)value;
    }
}
