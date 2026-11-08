using System.IO;
using System.Text.Json;
using KaneCode.Services.Ai;
using KaneCode.Services.Ai.Tools;

namespace KaneCode.Tests.Services.Ai.Tools;

public sealed class MemberToolTests
{
    [Theory]
    [InlineData("\"memberNames\":[\"Run\",\"Value\"]")]
    [InlineData("\"memberName\":\"Run\",\"memberNames\":[\"Value\"]")]
    [InlineData("\"memberNames\" string=\"false\">[\"Run\",\"Value\"]")]
    public async Task ReadsMultipleMembersWithDocumentationAndAllOverloads(string memberArguments)
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "C.cs"), "class C {\n/// docs\nvoid Run() { A(); }\nvoid Run(int x) { B(); }\nint Value => 1;\nvoid Other() { Secret(); }\n}");
            ReadFileTool tool = new(() => directory);
            using JsonDocument arguments = AgentToolArgumentsParser.Parse("read", "{\"filePaths\":[\"C.cs\"]," + memberArguments + "}");
            ToolCallResult result = await tool.ExecuteAsync(arguments.RootElement);
            Assert.True(result.Success);
            Assert.Contains("/// docs", result.Output);
            Assert.Contains("Run(int x)", result.Output);
            Assert.Contains("Value => 1", result.Output);
            Assert.DoesNotContain("Secret", result.Output);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task EditsOnlySelectedMemberAndRejectsAmbiguousOverloads()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "C.cs");
            string source = "class C { void Run() { A(); A(); } void Run(int x) { A(); } void Other() { A(); } }";
            File.WriteAllText(path, source);
            EditFileTool tool = new(() => directory);
            ToolCallResult ambiguous = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { filePath = "C.cs", memberName = "Run", oldText = "A();", newText = "B();" }));
            Assert.False(ambiguous.Success);
            Assert.Equal(source, File.ReadAllText(path));
            ToolCallResult result = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { filePath = "C.cs", memberNames = new[] { "Other" }, oldText = "A();", newText = "B();" }));
            Assert.True(result.Success);
            Assert.Contains("Other() { B(); }", File.ReadAllText(path));
            Assert.Contains("Run(int x) { A(); }", File.ReadAllText(path));
        }
        finally { Directory.Delete(directory, true); }
    }
}
