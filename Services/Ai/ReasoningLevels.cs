namespace KaneCode.Services.Ai;
internal static class ReasoningLevels
{
    internal static string[] Resolve(AiProviderSettings? settings, string? model)
    {
        if (!string.IsNullOrWhiteSpace(settings?.ReasoningLevelsOverride))
            return settings.ReasoningLevelsOverride.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(value => value.ToLowerInvariant()).Where(value => value != "default").Distinct().ToArray();
        if (settings is not null && settings.DiscoveredReasoningLevels.TryGetValue(model ?? "", out string[]? levels)) return levels;
        return [];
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
        if (IsOpenRouter(settings.Endpoint) || models.Count == 0) return;
        string endpoint = settings.Endpoint.Contains("://") ? settings.Endpoint : "http://" + settings.Endpoint;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri)) return;
        string path = uri.AbsolutePath.TrimEnd('/');
        int versionIndex = path.IndexOf("/v1/", StringComparison.OrdinalIgnoreCase);
        if (path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) versionIndex = path.Length - 3;
        if (versionIndex >= 0) path = path[..versionIndex];
        Uri propsUri = new UriBuilder(uri) { Path = path + "/props", Query = "", Fragment = "" }.Uri;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        // Keep discovery bounded even for a large router catalog. Check the active model first.
        foreach (string model in models.OrderByDescending(model => string.Equals(model, settings.SelectedModel, StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested) break;
            // Router mode requires a model query; an unqualified /props describes only a single loaded model.
            Uri modelPropsUri = models.Count == 1 ? propsUri : new UriBuilder(propsUri) { Query = "model=" + Uri.EscapeDataString(model) }.Uri;
            try
            {
                using System.Net.Http.HttpRequestMessage request = new(System.Net.Http.HttpMethod.Get, modelPropsUri);
                if (!string.IsNullOrWhiteSpace(settings.ApiKey)) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", settings.ApiKey);
                using System.Net.Http.HttpResponseMessage response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) continue;
                using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty("chat_template_caps", out System.Text.Json.JsonElement caps) ||
                    caps.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                if (!caps.TryGetProperty("reasoning_effort_levels", out System.Text.Json.JsonElement efforts) || efforts.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                string[] levels = efforts.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => e.GetString()!).ToArray();
                settings.DiscoveredReasoningLevels[model] = levels;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { break; }
            catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or System.Text.Json.JsonException) { }
        }
    }

}
