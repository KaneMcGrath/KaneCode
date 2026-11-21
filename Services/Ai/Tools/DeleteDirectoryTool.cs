using System.IO;
using System.Text.Json;

namespace KaneCode.Services.Ai.Tools;

/// <summary>
/// Agent tool that deletes a directory by path.
/// Supports both absolute paths and paths relative to the loaded project root.
/// </summary>
internal sealed class DeleteDirectoryTool : IAgentTool
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
            "type": "object",
            "properties": {
                "directoryPath": {
                    "type": "string",
                    "description": "The directory path to delete. Use a project-relative path or an absolute path inside the project or an attached external context folder."
                },
                "recursive": {
                    "type": "boolean",
                    "description": "Set to true to delete a non-empty directory and all of its contents. Defaults to false."
                }
            },
            "required": ["directoryPath"]
        }
        """).RootElement.Clone();

    private readonly Func<string?> _projectRootProvider;

    private readonly ExternalContextDirectoryRegistry? _externalContextDirectoryRegistry;

    public DeleteDirectoryTool(Func<string?> projectRootProvider, ExternalContextDirectoryRegistry? externalContextDirectoryRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(projectRootProvider);
        _projectRootProvider = projectRootProvider;
        _externalContextDirectoryRegistry = externalContextDirectoryRegistry;
    }

    public string Name => "delete_directory";

    public string Category => "Write Files";

    public string Description => "Delete a directory by path. Use recursive=true to remove non-empty directories.";

    public JsonElement ParametersSchema => Schema;

    public bool RequiresConfirmation => true;

    public Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!arguments.TryGetProperty("directoryPath", out JsonElement directoryPathElement) ||
            string.IsNullOrWhiteSpace(directoryPathElement.GetString()))
        {
            return Task.FromResult(ToolCallResult.Fail("Missing required parameter: directoryPath"));
        }

        string directoryPath = directoryPathElement.GetString()!.Trim();
        bool recursive = arguments.TryGetProperty("recursive", out JsonElement recursiveElement) &&
            recursiveElement.ValueKind is JsonValueKind.True or JsonValueKind.False &&
            recursiveElement.GetBoolean();
        string resolvedPath;
        string projectRoot;
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        IReadOnlyList<string>? externalRoots = _externalContextDirectoryRegistry?.GetAllowedDirectories();

        try
        {
            projectRoot = AgentToolPathResolver.GetProjectRootDirectory(_projectRootProvider);
            resolvedPath = AgentToolPathResolver.ResolvePath(_projectRootProvider, directoryPath, externalRoots);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Task.FromResult(ToolCallResult.Fail(ex.Message));
        }

        if (externalRoots?.Any(root => string.Equals(
            Path.TrimEndingDirectorySeparator(resolvedPath), Path.TrimEndingDirectorySeparator(root), pathComparison)) == true)
        {
            return Task.FromResult(ToolCallResult.Fail("An attached external context folder root cannot be renamed or deleted."));
        }

        if (string.Equals(
            Path.TrimEndingDirectorySeparator(resolvedPath),
            Path.TrimEndingDirectorySeparator(projectRoot),
            pathComparison))
        {
            return Task.FromResult(ToolCallResult.Fail("Deleting the loaded project root directory is not allowed."));
        }

        if (File.Exists(resolvedPath))
        {
            return Task.FromResult(ToolCallResult.Fail($"Path is a file, not a directory: {directoryPath}"));
        }

        if (!Directory.Exists(resolvedPath))
        {
            return Task.FromResult(ToolCallResult.Fail($"Directory not found: {directoryPath}"));
        }

        try
        {
            Directory.Delete(resolvedPath, recursive);
            return Task.FromResult(ToolCallResult.Ok($"Deleted directory '{resolvedPath}'."));
        }
        catch (IOException ex)
        {
            return Task.FromResult(ToolCallResult.Fail($"IO error deleting directory: {ex.Message}"));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult(ToolCallResult.Fail($"Access denied: {ex.Message}"));
        }
    }
}
