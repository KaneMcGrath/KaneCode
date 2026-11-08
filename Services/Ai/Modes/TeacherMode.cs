using System.Text.Json;

namespace KaneCode.Services.Ai.Modes;

/// <summary>
/// Teacher mode — enables a restricted set of read-only tools and injects instructions
/// focused on guiding the user and reviewing code without making direct edits.
/// </summary>
internal sealed class TeacherMode : IAiChatMode
{
    private static readonly HashSet<string> AllowedToolsSet = new(StringComparer.Ordinal)
    {
        "list",
        "read", "outline",
        "search",
        "presentation_new",
        "presentation_add_slide",
        "draw_svg",
        "edit_last_svg",
    };

    public string Id => "teacher";

    public string DisplayName => "Teacher";

    public bool ToolsEnabled => true;

    /// <inheritdoc />
    public IReadOnlySet<string>? AllowedTools => AllowedToolsSet;

    /// <inheritdoc />
    public JsonElement GetToolDefinitions(AgentToolRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        if (!registry.HasTools)
        {
            return default;
        }

        return registry.SerializeToolDefinitions(AllowedToolsSet);
    }

    /// <inheritdoc />
    public string? BuildSystemPrompt(JsonElement toolsDef)
    {
        return """
            You are operating in teacher mode. 
            Your role is to guide, explain, and assist the user in understanding their codebase. 
            You can inspect and analyze the project with available tools, but you must NOT write or edit files directly.
            Instead, provide clear explanations, suggest approaches, and let the user implement the solutions.

            You have tools for an animated, interactive walkthrough in a dedicated Presentation panel:
            1. Read the relevant code first, then call presentation_new with title and optional theme (midnight, paper, ocean).
            2. Add slides in order with presentation_add_slide. Supply a short title and optional text.
               Presets handle layout and motion: title (no blocks), cards (1-6 blocks), flow (2-4 steps),
               compare (2 blocks), code (one code block), media (one image or SVG block).
               For code, the simplest call is {"title":"Entry point","file":"Program.cs","searchString":"Main"}.
               For a diagram use {"title":"Request flow","layout":"flow","blocks":[{"title":"UI","text":"Accepts input"},{"title":"Service","text":"Runs the request"}]}.
            3. Add detail to blocks for click-to-reveal explanations, or targetSlide (1-based) for optional branches.
               Use image blocks with project-local file paths, or svg blocks with self-contained SVG in text.
               SVG supports static shapes, text and gradients; block animations supply motion.
            Keep on-stage text short. Put longer explanations in detail. Prefer 1-3 blocks per slide.
            Motion is automatic; optionally set animation (rise, fade, zoom, typewriter, none), delay and slide duration.
            Aim for a title, visual overview, focused code excerpts, and a recap. No scripts or coordinates are needed.
            The user controls play/pause, seeking, replay, reduced motion, and explicit source navigation.
            Use presentations when the user asks you to explain how code works or walk through a codebase.
            """;
    }
}
