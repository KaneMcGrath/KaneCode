using System.Text.RegularExpressions;
using System.Windows.Media;

namespace KaneCode.Theming;

/// <summary>Stable groups derived from every built-in palette, independent of custom edits.</summary>
public static class ThemeColorCatalog
{
    public static string ReadableName(string key) => Regex.Replace(
        Regex.Replace(key.Replace("Dock.", "Docking ").Replace('.', ' '), "([A-Z]+)([A-Z][a-z])", "$1 $2"),
        "([a-z0-9])([A-Z])", "$1 $2");

    public static string Describe(ThemeColorRole role)
    {
        string purpose = role.Key switch
        {
            "EditorBackground" => "The code editor's main editing surface.",
            "EditorForeground" or "SyntaxDefaultForeground" => "Default code text before syntax or semantic highlighting is applied.",
            "EditorSelectionBackground" => "Highlight behind selected text in code, diff, and preview editors.",
            "EditorSelectionForeground" => "Text inside the code editor's active selection.",
            "EditorInactiveSelectionBackground" => "Selected code when the editor does not have focus.",
            "EditorCurrentLineBackground" => "Highlight behind the line containing the text caret.",
            "EditorCurrentLineBorder" => "Outline around the line containing the text caret.",
            "EditorCaretForeground" => "The text insertion caret in the code editor.",
            "EditorLineNumbersForeground" => "Line numbers in the code editor's gutter.",
            "EditorSearchBackground" => "Highlight behind search matches in the editor.",
            "EditorSearchBorder" => "Outline around search matches in the editor.",
            "DiffAddedBackground" => "Highlight behind added code in a diff.",
            "DiffDeletedBackground" => "Highlight behind deleted code in a diff.",
            "DiffModifiedBackground" => "Highlight behind modified code in a diff.",
            "ControlDisabledForeground" => "Text and glyphs on controls that cannot currently be used.",
            "ControlHoverBackground" => "Control surface when the pointer is over it.",
            "ControlSelectionBackground" => "Highlight behind selected control content.",
            "TextBox.Selection" => "Selection highlight inside text input fields.",
            "WindowBackground" => "The main window's background surface.",
            "WindowForeground" => "Default text in the main window.",
            string key when key.StartsWith("Syntax", StringComparison.Ordinal) => "Syntax highlighting: " + ReadableName(key[6..]) + ".",
            string key when key.StartsWith("Roslyn", StringComparison.Ordinal) => "C# semantic highlighting: " + ReadableName(key[6..]) + ".",
            string key when key.StartsWith("TerminalAnsi", StringComparison.Ordinal) => "ANSI terminal palette slot " + key[12..] + ". Used by programs that output terminal colors.",
            string key when key.StartsWith("Dock.", StringComparison.Ordinal) => "Docking panels and document tabs: " + ReadableName(key[5..]) + ".",
            _ => ReadableName(role.Key) + "."
        };
        return role.Category + " · " + purpose + (role.IsColorToken
            ? " Shared palette token; controls inherit it unless overridden." : string.Empty);
    }

    public static IReadOnlyList<IReadOnlyList<string>> BuildGroups(IReadOnlyList<ThemeResources> presets)
    {
        if (presets.Count == 0) return Array.Empty<IReadOnlyList<string>>();
        Dictionary<string, Color[]> colors = presets[0].ColorRoles.ToDictionary(role => role.Key,
            role => presets.Select(preset => preset.GetColor(role.Key)).ToArray(), StringComparer.Ordinal);
        List<List<string>> groups = new List<List<string>>();
        foreach (string key in colors.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            // Complete linkage prevents a chain of small differences from joining dissimilar colors.
            List<string>? group = groups.FirstOrDefault(candidate => candidate.All(member =>
                colors[key].Zip(colors[member]).All(pair => Similar(pair.First, pair.Second))));
            if (group is null) groups.Add(new List<string> { key });
            else group.Add(key);
        }
        return groups.OrderByDescending(group => group.Count).ThenBy(group => group[0], StringComparer.Ordinal)
            .Select(group => (IReadOnlyList<string>)group.ToArray()).ToArray();
    }

    public static bool Similar(Color first, Color second)
    {
        // Alpha must match: transparent overlays should never be grouped with opaque surfaces.
        int red = first.R - second.R;
        int green = first.G - second.G;
        int blue = first.B - second.B;
        return first.A == second.A && red * red + green * green + blue * blue <= 24 * 24;
    }

    public static bool Matches(string query, params string[] fields)
    {
        string searchable = Normalize(string.Join(" ", fields));
        // All terms must match, in any order; punctuation and CamelCase do not get in the way.
        return Normalize(ReadableName(query)).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(term => searchable.Contains(term, StringComparison.Ordinal));
    }

    private static string Normalize(string text)
    {
        string normalized = Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9#]+", " ");
        return normalized.Replace("foreground", "foreground text", StringComparison.Ordinal)
            .Replace("background", "background surface", StringComparison.Ordinal)
            .Replace("mouseover", "mouseover hover", StringComparison.Ordinal)
            .Replace("mouse over", "mouse over hover", StringComparison.Ordinal)
            .Replace("selected", "selected selection", StringComparison.Ordinal);
    }
}
