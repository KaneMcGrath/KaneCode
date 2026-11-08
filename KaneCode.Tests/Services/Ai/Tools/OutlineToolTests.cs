using KaneCode.Services.Ai.Tools;

namespace KaneCode.Tests.Services.Ai.Tools;

public class OutlineToolTests
{
    [Fact]
    public void RemovesCommentsWithoutChangingStringsOrJoiningTokens()
    {
        string source = """
            // file comment
            namespace N;
            /// <summary>Type documentation</summary>
            class C
            {
                /** <summary>Method documentation</summary> */
                public/* inline comment */void Run(string url = "https://example.com/*literal*/") { /* body comment */ }
            }
            """;
        string outline = OutlineTool.CreateOutline(source);
        Assert.DoesNotContain("file comment", outline);
        Assert.DoesNotContain("documentation", outline);
        Assert.DoesNotContain("inline comment", outline);
        Assert.DoesNotContain("body comment", outline);
        Assert.Contains("public void Run", outline);
        Assert.Contains("https://example.com/*literal*/", outline);
    }

    [Fact]
    public void PreservesStructureAndContractsWhileRemovingImplementations()
    {
        string source = "namespace N; class C<T> where T : class { private int value = Compute(); public int P { get { return value; } private set { this.value = value; } } public string M(string input = \"default\") { string tricky = \"}\"; return tricky; } public int E => Compute(); class Nested { void Run() { Secret(); } } }";
        string outline = OutlineTool.CreateOutline(source);
        Assert.Contains("class C<T> where T : class", outline);
        Assert.Contains("string input = \"default\"", outline);
        Assert.Contains("get {...} private set {...}", outline);
        Assert.Contains("class Nested", outline);
        Assert.DoesNotContain("Secret()", outline);
        Assert.DoesNotContain("Compute()", outline);
        Assert.DoesNotContain("tricky", outline);
    }
}
