using System.IO;
using System.Text.Json;

namespace KaneCode.Services.Ai.Tools;

/// <summary>
/// Agent tool that deletes a file by path.
/// Supports both absolute paths and paths relative to the loaded project root.
/// </summary>
internal sealed class DeleteFileTool : IAgentTool
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
            "type": "object",
            "properties": {
                "filePath": {
                    "type": "string",
                    "description": "The path to the file to delete. Use a project-relative path or an absolute path inside the project or an attached external context folder."
                }
            },
            "required": ["filePath"]
        }
        """).RootElement.Clone();

    private readonly Func<string?> _projectRootProvider;

    private readonly ExternalContextDirectoryRegistry? _externalContextDirectoryRegistry;

    public DeleteFileTool(Func<string?> projectRootProvider, ExternalContextDirectoryRegistry? externalContextDirectoryRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(projectRootProvider);
        _projectRootProvider = projectRootProvider;
        _externalContextDirectoryRegistry = externalContextDirectoryRegistry;
    }

    public string Name => "delete";

    public string Category => "Write Files";

    public string Description => "Delete a file by path.";

    public JsonElement ParametersSchema => Schema;

    public bool RequiresConfirmation => true;

    public Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!arguments.TryGetProperty("filePath", out JsonElement filePathElement) ||
            string.IsNullOrWhiteSpace(filePathElement.GetString()))
        {
            return Task.FromResult(ToolCallResult.Fail("Missing required parameter: filePath"));
        }

        string filePath = filePathElement.GetString()!.Trim();
        string resolvedPath;

        IReadOnlyList<string>? externalRoots = _externalContextDirectoryRegistry?.GetAllowedDirectories();

        try
        {
            resolvedPath = AgentToolPathResolver.ResolvePath(_projectRootProvider, filePath, externalRoots);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Task.FromResult(ToolCallResult.Fail(ex.Message));
        }

        if (Directory.Exists(resolvedPath))
        {
            return Task.FromResult(ToolCallResult.Fail($"Path is a directory, not a file: {filePath}"));
        }

        if (!File.Exists(resolvedPath))
        {
            return Task.FromResult(ToolCallResult.Fail($"File not found: {filePath}"));
        }

        try
        {
            File.Delete(resolvedPath);
            return Task.FromResult(ToolCallResult.Ok($"Deleted file '{resolvedPath}'."));
        }
        catch (IOException ex)
        {
            return Task.FromResult(ToolCallResult.Fail($"IO error deleting file: {ex.Message}"));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult(ToolCallResult.Fail($"Access denied: {ex.Message}"));
        }
    }
}
