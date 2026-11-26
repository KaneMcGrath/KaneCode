using System.Text.Json;
using System.IO;

namespace KaneCode.Services.Ai.Tools;

internal sealed class RunDotnetTool(AgentProgramSession session, Func<string?> workspace, Func<string?> selectedProject) : IAgentTool
{
    public string Name => "run";
    public string Category => "Computer Use";
    public string Description => "Launch the selected .NET project and wait before continuing the conversation. " +
        "The app stays available to program_status, screenshot_program, input_program and stop_program.";

    public JsonElement ParametersSchema { get; } = JsonDocument.Parse("""
        {
          "type":"object",
          "properties":{
            "project":{"type":"string","description":"Project file in the loaded workspace. Defaults to the selected run target."},
            "arguments":{"type":"string","description":"Command-line arguments passed to the application."},
            "configuration":{"type":"string","enum":["Debug","Release"]},
            "wait":{"type":"number","minimum":0,"description":"Seconds to pause after launch. Defaults to 2. Zero returns immediately."},
            "close_after_wait":{"type":"boolean","default":false,"description":"Stop the launched program after the wait if it is still running."}
          }
        }
        """).RootElement.Clone();

    public async Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string root = AgentToolPathResolver.GetProjectRootDirectory(workspace);
        string? project = arguments.TryGetProperty("project", out JsonElement path)
            ? path.GetString() : selectedProject() ?? workspace();
        if (string.IsNullOrWhiteSpace(project))
            return ToolCallResult.Fail("Select a runnable project or specify its .csproj path.");

        project = Path.GetFullPath(project, root);
        if (File.Exists(project) && string.Equals(project, workspace(), StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(project) is ".sln" or ".slnx")
            project = selectedProject() ?? project;
        if (Directory.Exists(project) && string.Equals(project, root, StringComparison.OrdinalIgnoreCase))
        {
            string[] projects = Directory.GetFiles(project, "*.csproj", SearchOption.TopDirectoryOnly);
            if (projects.Length == 1) project = projects[0];
        }
        string relative = Path.GetRelativePath(root, project);
        if (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || !project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(project))
            return ToolCallResult.Fail("Choose an existing .csproj file inside the loaded workspace.");

        double seconds = 2;
        if (arguments.TryGetProperty("wait", out JsonElement wait) &&
            (wait.ValueKind != JsonValueKind.Number || !wait.TryGetDouble(out seconds) ||
             !double.IsFinite(seconds) || seconds < 0 || seconds > int.MaxValue / 1000.0))
            return ToolCallResult.Fail("wait must be a nonnegative duration in seconds within the supported timer range.");

        string? configuration = arguments.TryGetProperty("configuration", out JsonElement config) ? config.GetString() : null;
        if (configuration is not (null or "Debug" or "Release"))
            return ToolCallResult.Fail("configuration must be Debug or Release.");
        bool close = arguments.TryGetProperty("close_after_wait", out JsonElement closeValue) && closeValue.GetBoolean();
        string? programArgs = arguments.TryGetProperty("arguments", out JsonElement args) ? args.GetString() : null;
        AgentProgramRun run = session.Start(project, programArgs, configuration);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken).ConfigureAwait(false);
            if (close && !run.Completion.IsCompleted)
                return await run.StopAsync().ConfigureAwait(false);
            return run.Status(failOnError: true);
        }
        catch (OperationCanceledException)
        {
            await run.StopAsync().ConfigureAwait(false);
            throw;
        }
    }
}
