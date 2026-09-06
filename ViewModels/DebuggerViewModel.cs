using KaneCode.Infrastructure;
using KaneCode.Models;
using KaneCode.Services.Debugging;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Threading;

namespace KaneCode.ViewModels;

internal sealed class DebuggerViewModel : ObservableObject, IDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Func<CancellationToken, Task<DebugLaunchTarget>> _prepareLaunch;
    private readonly Func<bool> _canLaunch;
    private readonly Action<string, int> _navigate;
    private readonly DebuggerSettings _settings;
    private readonly bool _persistSettings;
    private readonly SemaphoreSlim _breakpointSync = new(1, 1);
    private readonly HashSet<string> _sentSources = new(StringComparer.OrdinalIgnoreCase);
    private DebugAdapterClient? _client;
    private CancellationTokenSource? _session;
    private JsonElement _capabilities;
    private bool _configured;
    private bool _motionPending;
    private bool _stopping;
    private bool _attached;
    private bool _detaching;
    private bool _disposed;
    private int _generation;
    private int _threadSelectionVersion;
    private int _frameSelectionVersion;
    private string? _temporaryFile;
    private int _temporaryLine;

    public DebuggerViewModel(Func<CancellationToken, Task<DebugLaunchTarget>> prepareLaunch, Func<bool> canLaunch, Action<string, int> navigate, DebuggerSettings? settings = null)
    {
        _prepareLaunch = prepareLaunch;
        _canLaunch = canLaunch;
        _navigate = navigate;
        _persistSettings = settings is null;
        _settings = settings ?? DebuggerSettings.Load();
        _adapterPath = _settings.AdapterPath;
        _justMyCode = _settings.JustMyCode;
        _stopAtEntry = _settings.StopAtEntry;
        FunctionBreakpoints = _settings.FunctionBreakpoints;
        foreach (SourceBreakpoint breakpoint in _settings.Breakpoints.Where(b => Path.IsPathRooted(b.FilePath))) AddBreakpoint(breakpoint);
        foreach (string watch in _settings.Watches) Watches.Add(new DebugVariable { Name = watch, Value = "Not paused" });
        StartCommand = new RelayCommand(async _ => await GuardAsync(() => IsPaused ? ResumeAsync("continue") : StartAsync()), _ => CanResume || (!IsActive && _canLaunch()));
        PauseCommand = new RelayCommand(async _ => await GuardAsync(PauseAsync), _ => IsActive && !IsPaused && _configured && !_motionPending);
        StopCommand = new RelayCommand(async _ => await GuardAsync(() => StopAsync(!_attached)), _ => IsActive && !_stopping);
        DetachCommand = new RelayCommand(async _ => await GuardAsync(() => StopAsync(false)), _ => IsActive && _attached && _configured && !_stopping);
        RestartCommand = new RelayCommand(async _ => await GuardAsync(async () => { await StopAsync(!_attached); await StartAsync(); }), _ => IsActive && !_attached && !_stopping);
        StepOverCommand = new RelayCommand(async _ => await GuardAsync(() => ResumeAsync("next")), _ => CanResume);
        StepIntoCommand = new RelayCommand(async _ => await GuardAsync(() => ResumeAsync("stepIn")), _ => CanResume);
        StepOutCommand = new RelayCommand(async _ => await GuardAsync(() => ResumeAsync("stepOut")), _ => CanResume);
        AttachCommand = new RelayCommand(async _ => await GuardAsync(() => StartAsync(int.Parse(AttachProcessId))), _ => !IsActive && _canLaunch() && int.TryParse(AttachProcessId, out int id) && id > 0);
        RemoveBreakpointCommand = new RelayCommand(p => { if (p is SourceBreakpoint b) RemoveBreakpoint(b); });
        ClearBreakpointsCommand = new RelayCommand(_ => { foreach (SourceBreakpoint b in Breakpoints.ToArray()) RemoveBreakpoint(b); });
        AddWatchCommand = new RelayCommand(async _ => await GuardAsync(AddWatchAsync), _ => !string.IsNullOrWhiteSpace(WatchExpression));
        RemoveWatchCommand = new RelayCommand(p => { if (p is DebugVariable v) { Watches.Remove(v); SaveSettings(); } });
        EvaluateCommand = new RelayCommand(async _ => await GuardAsync(EvaluateAsync), _ => CanInspect && !string.IsNullOrWhiteSpace(ConsoleExpression));
        SetVariableCommand = new RelayCommand(async _ => await GuardAsync(SetVariableAsync), _ => CanInspect && Supports("supportsSetVariable") && SelectedVariable?.ParentReference > 0 && SelectedVariable.Generation == _generation);
        ApplyFunctionsCommand = new RelayCommand(async _ => await GuardAsync(SyncFunctionsAsync), _ => _configured && Supports("supportsFunctionBreakpoints"));
        ClearOutputCommand = new RelayCommand(_ => Output = "");
    }

    public event Action? StateChanged;
    public event Action? ShowRequested;
    public ObservableCollection<SourceBreakpoint> Breakpoints { get; } = [];
    public ObservableCollection<DebugThread> Threads { get; } = [];
    public ObservableCollection<DebugStackFrame> Frames { get; } = [];
    public ObservableCollection<DebugVariable> Variables { get; } = [];
    public ObservableCollection<DebugVariable> Watches { get; } = [];
    public ObservableCollection<DebugExceptionFilter> ExceptionFilters { get; } = [];
    public ICommand StartCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand DetachCommand { get; }
    public ICommand RestartCommand { get; }
    public ICommand StepOverCommand { get; }
    public ICommand StepIntoCommand { get; }
    public ICommand StepOutCommand { get; }
    public ICommand AttachCommand { get; }
    public ICommand RemoveBreakpointCommand { get; }
    public ICommand ClearBreakpointsCommand { get; }
    public ICommand AddWatchCommand { get; }
    public ICommand RemoveWatchCommand { get; }
    public ICommand EvaluateCommand { get; }
    public ICommand SetVariableCommand { get; }
    public ICommand ApplyFunctionsCommand { get; }
    public ICommand ClearOutputCommand { get; }

    private bool _isActive;
    public bool IsActive { get => _isActive; private set { SetProperty(ref _isActive, value); ChangedState(); } }
    private bool _isPaused;
    public bool IsPaused { get => _isPaused; private set { SetProperty(ref _isPaused, value); ChangedState(); } }
    public bool CanInspect => IsPaused && !_motionPending && !_stopping;
    private bool CanResume => CanInspect && SelectedThread is not null;
    public bool CanConfigure => !IsActive;
    private string _status = "Ready";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    private string _output = "";
    public string Output { get => _output; private set => SetProperty(ref _output, value); }
    private string _adapterPath;
    public string AdapterPath { get => _adapterPath; set { SetProperty(ref _adapterPath, value); SaveSettings(); } }
    private bool _justMyCode;
    public bool JustMyCode { get => _justMyCode; set { SetProperty(ref _justMyCode, value); SaveSettings(); } }
    private bool _stopAtEntry;
    public bool StopAtEntry { get => _stopAtEntry; set { SetProperty(ref _stopAtEntry, value); SaveSettings(); } }
    public string AttachProcessId { get; set; } = "";
    public string WatchExpression { get; set; } = "";
    public string ConsoleExpression { get; set; } = "";
    public string FunctionBreakpoints { get; set; } = "";
    public string NewVariableValue { get; set; } = "";
    public DebugVariable? SelectedVariable { get; set; }
    public string? ExecutionFile => IsPaused ? SelectedFrame?.FilePath : null;
    public int ExecutionLine => IsPaused ? SelectedFrame?.Line ?? 0 : 0;

    private DebugThread? _selectedThread;
    public DebugThread? SelectedThread
    {
        get => _selectedThread;
        set { if (SetProperty(ref _selectedThread, value) && value is not null) _ = GuardAsync(() => LoadFramesAsync(value)); }
    }
    private DebugStackFrame? _selectedFrame;
    public DebugStackFrame? SelectedFrame
    {
        get => _selectedFrame;
        set
        {
            if (!SetProperty(ref _selectedFrame, value)) return;
            StateChanged?.Invoke();
            if (value is not null) _ = GuardAsync(() => LoadScopesAsync(value));
        }
    }

    private void ChangedState()
    {
        OnPropertyChanged(nameof(CanInspect));
        OnPropertyChanged(nameof(CanConfigure));
        CommandManager.InvalidateRequerySuggested();
        StateChanged?.Invoke();
    }

    public void AppendOutput(string text)
    {
        if (!_dispatcher.CheckAccess()) { _dispatcher.BeginInvoke(() => AppendOutput(text)); return; }
        if (_disposed) return;
        string combined = Output + text;
        Output = combined.Length > 200_000 ? combined[^200_000..] : combined;
    }

    public async Task GuardAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status = ex.Message; AppendOutput("Debugger: " + ex.Message + Environment.NewLine); ShowRequested?.Invoke(); }
    }

    private bool Supports(string name) => _capabilities.ValueKind == JsonValueKind.Object && _capabilities.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
    private static string Text(JsonElement item, string name) => item.TryGetProperty(name, out JsonElement value) ? value.ToString() : "";
    private static int Number(JsonElement item, string name) => item.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number) ? number : 0;
    private Task<JsonElement> RequestAsync(string command, object? args = null) => (_client ?? throw new InvalidOperationException("No debugger session.")).RequestAsync(command, args, _session?.Token ?? default);

    private async Task StartAsync(int? processId = null)
    {
        if (IsActive) return;
        IsActive = true;
        _attached = processId.HasValue;
        _detaching = false;
        _session = new CancellationTokenSource();
        CancellationToken token = _session.Token;
        ShowRequested?.Invoke();
        Status = "Preparing debugger...";
        try
        {
            string adapter = await DebugAdapterInstaller.EnsureInstalledAsync(AdapterPath, AppendOutput, token);
            token.ThrowIfCancellationRequested();
            DebugLaunchTarget? target = processId.HasValue ? null : await _prepareLaunch(token);
            token.ThrowIfCancellationRequested();
            DebugAdapterClient client = DebugAdapterClient.Create(adapter, AppendOutput);
            _client = client;
            TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
            client.EventReceived += (name, body) =>
            {
                if (name == "initialized") initialized.TrySetResult();
                _dispatcher.BeginInvoke(() => { if (_client == client) _ = GuardAsync(() => HandleEventAsync(name, body)); });
            };
            client.ConnectionClosed += ex =>
            {
                initialized.TrySetException(ex);
                _dispatcher.BeginInvoke(() =>
                {
                    if (_client != client) return;
                    AppendOutput("Debugger disconnected: " + ex.Message + "\n");
                    if (!_stopping) EndSession();
                });
            };
            client.Start();
            _capabilities = await RequestAsync("initialize", new { clientID = "KaneCode", clientName = "KaneCode", adapterID = "coreclr",
                pathFormat = "path", linesStartAt1 = true, columnsStartAt1 = true, supportsVariableType = true,
                supportsRunInTerminalRequest = false, supportsVariablePaging = false });
            token.ThrowIfCancellationRequested();
            LoadExceptionFilters();
            Task<JsonElement> launch = processId.HasValue
                ? RequestAsync("attach", new { processId = processId.Value, justMyCode = JustMyCode })
                : RequestAsync("launch", new { program = target!.Program, cwd = target.WorkingDirectory, args = target.Arguments,
                    env = target.Environment, stopAtEntry = StopAtEntry, justMyCode = JustMyCode, console = "internalConsole" });
            try
            {
                Task first = await Task.WhenAny(initialized.Task, launch);
                if (first == launch) await launch; // Surface launch failures without waiting for an initialized event that will never arrive.
                await initialized.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
                token.ThrowIfCancellationRequested();
                _configured = true;
                await SyncBreakpointsAsync();
                await SyncFunctionsAsync();
                await SyncExceptionsAsync();
                Status = processId.HasValue ? $"Attached to process {processId}" : "Running";
                await RequestAsync("configurationDone");
                await launch;
            }
            finally { if (!launch.IsCompletedSuccessfully) _ = launch.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); }
            ChangedState();
        }
        catch
        {
            if (_session?.Token == token) EndSession();
            throw;
        }
    }

    private async Task HandleEventAsync(string name, JsonElement body)
    {
        switch (name)
        {
            case "output": AppendOutput(Text(body, "output")); break;
            case "continued": ClearPausedState(); Status = "Running"; break;
            case "stopped":
                ClearPausedState();
                IsPaused = true;
                Status = "Paused: " + Text(body, "reason") + " " + Text(body, "description");
                ShowRequested?.Invoke();
                int generation = _generation;
                if (_temporaryFile is not null) { _temporaryFile = null; await SyncBreakpointsAsync(); }
                JsonElement threads = await RequestAsync("threads");
                if (!IsPaused || generation != _generation) return;
                foreach (JsonElement thread in threads.GetProperty("threads").EnumerateArray())
                    Threads.Add(new DebugThread(Number(thread, "id"), Text(thread, "name")));
                SelectedThread = Threads.FirstOrDefault(t => t.Id == Number(body, "threadId")) ?? Threads.FirstOrDefault();
                if (Text(body, "reason") == "exception" && Supports("supportsExceptionInfoRequest") && SelectedThread is not null)
                {
                    JsonElement exception = await RequestAsync("exceptionInfo", new { threadId = SelectedThread.Id });
                    if (generation == _generation) AppendOutput("Exception: " + exception.ToString() + "\n");
                }
                break;
            case "breakpoint":
                JsonElement updated = body.GetProperty("breakpoint");
                SourceBreakpoint? breakpoint = Breakpoints.FirstOrDefault(b => b.AdapterId == Number(updated, "id"));
                if (breakpoint is not null) UpdateBreakpoint(breakpoint, updated);
                StateChanged?.Invoke();
                break;
            case "exited": AppendOutput($"Process exited with code {Number(body, "exitCode")}.\n"); break;
            case "terminated": if (!_stopping) EndSession(); break;
        }
    }

    private void ClearPausedState()
    {
        _generation++;
        _motionPending = false;
        IsPaused = false;
        Threads.Clear(); Frames.Clear(); Variables.Clear();
        SelectedThread = null; SelectedFrame = null; SelectedVariable = null;
        foreach (DebugVariable watch in Watches) { watch.Value = "Not paused"; watch.Reference = 0; watch.Children.Clear(); watch.NotifyDisplayChanged(); }
    }

    private async Task PauseAsync()
    {
        _motionPending = true; ChangedState();
        try
        {
            JsonElement threads = await RequestAsync("threads");
            JsonElement[] list = threads.GetProperty("threads").EnumerateArray().ToArray();
            if (list.Length == 0) throw new InvalidOperationException("No running threads are available to pause.");
            await RequestAsync("pause", new { threadId = Number(list[0], "id") });
        }
        finally { _motionPending = false; ChangedState(); }
    }

    private async Task ResumeAsync(string command)
    {
        if (!CanResume) return;
        int thread = SelectedThread!.Id;
        int generation = _generation;
        _motionPending = true; ChangedState();
        try
        {
            await RequestAsync(command, new { threadId = thread, singleThread = false });
            // A new stopped event can arrive before the response to a fast step.
            if (generation == _generation) { ClearPausedState(); Status = "Running"; }
        }
        finally { _motionPending = false; ChangedState(); }
    }

    public async Task RunToCursorAsync(string file, int line)
    {
        if (!CanResume) return;
        _temporaryFile = file; _temporaryLine = line;
        try { await SyncBreakpointsAsync(); await ResumeAsync("continue"); }
        catch { _temporaryFile = null; await SyncBreakpointsAsync(); throw; }
    }

    private async Task LoadFramesAsync(DebugThread thread)
    {
        int selection = ++_threadSelectionVersion;
        int generation = _generation;
        Frames.Clear(); Variables.Clear(); SelectedFrame = null;
        if (!CanInspect) return;
        JsonElement result = await RequestAsync("stackTrace", new { threadId = thread.Id, startFrame = 0, levels = 200 });
        if (!CanInspect || generation != _generation || selection != _threadSelectionVersion) return;
        foreach (JsonElement frame in result.GetProperty("stackFrames").EnumerateArray())
            Frames.Add(new DebugStackFrame(Number(frame, "id"), Text(frame, "name"),
                frame.TryGetProperty("source", out JsonElement source) ? Text(source, "path") : null, Number(frame, "line"), Number(frame, "column")));
        SelectedFrame = Frames.FirstOrDefault();
    }

    private async Task LoadScopesAsync(DebugStackFrame frame)
    {
        int selection = ++_frameSelectionVersion;
        int generation = _generation;
        Variables.Clear();
        if (!CanInspect) return;
        if (!string.IsNullOrWhiteSpace(frame.FilePath) && File.Exists(frame.FilePath)) _navigate(frame.FilePath, Math.Max(1, frame.Line));
        StateChanged?.Invoke();
        JsonElement scopes = await RequestAsync("scopes", new { frameId = frame.Id });
        if (!CanInspect || generation != _generation || selection != _frameSelectionVersion) return;
        foreach (JsonElement scope in scopes.GetProperty("scopes").EnumerateArray())
        {
            DebugVariable variable = CreateVariable(scope, 0, generation);
            Variables.Add(variable);
            await ExpandVariableAsync(variable);
            if (!CanInspect || generation != _generation || selection != _frameSelectionVersion) return;
        }
        await RefreshWatchesAsync();
    }

    private static DebugVariable CreateVariable(JsonElement item, int parent, int generation)
    {
        DebugVariable variable = new() { Name = Text(item, "name"), Value = Text(item, "value"), Type = Text(item, "type"),
            Reference = Number(item, "variablesReference"), ParentReference = parent, Generation = generation };
        if (variable.Reference > 0) variable.Children.Add(new DebugVariable { Name = "Expand to inspect..." });
        return variable;
    }

    public async Task ExpandVariableAsync(DebugVariable variable)
    {
        if (!CanInspect || variable.Generation != _generation || variable.Reference == 0 || variable.Loaded) return;
        variable.Loaded = true;
        try
        {
            JsonElement result = await RequestAsync("variables", new { variablesReference = variable.Reference });
            if (!CanInspect || variable.Generation != _generation) return;
            variable.Children.Clear();
            foreach (JsonElement child in result.GetProperty("variables").EnumerateArray())
                variable.Children.Add(CreateVariable(child, variable.Reference, _generation));
        }
        catch { variable.Loaded = false; throw; }
    }

    private async Task AddWatchAsync()
    {
        string expression = WatchExpression.Trim();
        if (!Watches.Any(w => w.Name == expression)) Watches.Add(new DebugVariable { Name = expression, Value = "Not paused" });
        SaveSettings();
        await RefreshWatchesAsync();
    }

    private async Task RefreshWatchesAsync()
    {
        if (!CanInspect || SelectedFrame is null) return;
        int generation = _generation;
        DebugStackFrame frame = SelectedFrame;
        foreach (DebugVariable watch in Watches.ToArray())
        {
            DebugVariable replacement;
            try
            {
                JsonElement result = await RequestAsync("evaluate", new { expression = watch.Name, frameId = frame.Id, context = "watch" });
                replacement = new DebugVariable { Name = watch.Name, Value = Text(result, "result"), Type = Text(result, "type"), Reference = Number(result, "variablesReference"), Generation = generation };
                if (replacement.Reference > 0) replacement.Children.Add(new DebugVariable { Name = "Expand to inspect..." });
            }
            catch (InvalidOperationException ex) { replacement = new DebugVariable { Name = watch.Name, Value = ex.Message, Generation = generation }; }
            if (!CanInspect || generation != _generation || SelectedFrame != frame) return;
            int index = Watches.IndexOf(watch);
            if (index >= 0) Watches[index] = replacement;
        }
    }

    private async Task EvaluateAsync()
    {
        if (SelectedFrame is null) return;
        string expression = ConsoleExpression;
        int generation = _generation;
        JsonElement result = await RequestAsync("evaluate", new { expression, frameId = SelectedFrame.Id, context = "repl" });
        if (generation != _generation) return;
        AppendOutput($"> {expression}\n{Text(result, "result")}\n");
        await LoadScopesAsync(SelectedFrame);
    }

    private async Task SetVariableAsync()
    {
        DebugVariable variable = SelectedVariable!;
        JsonElement result = await RequestAsync("setVariable", new { variablesReference = variable.ParentReference, name = variable.Name, value = NewVariableValue });
        if (variable.Generation != _generation || !CanInspect) return;
        variable.Value = Text(result, "value"); variable.NotifyDisplayChanged();
        if (SelectedFrame is not null) await LoadScopesAsync(SelectedFrame);
    }

    public void ToggleBreakpoint(string file, int line)
    {
        file = Path.GetFullPath(file);
        SourceBreakpoint? existing = Breakpoints.FirstOrDefault(b => b.FilePath.Equals(file, StringComparison.OrdinalIgnoreCase) && (b.Line == line || b.BoundLine == line));
        if (existing is not null) RemoveBreakpoint(existing);
        else { AddBreakpoint(new SourceBreakpoint { FilePath = file, Line = line }); BreakpointsChanged(); }
    }

    private void AddBreakpoint(SourceBreakpoint breakpoint)
    {
        breakpoint.PropertyChanged += OnBreakpointChanged;
        Breakpoints.Add(breakpoint);
    }
    private void RemoveBreakpoint(SourceBreakpoint breakpoint)
    {
        breakpoint.PropertyChanged -= OnBreakpointChanged;
        Breakpoints.Remove(breakpoint);
        BreakpointsChanged();
    }
    private void OnBreakpointChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SourceBreakpoint.Enabled) or nameof(SourceBreakpoint.Line) or nameof(SourceBreakpoint.Condition)) BreakpointsChanged();
    }
    private void BreakpointsChanged()
    {
        SaveSettings(); StateChanged?.Invoke();
        if (_configured) _ = GuardAsync(SyncBreakpointsAsync);
    }

    private async Task SyncBreakpointsAsync()
    {
        DebugAdapterClient? client = _client;
        if (!_configured || client is null) return;
        await _breakpointSync.WaitAsync();
        try
        {
            if (_client != client || !_configured) return;
            string[] files = Breakpoints.Select(b => b.FilePath).Concat(_sentSources)
                .Concat(_temporaryFile is null ? [] : new[] { _temporaryFile }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (string file in files)
            {
                SourceBreakpoint[] breakpoints = Breakpoints.Where(b => b.Enabled && b.FilePath.Equals(file, StringComparison.OrdinalIgnoreCase)).ToArray();
                List<object> requests = breakpoints.Select(b => (object)new { line = b.Line, condition = b.Condition }).ToList();
                if (file == _temporaryFile) requests.Add(new { line = _temporaryLine });
                JsonElement result = await client.RequestAsync("setBreakpoints", new { source = new { path = file }, breakpoints = requests }, _session?.Token ?? default);
                if (_client != client) return;
                _sentSources.Add(file);
                JsonElement[] actual = result.GetProperty("breakpoints").EnumerateArray().ToArray();
                for (int index = 0; index < breakpoints.Length; index++)
                {
                    if (index < actual.Length) UpdateBreakpoint(breakpoints[index], actual[index]);
                }
                if (file == _temporaryFile && actual.Length > breakpoints.Length && actual[^1].GetProperty("verified").ValueKind != JsonValueKind.True)
                    throw new InvalidOperationException("The debugger could not bind the run-to-cursor breakpoint.");
            }
            foreach (SourceBreakpoint breakpoint in Breakpoints.Where(b => !b.Enabled)) { breakpoint.Verified = false; breakpoint.Message = "Disabled"; breakpoint.BoundLine = null; }
            StateChanged?.Invoke();
        }
        finally { _breakpointSync.Release(); }
    }

    private static void UpdateBreakpoint(SourceBreakpoint breakpoint, JsonElement actual)
    {
        breakpoint.AdapterId = Number(actual, "id");
        breakpoint.Verified = actual.TryGetProperty("verified", out JsonElement verified) && verified.ValueKind == JsonValueKind.True;
        breakpoint.BoundLine = Number(actual, "line") > 0 ? Number(actual, "line") : null;
        breakpoint.Message = Text(actual, "message");
        if (breakpoint.Message.Length == 0) breakpoint.Message = breakpoint.Verified ? $"Bound at line {breakpoint.BoundLine ?? breakpoint.Line}" : "Pending: source or symbols not loaded";
    }

    private void LoadExceptionFilters()
    {
        ExceptionFilters.Clear();
        if (!_capabilities.TryGetProperty("exceptionBreakpointFilters", out JsonElement filters)) return;
        foreach (JsonElement filter in filters.EnumerateArray())
        {
            DebugExceptionFilter option = new() { Id = Text(filter, "filter"), Label = Text(filter, "label"), Enabled = _settings.ExceptionFilters.Contains(Text(filter, "filter")) };
            option.PropertyChanged += (_, _) => { SaveSettings(); if (_configured) _ = GuardAsync(SyncExceptionsAsync); };
            ExceptionFilters.Add(option);
        }
    }
    private async Task SyncExceptionsAsync() => await RequestAsync("setExceptionBreakpoints", new { filters = ExceptionFilters.Where(f => f.Enabled).Select(f => f.Id).ToArray() });
    private async Task SyncFunctionsAsync()
    {
        if (!Supports("supportsFunctionBreakpoints")) return;
        SaveSettings();
        string[] names = FunctionBreakpoints.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        JsonElement result = await RequestAsync("setFunctionBreakpoints", new { breakpoints = names.Select(name => new { name }).ToArray() });
        if (names.Length > 0) AppendOutput("Function breakpoints: " + result.ToString() + "\n");
    }

    public async Task StopAsync(bool terminate)
    {
        if (_stopping) return;
        if (!terminate && !_attached && IsActive)
            throw new InvalidOperationException("NetCoreDbg cannot reliably detach an IDE-launched process on Windows. Use Stop, or attach to an independently started process.");
        _stopping = true; ChangedState();
        _detaching = !terminate;
        _session?.Cancel();
        try
        {
            if (_client is not null)
                await _client.RequestAsync("disconnect", new { terminateDebuggee = terminate }, timeout: TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is OperationCanceledException or EndOfStreamException)
        {
            // Some adapters close the connection after termination before replying to disconnect.
        }
        finally { EndSession(); _stopping = false; ChangedState(); }
    }

    public Task StopForShutdownAsync() => StopAsync(!_attached);

    private void EndSession()
    {
        _configured = false;
        _client?.Close(terminateChildren: !_attached && !_detaching); _client = null;
        _session?.Cancel(); _session?.Dispose(); _session = null;
        _sentSources.Clear(); _temporaryFile = null;
        ClearPausedState(); IsActive = false; Status = "Debugging stopped";
        foreach (SourceBreakpoint breakpoint in Breakpoints) { breakpoint.Verified = false; breakpoint.AdapterId = null; breakpoint.BoundLine = null; breakpoint.Message = breakpoint.Enabled ? "Pending" : "Disabled"; }
        StateChanged?.Invoke();
    }

    private void SaveSettings()
    {
        _settings.AdapterPath = AdapterPath; _settings.JustMyCode = JustMyCode; _settings.StopAtEntry = StopAtEntry;
        _settings.Breakpoints = Breakpoints.ToList(); _settings.Watches = Watches.Select(w => w.Name).ToList();
        if (ExceptionFilters.Count > 0) _settings.ExceptionFilters = ExceptionFilters.Where(f => f.Enabled).Select(f => f.Id).ToList();
        _settings.FunctionBreakpoints = FunctionBreakpoints;
        try { if (_persistSettings) _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppendOutput("Could not save debugger settings: " + ex.Message + "\n"); }
    }

    public void Dispose()
    {
        SaveSettings();
        _disposed = true;
        EndSession();
    }
}
