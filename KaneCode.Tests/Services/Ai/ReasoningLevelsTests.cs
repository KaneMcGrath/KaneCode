using KaneCode.Services.Ai;

namespace KaneCode.Tests.Services.Ai;

public class ReasoningLevelsTests
{
    [Fact]
    public void ManualLevelsOverrideDiscovery()
    {
        AiProviderSettings settings = new AiProviderSettings { ReasoningLevelsOverride = " Low, medium,LOW, ,xhigh " };
        settings.DiscoveredReasoningLevels["custom"] = ["high"];
        Assert.Equal(new[] { "low", "medium", "xhigh" }, ReasoningLevels.Resolve(settings, "custom"));
    }

    [Fact]
    public void DiscoveredLevelsOverrideNameMatching()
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
    public void ReasoningFamiliesExposeEffortLevels(string model)
    {
        Assert.Equal(new[] { "low", "medium", "high", "xhigh" }, ReasoningLevels.ForModel(model));
    }

    [Theory]
    [InlineData("Qwen2.5-Coder-32B")]
    [InlineData("llama-3.1-8b")]
    [InlineData("deepseek-coder")]
    [InlineData(null)]
    public void OtherModelsDoNotExposeEffortLevels(string? model)
    {
        Assert.Empty(ReasoningLevels.ForModel(model));
    }
}
