using System.IO;
using System.Text.Json;

namespace KaneCode.Services.Ai;

/// <summary>
/// Manages persistence of auto-context file rules. When a new AI conversation
/// is created, files matching these rules are automatically added as context.
/// </summary>
internal static class AutoContextSettingsManager
{
    private static readonly string SettingsDirectory = PortablePathProvider.BaseDirectory;

    private static readonly string SettingsFilePath = Path.Combine(SettingsDirectory, "auto-context.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// Loads the saved auto-context rules. Returns an empty list on failure.
    /// </summary>
    public static List<string> Load()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return [];
        }

        try
        {
            string json = File.ReadAllText(SettingsFilePath);
            AutoContextSettingsDto? dto = JsonSerializer.Deserialize<AutoContextSettingsDto>(json);
            return dto?.Rules ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Directories never searched when resolving bare-filename rules.
    /// </summary>
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea",
        "bin", "obj",
        "node_modules", ".npm",
        "packages", ".nuget",
        "__pycache__", ".venv", "venv",
    };

    /// <summary>
    /// Resolves the auto-context rules that match files under the given project root
    /// and returns the absolute file paths to attach as context. Bare filenames
    /// (e.g. "agents.md") are searched recursively from the root, skipping common
    /// noise directories; relative paths (e.g. "docs/notes.md") resolve to an exact
    /// location relative to the root. Rules whose target does not exist are ignored.
    /// </summary>
    public static IReadOnlyList<string> ResolveRuleMatches(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);

        List<string> matches = [];

        foreach (string rule in Load())
        {
            string trimmedRule = rule.Trim();
            if (string.IsNullOrWhiteSpace(trimmedRule))
            {
                continue;
            }

            bool containsSeparator = trimmedRule.Contains(Path.DirectorySeparatorChar)
                || trimmedRule.Contains(Path.AltDirectorySeparatorChar);

            if (containsSeparator || Path.IsPathRooted(trimmedRule))
            {
                // Relative or absolute path — resolve exact location
                string fullPath = Path.IsPathRooted(trimmedRule)
                    ? Path.GetFullPath(trimmedRule)
                    : Path.GetFullPath(Path.Combine(projectRoot, trimmedRule));

                if (File.Exists(fullPath))
                {
                    matches.Add(fullPath);
                }
            }
            else
            {
                // Bare filename — search recursively from the project root
                try
                {
                    foreach (string path in Directory.EnumerateFiles(projectRoot, trimmedRule, SearchOption.AllDirectories))
                    {
                        if (IsInSkippedDirectory(path))
                        {
                            continue;
                        }

                        matches.Add(path);
                    }
                }
                catch (IOException)
                {
                    // Skip directories we can't enumerate
                }
                catch (UnauthorizedAccessException)
                {
                    // Skip directories we can't access
                }
            }
        }

        return matches;
    }

    private static bool IsInSkippedDirectory(string path)
    {
        string[] parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (string part in parts)
        {
            if (SkippedDirectories.Contains(part))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Persists the given auto-context rules to disk.
    /// </summary>
    public static void Save(IReadOnlyList<string> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        try
        {
            Directory.CreateDirectory(SettingsDirectory);

            var dto = new AutoContextSettingsDto
            {
                Rules = [.. rules.Where(r => !string.IsNullOrWhiteSpace(r))]
            };

            string json = JsonSerializer.Serialize(dto, JsonOptions);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch (IOException)
        {
            // Best effort
        }
    }

    private sealed class AutoContextSettingsDto
    {
        public List<string> Rules { get; set; } = [];
    }
}
