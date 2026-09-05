using System.Text.Json;

namespace KaneCode.Services.Ai.Tools;

/// <summary>
/// Agent tool that creates a new interactive presentation session.
/// Clears any existing presentation and starts fresh with the given title.
/// </summary>
internal sealed class PresentationNewTool : IAgentTool
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
            "type": "object",
            "properties": {
                "title": {
                    "type": "string",
                    "maxLength": 120,
                    "description": "The title of the presentation."
                },
                "theme": {
                    "type": "string",
                    "enum": ["midnight", "paper", "ocean"],
                    "description": "Coordinated stage colors. Default midnight."
                }
            },
            "required": ["title"]
        }
        """).RootElement.Clone();

    private readonly PresentationService _presentationService;

    public PresentationNewTool(PresentationService presentationService)
    {
        ArgumentNullException.ThrowIfNull(presentationService);
        _presentationService = presentationService;
    }

    public string Name => "presentation_new";

    public string Category => "Presentation";

    public string Description =>
        "Opens a dedicated, dockable Presentation panel for an animated codebase walkthrough. " +
        "Call this, then presentation_add_slide with title and preset content. " +
        "The user controls playback, scrubbing and interactive details. Any existing presentation is replaced.";

    public JsonElement ParametersSchema => Schema;

    public Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (arguments.ValueKind != JsonValueKind.Object) throw new ArgumentException("Presentation must be an object.");
            string title = PresentationAddSlideTool.ReadString(arguments, "title", 120);
            ArgumentException.ThrowIfNullOrWhiteSpace(title);
            string theme = PresentationAddSlideTool.ReadChoice(arguments, "theme", "midnight", "midnight", "paper", "ocean");
            _presentationService.NewPresentation(title, theme);
            return Task.FromResult(ToolCallResult.Ok($"Presentation created: \"{title}\". Add slides with presentation_add_slide. Start with a title, then flow/cards, code, and a recap."));
        }
        catch (ArgumentException ex)
        {
            return Task.FromResult(ToolCallResult.Fail(ex.Message));
        }
    }
}
