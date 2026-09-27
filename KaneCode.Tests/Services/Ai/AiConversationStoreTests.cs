using KaneCode.Models;
using KaneCode.Services.Ai;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KaneCode.Tests.Services.Ai;

public sealed class AiConversationStoreTests : IDisposable
{
    private readonly string _projectKey = Path.Combine(Path.GetTempPath(), $"conversation-store-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        AiConversationStore.Clear(_projectKey);
        string legacyPath = GetLegacyHistoryFilePath(_projectKey);
        if (File.Exists(legacyPath))
        {
            File.Delete(legacyPath);
        }
        if (Directory.Exists(_projectKey))
        {
            Directory.Delete(_projectKey, true);
        }
    }

    [Fact]
    public void WhenSavingConversationStateThenMessagesAndReferencesRoundTrip()
    {
        AiConversation conversation = new()
        {
            Title = "Investigate build failures",
            ProjectContextInjected = true
        };
        conversation.Messages.Add(new AiChatMessage(AiChatRole.System, "Project context"));
        conversation.Messages.Add(new AiChatMessage(AiChatRole.User, "Please inspect Program.cs")
        {
            RequestContent = "[File: Program.cs]\nclass Program { }\n\nPlease inspect Program.cs"
        });
        conversation.References.Add(new AiChatReference(AiReferenceKind.File, @"K:\Project\Program.cs")
        {
            Content = "class Program { }"
        });

        AiConversationState state = new()
        {
            ActiveConversationId = conversation.Id
        };
        state.Conversations.Add(conversation);

        AiConversationStore.SaveState(_projectKey, state);
        Assert.True(File.Exists(GetConversationFilePath(_projectKey, 1)));
        Assert.True(File.Exists(GetStateFilePath(_projectKey)));

        AiConversationState loadedState = AiConversationStore.LoadState(_projectKey);

        Assert.Equal(conversation.Id, loadedState.ActiveConversationId);
        Assert.Single(loadedState.Conversations);
        Assert.Equal("Investigate build failures", loadedState.Conversations[0].Title);
        Assert.True(loadedState.Conversations[0].ProjectContextInjected);
        Assert.Equal(2, loadedState.Conversations[0].Messages.Count);
        Assert.StartsWith("[File: Program.cs]", loadedState.Conversations[0].Messages[1].RequestContent);
        Assert.Single(loadedState.Conversations[0].References);
        Assert.Equal("class Program { }", loadedState.Conversations[0].References[0].Content);
    }

    [Fact]
    public void WhenSavingToolMessageWithDetailsThenDetailsRoundTrip()
    {
        AiConversation conversation = new()
        {
            Title = "Tool details"
        };
        conversation.Messages.Add(new AiChatMessage(AiChatRole.Assistant, "Let me edit the file.")
        {
            ToolCalls = [new AiToolCallRequest("call-1", "edit", """{"filePath":"Program.cs","oldText":"old","newText":"new"}""")]
        });
        conversation.Messages.Add(new AiChatMessage(AiChatRole.Tool, "Edit applied at line 1 in 'Program.cs'.")
        {
            ToolCallId = "call-1",
            Details = "Edited 'Program.cs'\nLine 1\nDiff:\n- old\n+ new"
        });

        AiConversationState state = new()
        {
            ActiveConversationId = conversation.Id
        };
        state.Conversations.Add(conversation);

        AiConversationStore.SaveState(_projectKey, state);

        AiConversationState loadedState = AiConversationStore.LoadState(_projectKey);

        AiChatMessage toolMessage = Assert.Single(
            loadedState.Conversations[0].Messages, m => m.Role == AiChatRole.Tool);
        Assert.Equal("Edit applied at line 1 in 'Program.cs'.", toolMessage.Content);
        Assert.Equal("Edited 'Program.cs'\nLine 1\nDiff:\n- old\n+ new", toolMessage.Details);
    }

