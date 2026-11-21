using System.IO;
using System.Text.Json;

namespace KaneCode.Services.Ai.Tools;

internal sealed class TransferFileTool(
    Func<string?> projectRootProvider,
    bool move,
    ExternalContextDirectoryRegistry? externalContextDirectoryRegistry = null) : IAgentTool
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
            "type": "object",
            "properties": {
                "sourcePath": {
                    "type": "string",
                    "description": "The existing file to transfer, as a project-relative path or an absolute path inside the loaded project or an attached external context folder."
                },
                "destinationPath": {
                    "type": "string",
                    "description": "The new file path inside the loaded project or an attached external context folder. Use an absolute path for external files. The parent directory must already exist and the destination must be unused."
                }
            },
            "required": ["sourcePath", "destinationPath"]
        }
        """).RootElement.Clone();

    public string Name => move ? "move_file" : "copy_file";

    public string Category => "Write Files";

    public string Description => move
        ? "Move a file to a new path in the loaded project or an attached external context folder."
        : "Copy a file to a new path in the loaded project or an attached external context folder.";

    public JsonElement ParametersSchema => Schema;

    public bool RequiresConfirmation => true;

    public Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string? source = ReadPath(arguments, "sourcePath");
        if (source is null)
        {
            return Task.FromResult(ToolCallResult.Fail("sourcePath must be a nonempty string."));
        }

        string? destination = ReadPath(arguments, "destinationPath");
        if (destination is null)
        {
            return Task.FromResult(ToolCallResult.Fail("destinationPath must be a nonempty string."));
        }

        try
        {
            string root = AgentToolPathResolver.GetProjectRootDirectory(projectRootProvider);
            IReadOnlyList<string>? externalRoots = externalContextDirectoryRegistry?.GetAllowedDirectories();
            string sourcePath = AgentToolPathResolver.ResolvePath(() => root, source, externalRoots, nuGetCacheRoot: string.Empty);
            string destinationPath = AgentToolPathResolver.ResolvePath(() => root, destination, externalRoots, nuGetCacheRoot: string.Empty);

            if (!File.Exists(sourcePath))
            {
                return Task.FromResult(ToolCallResult.Fail($"Source file not found: {source}"));
            }

            if (File.Exists(destinationPath) || Directory.Exists(destinationPath))
            {
                return Task.FromResult(ToolCallResult.Fail($"Destination already exists: {destination}"));
            }

            string? destinationDirectory = Path.GetDirectoryName(destinationPath);
            if (destinationDirectory is null || !Directory.Exists(destinationDirectory))
            {
                return Task.FromResult(ToolCallResult.Fail($"Destination directory not found: {destination}"));
            }

            EnsureNoLinks(sourcePath);
            EnsureNoLinks(destinationDirectory);
            cancellationToken.ThrowIfCancellationRequested();

            if (move)
            {
                File.Move(sourcePath, destinationPath, overwrite: false);
                return Task.FromResult(ToolCallResult.Ok($"Moved file '{sourcePath}' to '{destinationPath}'."));
            }

            File.Copy(sourcePath, destinationPath, overwrite: false);
            return Task.FromResult(ToolCallResult.Ok($"Copied file '{sourcePath}' to '{destinationPath}'."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or NotSupportedException)
        {
            return Task.FromResult(ToolCallResult.Fail(ex.Message));
        }
    }

    private static string? ReadPath(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty(name, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? path = value.GetString();
        return string.IsNullOrWhiteSpace(path) ? null : path.Trim();
    }

    private static void EnsureNoLinks(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"File transfers through symbolic links or junctions are unsupported: {current}");
            }
        }
    }
}
