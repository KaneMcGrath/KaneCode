using System.Text.Json;

namespace KaneCode.Services.Ai.Tools;

internal abstract class ProgramTool(AgentProgramSession session) : IAgentTool
{
    protected AgentProgramRun Run => session.Current;
    public abstract string Name { get; }
    public abstract string Description { get; }
    public string Category => "Computer Use";
    public virtual JsonElement ParametersSchema { get; } = JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone();
    public abstract Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default);
}

internal sealed class StopProgramTool(AgentProgramSession session) : ProgramTool(session)
{
    public override string Name => "stop_program";
    public override string Description => "Stop the program launched by run and report its final output.";
    public override Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
        => Run.StopAsync();
}

internal sealed class ProgramStatusTool(AgentProgramSession session) : ProgramTool(session)
{
    public override string Name => "program_status";
    public override string Description => "Get the launched program's running state, exit code when available, and recent stdout/stderr.";
    public override Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
        => Task.FromResult(Run.Status());
}

internal sealed class ScreenshotProgramTool(AgentProgramSession session) : ProgramTool(session)
{
    public override string Name => "screenshot_program";
    public override string Description => "Capture the launched app's visible window client area as an image. Coordinates are relative to the top-left pixel.";
    public override Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
        => Task.Run(() => Run.FindWindow().Capture(), cancellationToken).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
}

internal sealed class InputProgramTool(AgentProgramSession session) : ProgramTool(session)
{
    public override string Name => "input_program";
    public override string Description => "Send one click, text string, or navigation key to the launched app. Use screenshot_program before clicking and again to inspect the result.";
    public override JsonElement ParametersSchema { get; } = JsonDocument.Parse("""
        {
          "type":"object",
          "properties":{
            "action":{"type":"string","enum":["click","text","key"]},
            "x":{"type":"integer","description":"Client pixel X for click."},
            "y":{"type":"integer","description":"Client pixel Y for click."},
            "text":{"type":"string","description":"Unicode text for the focused control.","maxLength":2048},
            "key":{"type":"string","enum":["Tab","Enter","Escape","Space","Backspace","Delete","Left","Up","Right","Down","Home","End"]}
          },
          "required":["action"]
        }
        """).RootElement.Clone();

    public override Task<ToolCallResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProgramWindow window = Run.FindWindow();
        switch (arguments.GetProperty("action").GetString())
        {
            case "click":
                window.Click(arguments.GetProperty("x").GetInt32(), arguments.GetProperty("y").GetInt32());
                break;
            case "text":
                string? text = arguments.GetProperty("text").GetString();
                if (string.IsNullOrEmpty(text) || text.Length > 2048)
                    return Task.FromResult(ToolCallResult.Fail("Supply between 1 and 2048 characters."));
                window.Type(text, cancellationToken);
                break;
            case "key":
                window.Key(arguments.GetProperty("key").GetString());
                break;
            default:
                return Task.FromResult(ToolCallResult.Fail("Choose click, text or key."));
        }
        return Task.FromResult(ToolCallResult.Ok("Input queued for the program window."));
    }
}
