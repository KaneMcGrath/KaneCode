using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace KaneCode.Services.Ai.Tools;

internal static class CSharpMemberSelector
{
    internal static List<TextSpan> Select(string source, JsonElement arguments, CancellationToken cancellationToken)
    {
        List<string> names = [];
        if (arguments.TryGetProperty("memberName", out JsonElement single))
        {
            if (single.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(single.GetString()))
                throw new ArgumentException("memberName must be a nonempty string.");
            names.Add(single.GetString()!);
        }
        if (arguments.TryGetProperty("memberNames", out JsonElement multiple))
        {
            if (multiple.ValueKind != JsonValueKind.Array || multiple.GetArrayLength() == 0)
                throw new ArgumentException("memberNames must be a nonempty array of strings.");
            foreach (JsonElement item in multiple.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                    throw new ArgumentException("memberNames must contain nonempty strings.");
                names.Add(item.GetString()!);
            }
        }
        if (names.Count == 0) return [];
        SyntaxNode root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview), cancellationToken: cancellationToken).GetRoot(cancellationToken);
        List<TextSpan> spans = [];
        foreach (string name in names.Distinct(StringComparer.Ordinal))
        {
            List<SyntaxNode> matches = root.DescendantNodes().Where(node => GetNames(node).Any(candidate => candidate == name || Qualify(node, candidate) == name)).ToList();
            if (matches.Count == 0) throw new ArgumentException($"Member '{name}' not found. Use outline to see available names.");
            foreach (SyntaxNode match in matches)
                spans.Add(TextSpan.FromBounds(match.FullSpan.Start, match.Span.End));
        }
        return spans.Distinct().OrderBy(span => span.Start).ToList();
    }

    private static string Qualify(SyntaxNode node, string name) => string.Join(".", node.Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(type => type.Identifier.ValueText).Append(name));

    private static IEnumerable<string> GetNames(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax method => [method.Identifier.ValueText],
        ConstructorDeclarationSyntax constructor => [constructor.Identifier.ValueText],
        DestructorDeclarationSyntax destructor => ["~" + destructor.Identifier.ValueText],
        PropertyDeclarationSyntax property => [property.Identifier.ValueText],
        EventDeclarationSyntax eventDeclaration => [eventDeclaration.Identifier.ValueText],
        BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Identifier.ValueText),
        IndexerDeclarationSyntax => ["this"],
        _ => []
    };
}
