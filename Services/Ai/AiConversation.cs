using KaneCode.Models;

namespace KaneCode.Services.Ai;

/// <summary>
/// Represents an AI chat conversation and its attached context.
/// </summary>
internal sealed class AiConversation
{
    /// <summary>A new chat is a draft until its first user prompt is submitted.</summary>
    public bool IsDraft { get; set; }
    public string Title { get; set; } = "New conversation";

    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool ProjectContextInjected { get; set; }

    /// <summary>
    /// Per-conversation set of enabled tool names. When null, all tools
    /// allowed by the active mode are available. When non-null, only the
    /// listed tool names are enabled for this conversation.
    /// </summary>
    public HashSet<string>? EnabledTools { get; set; }

    /// <summary>
    /// Custom system prompt override. When set, this is used instead of
    /// the active mode's <see cref="IAiChatMode.BuildSystemPrompt"/>.
    /// Cleared when the user switches to a preset mode.
    /// </summary>
    public string? SystemPrompt { get; set; }

    /// <summary>
    /// The ID of the last non-Custom mode selected, so we can detect
    /// when the user re-selects a preset to reset tools and prompt.
    /// </summary>
    public string? BaseModeId { get; set; }

    /// <summary>Mode selected for this conversation, including custom modes.</summary>
    public string? ModeId { get; set; }

    public string? CurrentProviderId { get; set; }

    public string? CurrentProviderLabel { get; set; }

    public string? CurrentModelId { get; set; }

    /// <summary>Providers and models that have produced messages in this conversation.</summary>
    public List<AiConversationModelUse> ModelUses { get; } = [];

    public string HistorySummary => $"{UpdatedUtc.ToLocalTime():g}  ·  {Messages.Count} messages" +
        (ModelUses.Count == 0 ? string.Empty : $"  ·  {ModelUses[^1].ProviderName} / {ModelUses[^1].ModelId}");

    public List<AiChatMessage> Messages { get; } = [];

    public List<AiChatReference> References { get; } = [];

    public AiConversation ForkBefore(AiChatMessage target, string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        // Records with identical prompts can occur at different points in the same chat.
        int index = Messages.FindIndex(message => ReferenceEquals(message, target));
        if (index < 0 || target.Role != AiChatRole.User)
        {
            throw new ArgumentException("Select a user message from this conversation.", nameof(target));
        }

        AiConversation fork = new()
        {
            Title = $"Fork: {title}",
            ProjectContextInjected = ProjectContextInjected,
            EnabledTools = EnabledTools is null ? null : new HashSet<string>(EnabledTools, EnabledTools.Comparer),
            SystemPrompt = SystemPrompt,
            BaseModeId = BaseModeId,
            ModeId = ModeId,
            CurrentProviderId = CurrentProviderId,
            CurrentProviderLabel = CurrentProviderLabel,
            CurrentModelId = CurrentModelId
        };
        fork.Messages.AddRange(Messages.Take(index));
        fork.ModelUses.AddRange(target.PriorModelUses);
        fork.References.AddRange(target.References);
        return fork;
    }
}

internal sealed record AiConversationModelUse(string ProviderId, string ProviderName, string ModelId, string? ProviderLabel = null);
