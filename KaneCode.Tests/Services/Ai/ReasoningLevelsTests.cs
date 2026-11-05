using KaneCode.Services.Ai;
using System.Net;
using System.Net.Http;

namespace KaneCode.Tests.Services.Ai;

public class ReasoningLevelsTests
{
    [Theory]
    [InlineData("http://localhost:8080", "/props")]
    [InlineData("http://localhost:8080/v1", "/props")]
    [InlineData("http://localhost:8080/proxy/v1/chat/completions", "/proxy/props")]
    [InlineData("http://localhost:8080/v123/v1", "/v123/props")]
    public async Task SingleModelDiscoveryUsesPropsAndAuthentication(string endpoint, string propsPath)
    {
        AiProviderSettings settings = new AiProviderSettings { Endpoint = endpoint, ApiKey = "test-key" };
        using HttpClient client = new HttpClient(new PropsHandler(request =>
        {
            Assert.Equal(propsPath, request.RequestUri!.AbsolutePath);
            Assert.Empty(request.RequestUri.Query);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-key", request.Headers.Authorization?.Parameter);
            return """{"chat_template_caps":{"reasoning_effort_levels":["low","high"]}}""";
        }));

        await ReasoningLevels.DiscoverLlamaAsync(client, settings, ["custom-alias"], CancellationToken.None);

        Assert.Equal(new[] { "low", "high" }, ReasoningLevels.Resolve(settings, "custom-alias"));
    }

    [Fact]
    public async Task RouterDiscoveryQueriesEachModelAndPrioritizesSelection()
    {
        const string selectedModel = "Qwen/Qwen3.8-27B Q4_K_M";
        AiProviderSettings settings = new AiProviderSettings { Endpoint = "http://localhost:8080/v1", SelectedModel = selectedModel };
        List<string> queries = [];
        using HttpClient client = new HttpClient(new PropsHandler(request =>
        {
            Assert.Equal("/props", request.RequestUri!.AbsolutePath);
            queries.Add(request.RequestUri.Query);
            return queries.Count == 1
                ? """{"chat_template_caps":{"reasoning_effort_levels":["medium","high"]}}"""
                : """{"chat_template_caps":{"reasoning_effort_levels":[]}}""";
        }));

        await ReasoningLevels.DiscoverLlamaAsync(client, settings, ["qwen3-other", selectedModel], CancellationToken.None);

        Assert.Equal(new[] { "?model=" + Uri.EscapeDataString(selectedModel), "?model=qwen3-other" }, queries);
        Assert.Equal(new[] { "medium", "high" }, ReasoningLevels.Resolve(settings, selectedModel));
        Assert.Empty(ReasoningLevels.Resolve(settings, "qwen3-other"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"chat_template_caps\":null}")]
    [InlineData("{\"chat_template_caps\":{\"supports_reasoning_effort\":true}}")]
    [InlineData("not json")]
    public async Task MissingOrInvalidCapabilitiesDoNotInferLevels(string response)
    {
        AiProviderSettings settings = new AiProviderSettings { Endpoint = "http://localhost:8080/v1" };
        using HttpClient client = new HttpClient(new PropsHandler(_ => response));

        await ReasoningLevels.DiscoverLlamaAsync(client, settings, ["qwen3.8-27B"], CancellationToken.None);

        Assert.Empty(settings.DiscoveredReasoningLevels);
        Assert.Empty(ReasoningLevels.Resolve(settings, "qwen3.8-27B"));
    }

    [Fact]
    public async Task DiscoveryPropagatesCallerCancellation()
    {
        AiProviderSettings settings = new AiProviderSettings { Endpoint = "http://localhost:8080/v1" };
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        using HttpClient client = new HttpClient(new PropsHandler(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReasoningLevels.DiscoverLlamaAsync(client, settings, ["custom"], cancellation.Token));
    }

    private sealed class PropsHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request)) });
        }
    }

    [Fact]
    public void ManualLevelsOverrideDiscovery()
    {
        AiProviderSettings settings = new AiProviderSettings { ReasoningLevelsOverride = " Low, medium,LOW, ,xhigh " };
        settings.DiscoveredReasoningLevels["custom"] = ["high"];
        Assert.Equal(new[] { "low", "medium", "xhigh" }, ReasoningLevels.Resolve(settings, "custom"));
    }

    [Fact]
    public void DiscoveredLevelsControlAvailability()
    {
        AiProviderSettings settings = new AiProviderSettings();
        settings.DiscoveredReasoningLevels["qwen3.8-27B"] = ["low", "medium", "xhigh"];
        Assert.Equal(new[] { "low", "medium", "xhigh" }, ReasoningLevels.Resolve(settings, "qwen3.8-27B"));
        settings.DiscoveredReasoningLevels["qwen3.8-27B"] = [];
        Assert.Empty(ReasoningLevels.Resolve(settings, "qwen3.8-27B"));
    }

    [Fact]
    public void OpenRouterMetadataControlsLevels()
    {
        AiProviderSettings settings = new AiProviderSettings { Endpoint = "https://openrouter.ai/api/v1" };
        ReasoningLevels.ReadModels(settings, """
            {"data":[{"id":"custom","reasoning":{"supported_efforts":["none","xhigh","low"],"mandatory":true}},{"id":"qwen3"}]}
            """);
        Assert.Equal(new[] { "xhigh", "low" }, ReasoningLevels.Resolve(settings, "custom"));
        Assert.Empty(ReasoningLevels.Resolve(settings, "qwen3"));
    }

    [Theory]
    [InlineData("qwen3.8-27B")]
    [InlineData("Qwen/Qwen3-32B")]
    [InlineData("unsloth/Qwen3.8-27B-Q4_K_M.gguf")]
    [InlineData("Qwen_Qwen3.8-27B")]
    [InlineData("DeepSeek-R1-Distill-Qwen-32B")]
    [InlineData("deepseek-ai/DeepSeek-V3.2")]
    [InlineData("deepseek-ai/DeepSeek-V4-Pro")]
    [InlineData("deepseek-reasoner")]
    [InlineData("gpt-5.4")]
    [InlineData("o3")]
    public void ModelNamesDoNotImplyEffortLevels(string model)
    {
        Assert.Empty(ReasoningLevels.Resolve(new AiProviderSettings(), model));
    }

    [Theory]
    [InlineData("Qwen2.5-Coder-32B")]
    [InlineData("llama-3.1-8b")]
    [InlineData("deepseek-coder")]
    [InlineData(null)]
    public void OtherModelsDoNotExposeEffortLevels(string? model)
    {
        Assert.Empty(ReasoningLevels.Resolve(null, model));
    }
}
