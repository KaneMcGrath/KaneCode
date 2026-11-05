namespace KaneCode.Services.Ai;

/// <summary>
/// Persisted configuration for a single AI provider instance.
/// API keys are stored encrypted on disk and decrypted at runtime.
/// </summary>
internal sealed class AiProviderSettings
{
    public string ReasoningLevelsOverride { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<string, string[]> DiscoveredReasoningLevels { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? ReasoningEffort { get; set; }

    public const int DefaultContextLength = 12000;
    public const int DefaultMaxOutputTokens = 8192;
    public const double DefaultTemperature = 0.6;
    public const double DefaultTopP = 0.95;
    public const int DefaultTopK = 20;
    public const double DefaultMinP = 0.0;
    public const double DefaultPresencePenalty = 0.0;
    public const double DefaultRepetitionPenalty = 1.0;

    /// <summary>
    /// Provider identifier (e.g. "v1completions", "v1chatcompletions").
    /// </summary>
    public string ProviderId { get; set; } = string.Empty;

    /// <summary>
    /// User-friendly label for this configuration (e.g. "My OpenAI Key").
    /// </summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>
    /// The API endpoint URL. This can be the service root, a <c>/v1</c> base URL,
    /// or a full <c>/v1/chat/completions</c> endpoint.
    /// </summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// The API key, stored as a Base64-encoded DPAPI-encrypted blob on disk.
    /// At runtime this property holds the plaintext value after decryption.
    /// This may be left empty for endpoints that do not require authentication.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// The selected model identifier (e.g. "gpt-4o", "gpt-4.1").
    /// </summary>
    public string SelectedModel { get; set; } = string.Empty;

    /// <summary>
    /// Whether this provider configuration is the currently active/default provider.
    /// Used to persist the active provider selection across application restarts.
    /// Only one provider should have this set to true at any time.
    /// </summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// Internal context window budget used by KaneCode when trimming outbound chat history.
    /// This value is not sent to the provider.
    /// </summary>
    public int? ContextLength { get; set; } = DefaultContextLength;

    /// <summary>
    /// Maximum number of tokens the provider may generate for a response.
    /// This is required by Anthropic-compatible Messages API providers.
    /// </summary>
    public int? MaxOutputTokens { get; set; }

    /// <summary>
    /// Optional sampling temperature for OpenAI-compatible providers.
    /// </summary>
    public double? Temperature { get; set; }

    /// <summary>
    /// Optional nucleus sampling value for OpenAI-compatible providers.
    /// </summary>
    public double? TopP { get; set; }

    /// <summary>
    /// Optional top-k sampling value for compatible providers.
    /// </summary>
    public int? TopK { get; set; }

    /// <summary>
    /// Optional minimum probability threshold for compatible providers.
    /// </summary>
    public double? MinP { get; set; }

    /// <summary>
    /// Optional presence penalty for OpenAI-compatible providers.
    /// </summary>
    public double? PresencePenalty { get; set; }

    /// <summary>
    /// Optional repetition penalty for compatible providers.
    /// </summary>
    public double? RepetitionPenalty { get; set; }
}
