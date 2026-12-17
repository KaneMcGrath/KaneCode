using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using KaneCode.Controls;
using KaneCode.Models;
using KaneCode.Services;
using KaneCode.Services.Ai;

namespace KaneCode.Tests.Controls;

public class AiChatPanelTests
{
    [Fact]
    public void ForkKeepsHistoryBeforeSelectedOccurrenceAndLeavesOriginalIntact()
    {
        AiConversation original = new() { ProjectContextInjected = true, EnabledTools = ["read"] };
        AiChatMessage first = new(AiChatRole.User, "Repeat");
        AiChatMessage reply = new(AiChatRole.Assistant, "Answer");
        AiChatMessage second = first with { };
        original.Messages.AddRange([first, reply, second, new(AiChatRole.Assistant, "Later")]);

        AiConversation fork = original.ForkBefore(second, "Changed");
        fork.EnabledTools!.Clear();
        fork.Messages.Add(new AiChatMessage(AiChatRole.User, "Changed"));

        Assert.Equal(["Repeat", "Answer", "Changed"], fork.Messages.Select(message => message.Content));
        Assert.True(fork.ProjectContextInjected);
        Assert.Contains("read", original.EnabledTools!);
        Assert.Equal(4, original.Messages.Count);
        Assert.Same(second, original.Messages[2]);
        Assert.Throws<ArgumentException>(() => original.ForkBefore(reply, "Invalid"));
        Assert.Throws<ArgumentException>(() => original.ForkBefore(first with { }, "Missing"));
    }

    [Fact]
    public void FirstMessageForkRestoresTheReferencesFromThatTurn()
    {
        AiChatReference file = new(AiReferenceKind.File, "first.cs") { Content = "first" };
        AiChatMessage first = new(AiChatRole.User, "Explain") { References = [file] };
        AiConversation original = new();
        original.Messages.Add(first);
        original.References.Add(new AiChatReference(AiReferenceKind.File, "later.cs"));

        AiConversation fork = original.ForkBefore(first, "Revise");

        Assert.Empty(fork.Messages);
        Assert.Equal("Fork: Revise", fork.Title);
        Assert.Equal("first.cs", Assert.Single(fork.References).FullPath);
        Assert.Equal("later.cs", Assert.Single(original.References).FullPath);
    }

    [Fact]
    public void OriginalMessageCanCollapseExpandedForkAndKeepBothDrafts()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                AiChatPanel panel = new();
                panel.InputBox.Text = "Draft";
                panel.AppendUserMessage(new AiChatMessage(AiChatRole.User, "Original"));
                AiUserMessage row = panel.MessagePanel.Children.OfType<AiUserMessage>().Single();
                row.EditButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                row.ExpandButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.Equal("Send", panel.SendButton.Content);
                Assert.True(row.ExpandButton.IsEnabled);
                Assert.False(row.Editor.IsEnabled);
                panel.InputBox.Text = "Revised";
                row.ExpandButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.Same(panel.ChatPane, panel.Composer.Parent);
                Assert.True(row.Editor.IsEnabled);
                Assert.Equal("Revised", row.Editor.Text);
                Assert.Equal("Draft", panel.InputBox.Text);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void ExpandedComposerKeepsDraftAndContextControlsTogether()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                AiChatPanel panel = new();
                panel.InputBox.Text = "Draft";
                panel.ExpandButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.Same(panel.ChatLayout, panel.Composer.Parent);
                Assert.True(panel.Composer.IsAncestorOf(panel.AddReferenceButton));
                Assert.True(panel.Composer.IsAncestorOf(panel.PasteImageButton));
                panel.Measure(new Size(1200, 800));
                panel.Arrange(new Rect(0, 0, 1200, 800));
                Assert.True(panel.InputBox.ActualHeight > 650);
                Assert.True(panel.ChatPane.TranslatePoint(new Point(), panel).X >= 400);
                Assert.Equal("Draft", panel.InputBox.Text);
                panel.InputBox.Clear();
                panel.ExpandButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.Same(panel.ChatPane, panel.Composer.Parent);
                Assert.Empty(panel.InputBox.Text);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void InlineEditorSubmitsRevisedTextAndRejectsBlankInput()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                string? submitted = null;
                AiUserMessage row = new(new System.Windows.Controls.TextBlock(), "Original", text =>
                {
                    submitted = text;
                    return Task.CompletedTask;
                }, _ => { });
                row.EditButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.Equal(Visibility.Visible, row.EditView.Visibility);
                Assert.Equal("Original", row.Editor.Text);
                row.Editor.Text = "  ";
                Assert.False(row.ForkButton.IsEnabled);
                row.Editor.Text = "Revised";
                Assert.True(row.ForkButton.IsEnabled);
                row.ForkButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.Equal("Revised", submitted);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void WhenRawTextModeDisabledThenDisplayedUserContentMatchesTypedText()
    {
        string typedText = "Explain this file";
        string outboundText = "Attached file context\n\nExplain this file";

        string result = AiChatPanel.GetDisplayedUserMessageContent(typedText, outboundText, showRawText: false);

        Assert.Equal(typedText, result);
    }

