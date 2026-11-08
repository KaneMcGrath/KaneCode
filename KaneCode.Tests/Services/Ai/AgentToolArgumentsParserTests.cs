using KaneCode.Services.Ai;
using System.Text.Json;

namespace KaneCode.Tests.Services.Ai;

public class AgentToolArgumentsParserTests
{
    [Theory]
    [InlineData("read")]
    [InlineData("edit")]
    public void RecoversMemberNamesWithMalformedTemplateSeparator(string toolName)
    {
        using JsonDocument document = AgentToolArgumentsParser.Parse(toolName,
            """{"filePaths": ["Controls/AiChatPanel.xaml.cs"], "memberNames" string="false">["Initialize", "SendMessageAsync", "Configure", "GetEffectiveSystemPrompt"]}""");

        Assert.Equal(4, document.RootElement.GetProperty("memberNames").GetArrayLength());
        Assert.Equal("Initialize", document.RootElement.GetProperty("memberNames")[0].GetString());
        Assert.Equal("Controls/AiChatPanel.xaml.cs", document.RootElement.GetProperty("filePaths")[0].GetString());
    }

    [Fact]
    public void RecoversSingularMemberNameWithoutChangingStringValues()
    {
        const string oldText = "\"memberNames\" string=\"false\">";
        string arguments = "{\"oldText\":" + JsonSerializer.Serialize(oldText) + ",\"memberName\" string=\"false\">\"Run\"}";
        using JsonDocument document = AgentToolArgumentsParser.Parse("edit", arguments);
        Assert.Equal("Run", document.RootElement.GetProperty("memberName").GetString());
        Assert.Equal(oldText, document.RootElement.GetProperty("oldText").GetString());
    }

    [Theory]
    [InlineData("read", "{\"memberNames\" string=\"false\">[\"Run\"],}")]
    [InlineData("search", "{\"memberNames\" string=\"false\">[\"Run\"]}")]
    public void RejectsOtherMalformedArguments(string toolName, string arguments)
    {
        Assert.False(AgentToolArgumentsParser.TryParse(toolName, arguments, out JsonDocument? document));
        Assert.Null(document);
    }

    [Fact]
    public void WhenReadFileArgumentsContainConsecutiveObjectsThenParserNormalizesToFilePathsArray()
    {
        using JsonDocument document = AgentToolArgumentsParser.Parse(
            "read",
            "{\"filePath\":\"MainWindow.xaml\"}{\"filePath\":\"MainWindow.xaml.cs\"}");

        JsonElement filePaths = document.RootElement.GetProperty("filePaths");
        Assert.Equal(JsonValueKind.Array, filePaths.ValueKind);
        Assert.Equal("MainWindow.xaml", filePaths[0].GetString());
        Assert.Equal("MainWindow.xaml.cs", filePaths[1].GetString());
    }

    [Fact]
    public void WhenNonReadFileArgumentsContainConsecutiveObjectsThenParserThrowsJsonException()
    {
        Assert.ThrowsAny<JsonException>(() => AgentToolArgumentsParser.Parse(
            "search",
            "{\"query\":\"first\"}{\"query\":\"second\"}"));
    }
}
