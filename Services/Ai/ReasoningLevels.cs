namespace KaneCode.Services.Ai;
internal static class ReasoningLevels
{
    internal static string[] Resolve(AiProviderSettings? settings, string? model)
    {
        if (!string.IsNullOrWhiteSpace(settings?.ReasoningLevelsOverride))
            return settings.ReasoningLevelsOverride.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(value => value.ToLowerInvariant()).Where(value => value != "default").Distinct().ToArray();
        if (settings is not null && settings.DiscoveredReasoningLevels.TryGetValue(model ?? "", out string[]? levels)) return levels;
        return ForModel(model);
    }

    internal static bool IsOpenRouter(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) && uri.Host.Equals("openrouter.ai", StringComparison.OrdinalIgnoreCase);

    internal static void ReadModels(AiProviderSettings settings, string json)
    {
        if (!IsOpenRouter(settings.Endpoint)) return;
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("data", out System.Text.Json.JsonElement data) || data.ValueKind != System.Text.Json.JsonValueKind.Array) return;
        settings.DiscoveredReasoningLevels.Clear();
        foreach (System.Text.Json.JsonElement model in data.EnumerateArray())
        {
            if (!model.TryGetProperty("id", out System.Text.Json.JsonElement id)) continue;
            string[] levels = [];
            if (model.TryGetProperty("reasoning", out System.Text.Json.JsonElement reasoning) && reasoning.ValueKind == System.Text.Json.JsonValueKind.Object &&
                reasoning.TryGetProperty("supported_efforts", out System.Text.Json.JsonElement efforts))
            {
                levels = efforts.ValueKind == System.Text.Json.JsonValueKind.Null
                    ? ["none", "minimal", "low", "medium", "high", "xhigh", "max"]
                    : efforts.ValueKind == System.Text.Json.JsonValueKind.Array
                        ? efforts.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => e.GetString()!).ToArray() : [];
                if (reasoning.TryGetProperty("mandatory", out System.Text.Json.JsonElement mandatory) && mandatory.ValueKind == System.Text.Json.JsonValueKind.True)
                    levels = levels.Where(level => level != "none").ToArray();
            }
            settings.DiscoveredReasoningLevels[id.GetString() ?? ""] = levels;
        }
    }

    internal static async Task DiscoverLlamaAsync(System.Net.Http.HttpClient client, AiProviderSettings settings, IReadOnlyList<string> models, CancellationToken cancellationToken)
    {
        // The props endpoint is optional; ordinary OpenAI-compatible servers may return 404.
        if (IsOpenRouter(settings.Endpoint)) return;
        string endpoint = settings.Endpoint.Contains("://") ? settings.Endpoint : "http://" + settings.Endpoint;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri)) return;
        string path = uri.AbsolutePath.TrimEnd('/');
        int versionIndex = path.IndexOf("/v1", StringComparison.OrdinalIgnoreCase);
        if (versionIndex >= 0) path = path[..versionIndex];
        Uri propsUri = new UriBuilder(uri) { Path = path + "/props", Query = "", Fragment = "" }.Uri;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using System.Net.Http.HttpRequestMessage request = new(System.Net.Http.HttpMethod.Get, propsUri);
            if (!string.IsNullOrWhiteSpace(settings.ApiKey)) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", settings.ApiKey);
            using System.Net.Http.HttpResponseMessage response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;
            using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("chat_template_caps", out System.Text.Json.JsonElement caps)) return;
            if (!caps.TryGetProperty("reasoning_effort_levels", out System.Text.Json.JsonElement efforts) || efforts.ValueKind != System.Text.Json.JsonValueKind.Array) return;
            string[] levels = efforts.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => e.GetString()!).ToArray();
            // /props describes the loaded model, not every model in a router's catalog.
            if (models.Count == 1) settings.DiscoveredReasoningLevels[models[0]] = levels;
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or System.Text.Json.JsonException or OperationCanceledException) { }
    }

    internal static string[] ForModel(string? model)
    {
        string name = (model ?? "").Split('/').Last().ToLowerInvariant();
        // Local servers commonly advertise repository names or quantized GGUF filenames.
        string normalizedName = name.Replace("_", "-").Replace("qwen-", "qwen");
        if (normalizedName.Contains("qwen3") || normalizedName.Contains("qwq") ||
            normalizedName.Contains("deepseek-r1") || normalizedName.Contains("deepseek-v3") ||
            normalizedName.Contains("deepseek-v4") || normalizedName == "deepseek-reasoner")
        {
            return ["low", "medium", "high", "xhigh"];
        }
        if (name.Contains("pro") || name.StartsWith("o1-mini") || name.StartsWith("o1-preview")) return [];
        if (name.StartsWith("gpt-5.2") || name.StartsWith("gpt-5.3") || name.StartsWith("gpt-5.4")) return ["none", "low", "medium", "high", "xhigh"];
        if (name.StartsWith("gpt-5.1")) return ["none", "low", "medium", "high"];
        if (name.StartsWith("gpt-5")) return ["minimal", "low", "medium", "high"];
        if (name.StartsWith("o1") || name.StartsWith("o3") || name.StartsWith("o4")) return ["low", "medium", "high"];
        return [];
    }
}