    [Fact]
    public void WhenSavingConversationThenModeImagesModelUseAndBranchLinksRoundTrip()
    {
        AiConversation conversation = new()
        {
            Title = "Review screenshot",
            ModeId = "custom",
            BaseModeId = "agent",
            SystemPrompt = "Review the image",
            EnabledTools = ["read_file"],
            ParentConversationId = "parent-1",
            ParentMessageIndex = 4,
            AgentId = "agent-1",
            CurrentProviderId = "googlegemini",
            CurrentProviderLabel = "Work Gemini",
            CurrentModelId = "gemini-2.5-pro"
        };
        conversation.ModelUses.Add(new AiConversationModelUse("googlegemini", "Google Gemini", "gemini-2.5-pro", "Work Gemini"));
        conversation.Messages.Add(new AiChatMessage(AiChatRole.User, "What is shown?")
        {
            Images = [new AiChatImagePart("YWJj", "image/png")]
        });
        AiConversationState state = new() { ActiveConversationId = conversation.Id };
        state.Conversations.Add(conversation);

        AiConversationStore.SaveState(_projectKey, state);
        AiConversation loaded = Assert.Single(AiConversationStore.LoadState(_projectKey).Conversations);

        Assert.Equal("custom", loaded.ModeId);
        Assert.Equal("agent", loaded.BaseModeId);
        Assert.Equal("Review the image", loaded.SystemPrompt);
        Assert.Contains("read_file", loaded.EnabledTools!);
        Assert.Equal("parent-1", loaded.ParentConversationId);
        Assert.Equal(4, loaded.ParentMessageIndex);
        Assert.Equal("agent-1", loaded.AgentId);
        Assert.Equal("googlegemini", loaded.CurrentProviderId);
        Assert.Equal("Work Gemini", loaded.CurrentProviderLabel);
        Assert.Equal("gemini-2.5-pro", loaded.CurrentModelId);
        Assert.Equal("gemini-2.5-pro", Assert.Single(loaded.ModelUses).ModelId);
        Assert.Equal("YWJj", Assert.Single(Assert.Single(loaded.Messages).Images!).Base64Data);
    }

    [Fact]
    public void WhenLoadingLegacyHistoryThenSingleConversationIsCreated()
    {
        string filePath = GetHistoryFilePath(_projectKey);
        string? directoryPath = Path.GetDirectoryName(filePath);
        Assert.False(string.IsNullOrWhiteSpace(directoryPath));
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new InvalidOperationException("The conversation history directory path should not be empty.");
        }

        Directory.CreateDirectory(directoryPath);

        object[] legacyMessages =
        [
            new
            {
                Role = nameof(AiChatRole.System),
                Content = "Project context",
                ThinkingContent = (string?)null,
                ToolCallId = (string?)null,
                ToolCalls = (object[]?)null
            },
            new
            {
                Role = nameof(AiChatRole.User),
                Content = "Explain this class",
                ThinkingContent = (string?)null,
                ToolCallId = (string?)null,
                ToolCalls = (object[]?)null
            }
        ];

        File.WriteAllText(filePath, JsonSerializer.Serialize(legacyMessages));

        AiConversationState loadedState = AiConversationStore.LoadState(_projectKey);

