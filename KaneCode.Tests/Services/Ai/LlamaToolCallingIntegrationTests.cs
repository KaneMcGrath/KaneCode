using System.Text;
using System.Text.Json;
using KaneCode.Services.Ai;
using KaneCode.Services.Ai.Tools;

namespace KaneCode.Tests.Services.Ai;

public sealed class LlamaToolCallingIntegrationTests
{
    // Opt in explicitly; these tests only contact the local llama-server.
    public sealed class LocalLlamaTheoryAttribute : TheoryAttribute
    {
        public LocalLlamaTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("KANECODE_TEST_LOCAL_LLAMA") != "1")
            {
                Skip = "Set KANECODE_TEST_LOCAL_LLAMA=1 with llama-server running at localhost:8080.";
            }
        }
    }

    [LocalLlamaTheory]
    [InlineData("v1chatcompletions", true)]
    [InlineData("v1chatcompletions", false)]
    [InlineData("v1completions", true)]
    [InlineData("v1completions", false)]
    [InlineData("messages", true)]
    [InlineData("messages", false)]
    public async Task ReadCallsIncludePathsAndContinueAfterToolResults(string providerId, bool stream)
    {
        AiProviderSettings settings = new()
        {
            Endpoint = "http://localhost:8080",
            SelectedModel = "default",
            Temperature = 0,
            MaxOutputTokens = 1024
        };
        IAiProvider provider = providerId switch
        {
            "v1chatcompletions" => new V1ChatCompletionsProvider(settings),
            "v1completions" => new V1CompletionsProvider(settings),
            _ => new AnthropicMessagesProvider(settings)
        };
        using IDisposable providerLifetime = (IDisposable)provider;
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
        AgentToolRegistry registry = new();
        registry.Register(new ReadFileTool(() => null));
        JsonElement tools = registry.SerializeToolDefinitions();
        List<AiChatMessage> messages =
        [
            new(AiChatRole.System, "Use tools to read the requested files, then report their contents. Do not invent file contents."),
            new(AiChatRole.User, "Read first.txt and second.txt and tell me the secret word in each.")
        ];
        Dictionary<int, AiStreamToolCall> calls = new();
        StringBuilder reasoning = new();
        StringBuilder content = new();
        await foreach (AiStreamToken token in provider.StreamCompletionAsync(messages, "default", tools, stream, timeout.Token))
        {
            if (token.ToolCall is AiStreamToolCall call)
                calls[call.Index] = call;
            else if (token.Type == AiStreamTokenType.Reasoning)
                reasoning.Append(token.Text);
            else if (token.Type == AiStreamTokenType.Content)
                content.Append(token.Text);
        }

        Assert.NotEmpty(calls);
        Assert.InRange(calls.Count, 1, 2);
        List<string> requestedPaths = [];
        List<AiToolCallRequest> requests = [];
        List<AiChatMessage> results = [];
        foreach (AiStreamToolCall call in calls.OrderBy(entry => entry.Key).Select(entry => entry.Value))
        {
            Assert.Equal("read", call.FunctionName);
            using JsonDocument arguments = JsonDocument.Parse(call.ArgumentsJson);
            JsonElement paths = arguments.RootElement.GetProperty("filePaths");
            Assert.NotEqual(0, paths.GetArrayLength());
            requestedPaths.AddRange(paths.EnumerateArray().Select(path => path.GetString()!));
            requests.Add(new(call.Id, call.FunctionName, call.ArgumentsJson));
            results.Add(new(AiChatRole.Tool, "first.txt: amber\nsecond.txt: violet") { ToolCallId = call.Id });
        }
        Assert.Equal(new[] { "first.txt", "second.txt" }, requestedPaths.OrderBy(path => path));
        messages.Add(new(AiChatRole.Assistant, content.ToString()) { ToolCalls = requests, ThinkingContent = reasoning.ToString() });
        messages.AddRange(results);
        StringBuilder answer = new();
        await foreach (AiStreamToken token in provider.StreamCompletionAsync(messages, "default", tools, stream, timeout.Token))
        {
            Assert.Null(token.ToolCall);
            if (token.Type == AiStreamTokenType.Content)
                answer.Append(token.Text);
        }
        Assert.Contains("amber", answer.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("violet", answer.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