    [Fact]
    public void WhenRawTextModeEnabledThenDisplayedUserContentMatchesOutboundText()
    {
        string typedText = "Explain this file";
        string outboundText = "Attached file context\n\nExplain this file";

        string result = AiChatPanel.GetDisplayedUserMessageContent(typedText, outboundText, showRawText: true);

        Assert.Equal(outboundText, result);
    }

    [Fact]
    public void WhenTypedTextIsBlankThenDisplayedUserContentThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => AiChatPanel.GetDisplayedUserMessageContent(" ", "payload", showRawText: false));
    }

    [Fact]
    public void WhenFormattingRawTranscriptEntryThenLabelAndContentAreIncluded()
    {
        string result = AiChatPanel.FormatRawTranscriptEntry("Assistant", "Hello");

        Assert.Equal("Assistant:\nHello", result);
    }

    [Fact]
    public void WhenFormattingRawTranscriptEntryWithEmptyContentThenOnlyLabelIsIncluded()
    {
        string result = AiChatPanel.FormatRawTranscriptEntry("Assistant", string.Empty);

        Assert.Equal("Assistant:", result);
    }

    [Fact]
    public void WhenFormattingRawToolCallThenArgumentsAreJsonInsteadOfDisplayText()
    {
        string result = AiChatPanel.FormatRawToolCallJson(
            "call-1",
            "read_file",
            "{\"filePath\":\"Program.cs\"}");

        using JsonDocument document = JsonDocument.Parse(result);
        JsonElement root = document.RootElement;
        Assert.Equal("call-1", root.GetProperty("id").GetString());
        Assert.Equal("read_file", root.GetProperty("name").GetString());
        Assert.Equal("Program.cs", root.GetProperty("arguments").GetProperty("filePath").GetString());
    }

    [Fact]
    public void WhenFormattingRawToolCallWithIncompleteArgumentsThenRawTextIsPreserved()
    {
        string result = AiChatPanel.FormatRawToolCallJson("call-1", "read_file", "{\"filePath\":");

        using JsonDocument document = JsonDocument.Parse(result);
        Assert.Equal("{\"filePath\":", document.RootElement.GetProperty("arguments").GetString());
    }

    [Fact]
    public void WhenVerticalWhitespaceRemovalDisabledThenDisplayedAssistantContentIsUnchanged()
    {
        string content = "Line 1\n\nLine 2";

        string result = AiChatPanel.FormatDisplayedAssistantContent(content, removeVerticalWhitespace: false);

        Assert.Equal(content, result);
    }

    [Fact]
    public void WhenVerticalWhitespaceRemovalEnabledThenBlankLinesOutsideCodeBlocksAreRemoved()
    {
        string content = "Intro\n\nDetails\n\n- Item";

        string result = AiChatPanel.FormatDisplayedAssistantContent(content, removeVerticalWhitespace: true);

        Assert.Equal("Intro\nDetails\n- Item", result);
    }

    [Fact]
    public void WhenVerticalWhitespaceRemovalEnabledThenBlankLinesInsideCodeBlocksArePreserved()
    {
        string content = "Before\n\n```csharp\nint a = 1;\n\nint b = 2;\n```\n\nAfter";

        string result = AiChatPanel.FormatDisplayedAssistantContent(content, removeVerticalWhitespace: true);

        Assert.Equal("Before\n```csharp\nint a = 1;\n\nint b = 2;\n```\nAfter", result);
    }

    [Fact]
    public void WhenFormattingToolCallHeaderThenOnlyToolNameIsShown()
    {
        string result = AiChatPanel.FormatToolCallHeader("search");

        Assert.Equal("search", result);
    }

    [Fact]
    public void WhenFormattingToolCallHeaderForFileToolThenAffectedFileIsIncluded()
    {
        string result = AiChatPanel.FormatToolCallHeader(
            "read",
            "{\"filePath\":\"Controls/AiChatPanel.xaml.cs\"}");

        Assert.Equal("read - AiChatPanel.xaml.cs", result);
    }

    [Fact]
    public void WhenFormattingToolCallHeaderForConsecutiveReadFileArgumentsThenFirstFileAndCountAreIncluded()
    {
        string result = AiChatPanel.FormatToolCallHeader(
            "read",
            "{\"filePath\":\"MainWindow.xaml\"}{\"filePath\":\"MainWindow.xaml.cs\"}");

        Assert.Equal("read - MainWindow.xaml (+1 more)", result);
    }

    [Fact]
    public void WhenFormattingToolCallHeaderForRenameToolThenSourceAndDestinationAreIncluded()
    {
        string result = AiChatPanel.FormatToolCallHeader(
            "rename_path",
            "{\"sourcePath\":\"Old.cs\",\"destinationPath\":\"New.cs\"}");

        Assert.Equal("rename_path - Old.cs -> New.cs", result);
    }

    [Fact]
    public void WhenFormattingToolCallHeaderWithInvalidArgumentsThenOnlyToolNameIsShown()
    {
        string result = AiChatPanel.FormatToolCallHeader("read", "not json");

        Assert.Equal("read", result);
    }

    [Fact]
    public void WhenGettingToolCallHeaderForegroundKeyForSuccessfulToolThenSuccessKeyIsReturned()
    {
        string result = AiChatPanel.GetToolCallHeaderForegroundKey(success: true);

        Assert.Equal("AiChatToolCallSuccessForeground", result);
    }

    [Fact]
    public void WhenGettingToolCallHeaderForegroundKeyForFailedToolThenErrorKeyIsReturned()
    {
        string result = AiChatPanel.GetToolCallHeaderForegroundKey(success: false);

        Assert.Equal("AiChatToolCallErrorForeground", result);
    }

    [Fact]
    public void WhenFormattingToolCallBodyThenArgumentsRemainMultiLine()
    {
        string result = AiChatPanel.FormatToolCallBody("search", "{\"query\":\"hotkey\",\"limit\":5}");

        Assert.Equal("query: hotkey\nlimit: 5", result);
    }

    [Fact]
    public void WhenFormattingToolCallBodyForConsecutiveReadFileArgumentsThenNormalizedFilePathsAreShown()
    {
        string result = AiChatPanel.FormatToolCallBody(
            "read",
            "{\"filePath\":\"MainWindow.xaml\"}{\"filePath\":\"MainWindow.xaml.cs\"}");

        Assert.Equal("filePaths: [\"MainWindow.xaml\",\"MainWindow.xaml.cs\"]", result);
    }

    [Fact]
    public void WhenToolsEnabledThenVisibleAssistantContentStripsMalformedToolMarkup()
    {
        string content = """
            I will inspect the file.
            <tool_call>
            <function=read>
            <parameter=filePath>
            README.md
            </parameter>
            </function>
            </tool_call>
            Then I will summarize the result.
            """;

        string result = AiChatPanel.GetVisibleAssistantContent(content, toolsEnabled: true);

        Assert.Equal("I will inspect the file.\n\nThen I will summarize the result.", result.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void WhenToolsDisabledThenVisibleAssistantContentRemainsUnchanged()
    {
        string content = "Assistant text";

        string result = AiChatPanel.GetVisibleAssistantContent(content, toolsEnabled: false);

        Assert.Equal(content, result);
    }

    [Fact]
    public void WhenSelectingPinnedSectionsThenOnlyExpandedSectionsCrossingThePinLineAreReturned()
    {
        IReadOnlyList<int> result = AiChatPanel.GetPinnedSectionIndexes(
            [(12d, 48d, true), (-20d, 36d, true), (-30d, -4d, true), (-8d, 28d, false)],
            0d);

        Assert.Equal([1], result);
    }

    [Fact]
    public void WhenMultipleExpandedSectionsCrossThePinLineThenTheirIndexesRemainInStreamOrder()
    {
        IReadOnlyList<int> result = AiChatPanel.GetPinnedSectionIndexes(
            [(-40d, 40d, true), (-10d, 60d, true), (24d, 72d, true)],
            0d);

        Assert.Equal([0, 1], result);
    }

    [Fact]
    public void WhenSelectingModelThenPreferredMatchIsReturned()
    {
        string? result = AiChatPanel.SelectModel(["gpt-4o", "gpt-4.1"], "gpt-4o");

        Assert.Equal("gpt-4o", result);
    }

    [Fact]
    public void WhenBuildingCombinedModelAndProviderThenProviderAndModelUseSlashSeparator()
    {
        string result = AiChatPanel.BuildCombinedModelAndProvider("v1chatcompletions", "gpt-4o");

        Assert.Equal("v1chatcompletions/gpt-4o", result);
    }

    [Fact]
    public void WhenBuildingCombinedModelAndProviderWithWhitespaceThenValuesAreTrimmed()
    {
        string result = AiChatPanel.BuildCombinedModelAndProvider(" v1chatcompletions ", " gpt-4o ");

        Assert.Equal("v1chatcompletions/gpt-4o", result);
    }

    [Fact]
    public void WhenBuildingCombinedModelAndProviderWithProviderLabelThenLabelAndModelAreCombined()
    {
        string result = AiChatPanel.BuildCombinedModelAndProvider("My OpenAI Key", "gpt-4o");

        Assert.Equal("My OpenAI Key/gpt-4o", result);
    }

    [Fact]
    public void WhenBuildingCombinedModelAndProviderWithBlankProviderThenArgumentExceptionIsThrown()
    {
        Assert.Throws<ArgumentException>(() => AiChatPanel.BuildCombinedModelAndProvider(" ", "gpt-4o"));
    }

    [Fact]
    public void WhenBuildingCombinedModelAndProviderWithBlankModelThenArgumentExceptionIsThrown()
    {
        Assert.Throws<ArgumentException>(() => AiChatPanel.BuildCombinedModelAndProvider("v1chatcompletions", " "));
    }

    [Fact]
    public void WhenSelectingModelThenPreferredMatchIsReturnedIgnoringCase()
    {
        string? result = AiChatPanel.SelectModel(["gpt-4o", "gpt-4.1"], "GPT-4.1");

        Assert.Equal("gpt-4.1", result);
    }

    [Fact]
    public void WhenSelectingModelAndPreferredIsMissingThenFirstModelIsReturned()
    {
        string? result = AiChatPanel.SelectModel(["gpt-4.1", "gpt-4o-mini"], "gpt-4o");

        Assert.Equal("gpt-4.1", result);
    }

    [Fact]
    public void WhenSelectingModelAndListIsEmptyThenNullIsReturned()
    {
        string? result = AiChatPanel.SelectModel([], "gpt-4o");

        Assert.Null(result);
    }

    [Fact]
    public void WhenBuildingPendingPromptContextThenReferencesAndSelectionAreCombinedOnce()
    {
        AiChatReference reference = new(AiReferenceKind.File, @"K:\Project\Example.cs")
        {
            Content = "class Example { }"
        };
        string result = AiChatPanel.BuildPendingPromptContext([reference], "Selection context:");
        string normalizedResult = result.Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Equal("The user has attached the following context for this conversation:\n\n[File: Example.cs]\n```\nclass Example { }\n```\n\nSelection context:", normalizedResult);
    }

    [Fact]
    public void WhenCreatingConversationTitleThenWhitespaceAndNewlinesAreCollapsed()
    {
        string result = AiChatPanel.CreateConversationTitle("Explain this class\r\n\r\nwith examples");

        Assert.Equal("Explain this class with examples", result);
    }

    [Fact]
    public void WhenApiUsageIsAvailableThenFinalStatsBarUsesReportedTokenCounts()
    {
        AiUsageStats usage = new(120, 45, 165);

        string result = AiChatPanel.BuildFinalStatsBarText(usage, reasoningTokens: 8, contentTokens: 11, TimeSpan.FromSeconds(3));

        Assert.Equal("ctx: 120  •  out: 45  •  total: 165  •  15.0 tok/s  •  3.0s", result);
    }

    [Fact]
    public void WhenApiUsageIsMissingThenFinalStatsBarFallsBackToEstimatedTokenCounts()
    {
        string result = AiChatPanel.BuildFinalStatsBarText(null, reasoningTokens: 8, contentTokens: 11, TimeSpan.FromSeconds(3));

        Assert.Equal("think: 8  •  out: 11  •  6.3 tok/s  •  3.0s", result);
    }

    [Fact]
    public void WhenMergingUsageStatsThenTokenCountsAreSummed()
    {
        AiUsageStats initialUsage = new(120, 45, 165);
        AiUsageStats nextUsage = new(30, 10, 40);

        AiUsageStats? result = AiChatPanel.MergeUsageStats(initialUsage, nextUsage);

        Assert.Equal(new AiUsageStats(150, 55, 205), result);
    }

    [Fact]
    public void WhenBuildingRequestConversationHistoryThenPersistedUserMessageRemainsUnchanged()
    {
        List<AiChatMessage> persistedConversationHistory =
        [
            new(AiChatRole.System, "System prompt"),
            new(AiChatRole.User, "Earlier question") { RequestContent = "Earlier context\n\nEarlier question" },
            new(AiChatRole.Assistant, "Earlier answer"),
            new(AiChatRole.User, "Explain this file")
        ];

        List<AiChatMessage> requestConversationHistory = AiChatPanel.BuildRequestConversationHistory(
            persistedConversationHistory,
            "Attached context\n\nExplain this file");

        Assert.Equal("Explain this file", persistedConversationHistory[^1].Content);
        Assert.Equal("Earlier context\n\nEarlier question", requestConversationHistory[1].Content);
        Assert.Equal("Attached context\n\nExplain this file", requestConversationHistory[^1].Content);
    }

    [Fact]
    public void WhenClipboardContainsPngBytesThenImageBytesAreParsedWithPngExtension()
    {
        byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        IDataObject dataObject = new DataObject();
        dataObject.SetData("PNG", pngBytes);

        bool result = AiChatPanel.TryParseImageBytesFromDataObject(dataObject, out byte[] imageBytes, out string extension);

        Assert.True(result);
        Assert.Equal(".png", extension);
        Assert.Equal(pngBytes, imageBytes);
    }

    [Fact]
    public void WhenClipboardContainsJpegBytesThenImageBytesAreParsedWithJpgExtension()
    {
        byte[] jpegBytes = [0xFF, 0xD8, 0xFF, 0xE0];
        IDataObject dataObject = new DataObject();
        dataObject.SetData("JPEG", jpegBytes);

        bool result = AiChatPanel.TryParseImageBytesFromDataObject(dataObject, out byte[] imageBytes, out string extension);

        Assert.True(result);
        Assert.Equal(".jpg", extension);
        Assert.Equal(jpegBytes, imageBytes);
    }

    [Fact]
    public void WhenClipboardHasNoImageDataThenImageBytesAreNotParsed()
    {
        IDataObject dataObject = new DataObject();
        dataObject.SetData(DataFormats.Text, "just some text");

        bool result = AiChatPanel.TryParseImageBytesFromDataObject(dataObject, out byte[] imageBytes, out string extension);

        Assert.False(result);
        Assert.Empty(imageBytes);
        Assert.Equal(".png", extension);
    }

    [Fact]
    public void WhenClipboardContainsImageFilePathThenItIsParsed()
    {
        string imagePath = Path.Combine(Path.GetTempPath(), $"clipboard-test-{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(imagePath, [0x89, 0x50, 0x4E, 0x47]);
            IDataObject dataObject = new DataObject();
            dataObject.SetData(DataFormats.FileDrop, new[] { imagePath });

            bool result = AiChatPanel.TryParseImageFilePathFromDataObject(dataObject, out string parsedPath);

            Assert.True(result);
            Assert.Equal(imagePath, parsedPath);
        }
        finally
        {
            if (File.Exists(imagePath))
            {
                File.Delete(imagePath);
            }
        }
    }

    [Fact]
    public void WhenClipboardContainsNonImageFilePathThenItIsNotParsed()
    {
        string textPath = Path.Combine(Path.GetTempPath(), $"clipboard-test-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(textPath, "not an image");
            IDataObject dataObject = new DataObject();
            dataObject.SetData(DataFormats.FileDrop, new[] { textPath });

            bool result = AiChatPanel.TryParseImageFilePathFromDataObject(dataObject, out string parsedPath);

            Assert.False(result);
            Assert.Equal(string.Empty, parsedPath);
        }
        finally
        {
            if (File.Exists(textPath))
            {
                File.Delete(textPath);
            }
        }
    }

    [Fact]
    public void WhenDataObjectContainsFileDropPathsThenTheyAreParsed()
    {
        string firstPath = Path.Combine(Path.GetTempPath(), $"drop-test-{Guid.NewGuid():N}.txt");
        string secondPath = Path.Combine(Path.GetTempPath(), $"drop-test-{Guid.NewGuid():N}.cs");
        try
        {
            File.WriteAllText(firstPath, "one");
            File.WriteAllText(secondPath, "two");
            IDataObject dataObject = new DataObject();
            dataObject.SetData(DataFormats.FileDrop, new[] { firstPath, secondPath });

            bool result = AiChatPanel.TryGetDroppedFilePaths(dataObject, out IReadOnlyList<string> filePaths);

            Assert.True(result);
            Assert.Equal(2, filePaths.Count);
            Assert.Contains(firstPath, filePaths);
            Assert.Contains(secondPath, filePaths);
        }
        finally
        {
            if (File.Exists(firstPath))
            {
                File.Delete(firstPath);
            }
            if (File.Exists(secondPath))
            {
                File.Delete(secondPath);
            }
        }
    }

    [Fact]
    public void WhenDataObjectHasNoFileDropFormatThenPathsAreNotParsed()
    {
        IDataObject dataObject = new DataObject();
        dataObject.SetData(DataFormats.Text, "not a file drop");

        bool result = AiChatPanel.TryGetDroppedFilePaths(dataObject, out IReadOnlyList<string> filePaths);

        Assert.False(result);
        Assert.Empty(filePaths);
    }

    [Fact]
    public void WhenDataObjectHasEmptyFileDropArrayThenPathsAreNotParsed()
    {
        IDataObject dataObject = new DataObject();
        dataObject.SetData(DataFormats.FileDrop, Array.Empty<string>());

        bool result = AiChatPanel.TryGetDroppedFilePaths(dataObject, out IReadOnlyList<string> filePaths);

        Assert.False(result);
        Assert.Empty(filePaths);
    }

    [Fact]
    public void WhenSavingPastedImageThenFileIsWrittenWithHashBasedName()
    {
        byte[] imageBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        string expectedHash = Convert.ToHexString(SHA256.HashData(imageBytes)).ToLowerInvariant();
        string expectedPath = Path.Combine(
            PortablePathProvider.BaseDirectory,
            "ai-pasted-images",
            $"{expectedHash}.png");

        try
        {
            string savedPath = AiChatPanel.SavePastedImage(imageBytes, ".png");

            Assert.Equal(expectedPath, savedPath);
            Assert.True(File.Exists(savedPath));

            // Re-saving the same bytes reuses the existing file (no exception, deterministic path).
            string secondPath = AiChatPanel.SavePastedImage(imageBytes, ".PNG");
            Assert.Equal(savedPath, secondPath);
        }
        finally
        {
            if (File.Exists(expectedPath))
            {
                File.Delete(expectedPath);
            }
        }
    }

    [Fact]
    public void WhenSavingEmptyImageThenArgumentExceptionIsThrown()
    {
        Assert.Throws<ArgumentException>(() => AiChatPanel.SavePastedImage([], ".png"));
    }
}