        Assert.Single(loadedState.Conversations);
        Assert.Equal("Imported conversation", loadedState.Conversations[0].Title);
        Assert.Equal(2, loadedState.Conversations[0].Messages.Count);
        Assert.True(loadedState.Conversations[0].ProjectContextInjected);
        Assert.Equal(loadedState.Conversations[0].Id, loadedState.ActiveConversationId);
    }

    [Fact]
    public void WhenLoadingOldApplicationHistoryThenItIsCopiedIntoTheProject()
    {
        string legacyPath = GetLegacyHistoryFilePath(_projectKey);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, """{"ActiveConversationId":"old","Conversations":[{"Id":"old","Title":"Earlier chat","Messages":[],"References":[]}]}""");

        AiConversationState state = AiConversationStore.LoadState(_projectKey);

        Assert.Equal("Earlier chat", Assert.Single(state.Conversations).Title);
        Assert.True(File.Exists(GetConversationFilePath(_projectKey, 1)));
    }

    [Fact]
    public void WhenSavingMultipleConversationsThenEachKeepsItsFileAndRemovedConversationsAreDeleted()
    {
        AiConversation first = new() { Title = "First" };
        AiConversation second = new() { Title = "Second" };
        AiConversationState state = new() { ActiveConversationId = second.Id };
        state.Conversations.Add(first);
        state.Conversations.Add(second);

        AiConversationStore.SaveState(_projectKey, state);
        Assert.Equal(2, Directory.GetFiles(GetConversationsDirectoryPath(_projectKey), "Conversation_*.json").Length);
        Assert.Equal(second.Id, AiConversationStore.LoadState(_projectKey).ActiveConversationId);

        state.Conversations.Remove(first);
        second.Title = "Edited second";
        AiConversationStore.SaveState(_projectKey, state);

        Assert.False(File.Exists(GetConversationFilePath(_projectKey, 1)));
        Assert.True(File.Exists(GetConversationFilePath(_projectKey, 2)));
        Assert.Equal("Edited second", Assert.Single(AiConversationStore.LoadState(_projectKey).Conversations).Title);
    }

    [Fact]
    public void WhenConversationFileIsEditedExternallyThenChangesAreLoaded()
    {
        AiConversation conversation = new() { Title = "Original" };
        AiConversationState state = new() { ActiveConversationId = conversation.Id };
        state.Conversations.Add(conversation);
        AiConversationStore.SaveState(_projectKey, state);

        string path = GetConversationFilePath(_projectKey, 1);
        string json = File.ReadAllText(path).Replace("Original", "Edited externally", StringComparison.Ordinal);
        File.WriteAllText(path, json);

        Assert.Equal("Edited externally", Assert.Single(AiConversationStore.LoadState(_projectKey).Conversations).Title);
    }

    [Fact]
    public void WhenLoadingCombinedProjectHistoryThenItMigratesToSeparateFiles()
    {
        string oldPath = GetHistoryFilePath(_projectKey);
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        File.WriteAllText(oldPath, """{"ActiveConversationId":"second","Conversations":[{"Id":"first","Title":"First","Messages":[],"References":[]},{"Id":"second","Title":"Second","Messages":[],"References":[]}]}""");

        AiConversationState state = AiConversationStore.LoadState(_projectKey);

        Assert.Equal("second", state.ActiveConversationId);
        Assert.Equal(["First", "Second"], state.Conversations.Select(conversation => conversation.Title));
        Assert.True(File.Exists(GetConversationFilePath(_projectKey, 1)));
        Assert.True(File.Exists(GetConversationFilePath(_projectKey, 2)));
        Assert.False(File.Exists(oldPath));
    }

    [Fact]
    public void WhenSavingOnlyDraftThenNoConversationFilesAreCreated()
    {
        AiConversation draft = new() { IsDraft = true };
        AiConversationState state = new() { ActiveConversationId = draft.Id };
        state.Conversations.Add(draft);

        AiConversationStore.SaveState(_projectKey, state);

        Assert.False(Directory.Exists(GetConversationsDirectoryPath(_projectKey)));

        draft.Messages.Add(new AiChatMessage(AiChatRole.User, "Hello"));
        draft.IsDraft = false;
        AiConversationStore.SaveState(_projectKey, state);

        Assert.True(File.Exists(GetConversationFilePath(_projectKey, 1)));
        Assert.Equal(draft.Id, AiConversationStore.LoadState(_projectKey).ActiveConversationId);
    }

    [Fact]
    public void WhenDraftIsActiveExistingConversationFilesStayUnchanged()
    {
        AiConversation saved = new() { Title = "Saved" };
        AiConversationState state = new() { ActiveConversationId = saved.Id };
        state.Conversations.Add(saved);
        AiConversationStore.SaveState(_projectKey, state);
        string originalJson = File.ReadAllText(GetConversationFilePath(_projectKey, 1));

        AiConversation draft = new() { IsDraft = true };
        state.Conversations.Insert(0, draft);
        state.ActiveConversationId = draft.Id;
        AiConversationStore.SaveState(_projectKey, state);

        Assert.Equal(originalJson, File.ReadAllText(GetConversationFilePath(_projectKey, 1)));
        Assert.False(File.Exists(GetConversationFilePath(_projectKey, 2)));
        Assert.Null(AiConversationStore.LoadState(_projectKey).ActiveConversationId);
    }

    [Fact]
    public void WhenConversationListIsReorderedConversationFilesDoNotChange()
    {
        AiConversation first = new() { Title = "First" };
        AiConversation second = new() { Title = "Second" };
        AiConversationState state = new() { ActiveConversationId = first.Id };
        state.Conversations.Add(first);
        state.Conversations.Add(second);
        AiConversationStore.SaveState(_projectKey, state);
        string firstJson = File.ReadAllText(GetConversationFilePath(_projectKey, 1));
        string secondJson = File.ReadAllText(GetConversationFilePath(_projectKey, 2));

        state.Conversations.Reverse();
        AiConversationStore.SaveState(_projectKey, state);

        Assert.Equal(firstJson, File.ReadAllText(GetConversationFilePath(_projectKey, 1)));
        Assert.Equal(secondJson, File.ReadAllText(GetConversationFilePath(_projectKey, 2)));
        Assert.DoesNotContain("\"Order\"", firstJson);
        Assert.DoesNotContain("\"Order\"", secondJson);
    }

    private static string GetConversationsDirectoryPath(string projectKey)
    {
        return Path.Combine(projectKey, ".kanecode", "conversations");
    }

    private static string GetConversationFilePath(string projectKey, int number)
    {
        return Path.Combine(GetConversationsDirectoryPath(projectKey), $"Conversation_{number}.json");
    }

    private static string GetStateFilePath(string projectKey)
    {
        return Path.Combine(GetConversationsDirectoryPath(projectKey), "state.json");
    }

    private static string GetHistoryFilePath(string projectKey)
    {
        return Path.Combine(projectKey, ".kanecode", "ai-conversations.json");
    }

    private static string GetLegacyHistoryFilePath(string projectKey)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(projectKey))).ToLowerInvariant();
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KaneCode", "ai-chat-history", $"{hash}.json");
    }
}
