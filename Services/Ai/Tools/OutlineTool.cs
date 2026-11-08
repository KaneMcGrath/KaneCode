using System.IO;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace KaneCode.Services.Ai.Tools;

internal sealed class OutlineTool : IAgentTool
{
    private readonly Func<string?> _root;
    private readonly ExternalContextDirectoryRegistry? _external;
    public OutlineTool(Func<string?> projectRootProvider, ExternalContextDirectoryRegistry? externalContextDirectoryRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(projectRootProvider);
        _root = projectRootProvider;
        _external = externalContextDirectoryRegistry;
    }

    public string Name => "outline";
    public string Category => "Read Files";
    public string Description => "Read a compact C# outline with types, member signatures, attributes and accessor visibility. Comments and implementations are omitted. Then use read or edit with memberName or memberNames to target the members you need.";
    public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new { filePaths = new { type = "array", minItems = 1, items = new { type = "string" }, description = "C# paths relative to project root or absolute paths in allowed directories." } },
        required = new[] { "filePaths" }
    });

    public async Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!arguments.TryGetProperty("filePaths", out JsonElement paths) || paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() == 0)
            return ToolCallResult.Fail("filePaths must be a nonempty array of C# paths.");
        List<string> output = [];
        foreach (JsonElement item in paths.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                return ToolCallResult.Fail("Each file path must be a nonempty string.");
            string path = item.GetString()!;
            try
            {
                string resolved = _external is null
                    ? AgentToolPathResolver.ResolvePath(_root, path)
                    : AgentToolPathResolver.ResolvePath(_root, path, _external.GetAllowedDirectories());
                if (!string.Equals(Path.GetExtension(resolved), ".cs", StringComparison.OrdinalIgnoreCase))
                    return ToolCallResult.Fail("outline supports C# (.cs) files. Use read for other files.");
                string source = await File.ReadAllTextAsync(resolved, cancellationToken);
                output.Add($"[File: {path}]\n" + CreateOutline(source, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                return ToolCallResult.Fail(ex.Message);
            }
        }
        return ToolCallResult.Ok(string.Join("\n\n", output));
    }

    internal static string CreateOutline(string source, CancellationToken cancellationToken = default)
    {
        SyntaxNode root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview), cancellationToken: cancellationToken).GetRoot(cancellationToken);
        root = root.ReplaceTrivia(root.DescendantTrivia().Where(trivia =>
            trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
            trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) ||
            trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) ||
            trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia)),
            (original, rewritten) => SyntaxFactory.Space);
        source = root.ToFullString();
        List<TextChange> changes = [];
        Collect(root, changes, cancellationToken);
        return SourceText.From(source).WithChanges(changes).ToString();
    }

    private static void Collect(SyntaxNode node, List<TextChange> changes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (node is ParameterSyntax) return;
        // Stop traversal at implementations so nested lambdas and local functions disappear too.
        if (node is BlockSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax or ConstructorInitializerSyntax or GlobalStatementSyntax)
        {
            changes.Add(new TextChange(node.Span, node is EqualsValueClauseSyntax ? "= ..." : node is ArrowExpressionClauseSyntax ? "=> ..." : node is ConstructorInitializerSyntax ? ": ..." : "{...}"));
            return;
        }
        foreach (SyntaxNode child in node.ChildNodes())
            Collect(child, changes, cancellationToken);
    }
}
