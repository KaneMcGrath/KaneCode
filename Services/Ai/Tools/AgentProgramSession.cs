using System.IO;

namespace KaneCode.Services.Ai.Tools;

internal sealed class AgentProgramSession(BuildService buildService, Func<string?> workspace)
{
    private readonly object _gate = new();
    private AgentProgramRun? _current;

    public AgentProgramRun Current
    {
        get
        {
            lock (_gate)
            {
                if (_current is null || !string.Equals(_current.Workspace, workspace(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("No agent-launched program for the current workspace.");
                return _current;
            }
        }
    }

    public AgentProgramRun Start(string project, string? args, string? configuration)
    {
        lock (_gate)
        {
            if (_current is { Completion.IsCompleted: false } &&
                string.Equals(_current.Workspace, workspace(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A program is already running. Use stop_program before launching again.");
            _current = new AgentProgramRun(buildService, workspace(), project, args, configuration);
            return _current;
        }
    }
}

internal sealed class AgentProgramRun
{
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly Queue<string> _lines = new();
    private int _launcherId;
    public string? Workspace { get; }
    public string Project { get; }
    public Task<int> Completion { get; }

    public AgentProgramRun(BuildService service, string? workspace, string project, string? args, string? configuration)
    {
        Workspace = workspace;
        Project = project;
        Completion = RunAsync(service, args, configuration);
    }

    private async Task<int> RunAsync(BuildService service, string? args, string? configuration)
    {
        try
        {
            return await service.RunProjectAsync(Project, args, configuration, cancellationToken: _stop.Token,
                onOutput: AddLine, onProcessStarted: id => Volatile.Write(ref _launcherId, id)).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            AddLine(error.Message);
            return -1;
        }
        finally
        {
            lock (_gate)
            {
                Volatile.Write(ref _launcherId, 0);
                _stop.Dispose();
            }
        }
    }

    private void AddLine(string line)
    {
        lock (_gate)
        {
            if (_lines.Count == 500) _lines.Dequeue();
            _lines.Enqueue(line.Length <= 2048 ? line : line[..2048] + "…");
        }
    }

    public ToolCallResult Status(bool failOnError = false)
    {
        lock (_gate)
        {
            int? code = Completion.IsCompletedSuccessfully ? Completion.Result : null;
            string state = code.HasValue ? $"exited with code {code}" : "is running";
            string summary = $"{Path.GetFileName(Project)} {state}.\n" + string.Join("\n", _lines);
            return failOnError && code is not (null or 0) ? ToolCallResult.Fail(summary) : ToolCallResult.Ok(summary);
        }
    }

    public async Task<ToolCallResult> StopAsync()
    {
        lock (_gate)
        {
            if (_launcherId != 0) _stop.Cancel();
        }
        await Completion.ConfigureAwait(false);
        return Status();
    }

    public ProgramWindow FindWindow()
    {
        int launcher = Volatile.Read(ref _launcherId);
        if (launcher == 0) throw new InvalidOperationException("The program is not running.");
        ProgramWindow window = ProgramWindow.Find(launcher, Project);
        if (Volatile.Read(ref _launcherId) != launcher)
            throw new InvalidOperationException("The program exited.");
        return window;
    }
}
