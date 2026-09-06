using KaneCode.Services;
using KaneCode.Services.Debugging;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using KaneCode.Models;
using KaneCode.ViewModels;
using KaneCode.Controls;
using System.Windows.Threading;

namespace KaneCode.Tests.Services;

public sealed class DebuggerIntegrationFactAttribute : FactAttribute
{
    public DebuggerIntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("KANECODE_DEBUGGER_INTEGRATION") != "1")
            Skip = "Set KANECODE_DEBUGGER_INTEGRATION=1 to download NetCoreDbg and run real .NET debugger tests.";
    }
}

public sealed class DebuggerIntegrationTests
{
    private const string Source = """
        using System;
        using System.IO;
        using System.Threading;
        class Box { public int Value = 7; }
        class Program
        {
            static void Main(string[] args)
            {
                int number = 41;
                Box box = new Box();
                Console.WriteLine("ready"); // BREAK
                number = Add(number); // CALL
                Console.WriteLine(number); // AFTER
                while (!File.Exists(args[0]))
                {
                    Thread.Sleep(50);
                }
                try { throw new InvalidOperationException("expected exception"); } catch { }
                Console.WriteLine("done");
            }
            static int Add(int input)
            {
                return input + 1;
            }
        }
        """;

    [DebuggerIntegrationFact]
    public async Task RealDebuggerSupportsBreakpointsInspectionEditingSteppingPauseExceptionsAndExit()
    {
        using DebugFixture fixture = await DebugFixture.CreateAsync(Source);
        using DebugAdapterClient client = DebugAdapterClient.Create(fixture.Adapter, _ => { });
        Channel<(string Name, JsonElement Body)> events = Channel.CreateUnbounded<(string, JsonElement)>();
        client.EventReceived += (name, body) => events.Writer.TryWrite((name, body));
        client.Start();
        JsonElement capabilities = await client.RequestAsync("initialize", new { adapterID = "coreclr", linesStartAt1 = true, columnsStartAt1 = true, pathFormat = "path" });
        Task<JsonElement> launch = client.RequestAsync("launch", new { program = fixture.Target.Program, cwd = fixture.Target.WorkingDirectory, args = new[] { fixture.Signal }, stopAtEntry = false, justMyCode = true });
        await NextEventAsync(events, "initialized");
        await client.RequestAsync("setBreakpoints", new { source = new { path = fixture.SourcePath }, breakpoints = new[] { new { line = Line("// BREAK"), condition = "number == 41" } } });
        await client.RequestAsync("setExceptionBreakpoints", new { filters = Array.Empty<string>() });
        await client.RequestAsync("configurationDone");
        await launch;
        JsonElement stopped = await NextEventAsync(events, "stopped");
        Assert.Equal("breakpoint", stopped.GetProperty("reason").GetString());
        int thread = stopped.GetProperty("threadId").GetInt32();
        JsonElement stack = await client.RequestAsync("stackTrace", new { threadId = thread });
        JsonElement frame = stack.GetProperty("stackFrames")[0];
        Assert.Equal(Line("// BREAK"), frame.GetProperty("line").GetInt32());
        int frameId = frame.GetProperty("id").GetInt32();
        JsonElement scopes = await client.RequestAsync("scopes", new { frameId });
        int scope = scopes.GetProperty("scopes")[0].GetProperty("variablesReference").GetInt32();
        JsonElement variables = await client.RequestAsync("variables", new { variablesReference = scope });
        Assert.Contains(variables.GetProperty("variables").EnumerateArray(), v => v.GetProperty("name").GetString() == "number");
        JsonElement box = variables.GetProperty("variables").EnumerateArray().First(v => v.GetProperty("name").GetString() == "box");
        JsonElement fields = await client.RequestAsync("variables", new { variablesReference = box.GetProperty("variablesReference").GetInt32() });
        Assert.Contains(fields.GetProperty("variables").EnumerateArray(), v => v.GetProperty("name").GetString() == "Value" && v.GetProperty("value").GetString() == "7");
        JsonElement evaluation = await client.RequestAsync("evaluate", new { expression = "number + box.Value", frameId, context = "watch" });
        Assert.Equal("48", evaluation.GetProperty("result").GetString());
        await client.RequestAsync("setVariable", new { variablesReference = scope, name = "number", value = "100" });
        Assert.Equal("100", (await client.RequestAsync("evaluate", new { expression = "number", frameId, context = "watch" })).GetProperty("result").GetString());

        await client.RequestAsync("next", new { threadId = thread });
        await NextEventAsync(events, "stopped");
        await client.RequestAsync("stepIn", new { threadId = thread });
        await NextEventAsync(events, "stopped");
        JsonElement inside = await client.RequestAsync("stackTrace", new { threadId = thread });
        Assert.Contains("Add", inside.GetProperty("stackFrames")[0].GetProperty("name").GetString());
        await client.RequestAsync("stepOut", new { threadId = thread });
        await NextEventAsync(events, "stopped");
        await client.RequestAsync("setBreakpoints", new { source = new { path = fixture.SourcePath }, breakpoints = Array.Empty<object>() });
        await client.RequestAsync("continue", new { threadId = thread });
        await Task.Delay(250);
        await client.RequestAsync("pause", new { threadId = thread });
        JsonElement paused = await NextEventAsync(events, "stopped");
        Assert.Equal("pause", paused.GetProperty("reason").GetString());
        string thrown = capabilities.GetProperty("exceptionBreakpointFilters").EnumerateArray()
            .Select(f => f.GetProperty("filter").GetString()!).First(f => f != "unhandled" && f != "user-unhandled");
        await client.RequestAsync("setExceptionBreakpoints", new { filters = new[] { thrown } });
        File.WriteAllText(fixture.Signal, "exit");
        await client.RequestAsync("continue", new { threadId = thread });
        JsonElement exception = await NextEventAsync(events, "stopped");
        Assert.Equal("exception", exception.GetProperty("reason").GetString());
        JsonElement details = await client.RequestAsync("exceptionInfo", new { threadId = exception.GetProperty("threadId").GetInt32() });
        Assert.Contains("InvalidOperationException", details.ToString());
        await client.RequestAsync("setExceptionBreakpoints", new { filters = Array.Empty<string>() });
        await client.RequestAsync("continue", new { threadId = thread });
        await NextEventAsync(events, "terminated");
    }

    [DebuggerIntegrationFact]
    public async Task RealDebuggerAttachesPausesAndDetachesWithoutKillingTheProcess()
    {
        using DebugFixture fixture = await DebugFixture.CreateAsync(Source);
        ProcessStartInfo start = new("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(fixture.Target.Program); start.ArgumentList.Add(fixture.Signal);
        using Process process = Process.Start(start)!;
        try
        {
            Assert.Equal("ready", await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)));
            using DebugAdapterClient client = DebugAdapterClient.Create(fixture.Adapter, _ => { });
            Channel<(string Name, JsonElement Body)> events = Channel.CreateUnbounded<(string, JsonElement)>();
            client.EventReceived += (name, body) => events.Writer.TryWrite((name, body));
            client.Start();
            await client.RequestAsync("initialize", new { adapterID = "coreclr" });
            Task<JsonElement> attach = client.RequestAsync("attach", new { processId = process.Id });
            await NextEventAsync(events, "initialized");
            await client.RequestAsync("configurationDone");
            await attach;
            JsonElement threads = await client.RequestAsync("threads");
            await client.RequestAsync("pause", new { threadId = threads.GetProperty("threads")[0].GetProperty("id").GetInt32() });
            await NextEventAsync(events, "stopped");
            await client.RequestAsync("disconnect", new { terminateDebuggee = false });
            Assert.False(process.HasExited);
            File.WriteAllText(fixture.Signal, "exit");
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, process.ExitCode);
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    private static int Line(string marker) => Array.FindIndex(Source.Split('\n'), line => line.Contains(marker, StringComparison.Ordinal)) + 1;

    [DebuggerIntegrationFact]
    public Task RealDebuggerViewModelPopulatesPanelNavigatesAndClearsStaleState() => RunOnDispatcherAsync(async () =>
    {
        using DebugFixture fixture = await DebugFixture.CreateAsync(Source);
        DebugLaunchTarget target = fixture.Target with { Arguments = [fixture.Signal] };
        int navigatedLine = 0;
        using DebuggerViewModel model = new(_ => Task.FromResult(target), () => true, (_, line) => navigatedLine = line,
            new DebuggerSettings { AdapterPath = fixture.Adapter });
        DebuggerPanel panel = new() { DataContext = model };
        panel.Measure(new System.Windows.Size(1000, 400));
        panel.Arrange(new System.Windows.Rect(0, 0, 1000, 400));
        model.ToggleBreakpoint(fixture.SourcePath, Line("// BREAK"));
        ICSharpCode.AvalonEdit.TextEditor editor = new() { Text = Source };
        DebugBreakpointMargin margin = new(model, () => fixture.SourcePath);
        editor.TextArea.LeftMargins.Insert(0, margin);
        editor.TextArea.TextView.BackgroundRenderers.Add(margin);
        margin.Refresh();
        editor.Document.Insert(0, "// inserted line\n");
        Assert.Equal(Line("// BREAK") + 1, model.Breakpoints[0].Line);
        editor.Undo();
        Assert.Equal(Line("// BREAK"), model.Breakpoints[0].Line);
        model.StartCommand.Execute(null);
        await WaitUntilAsync(model, () => model.IsPaused && model.Variables.Any(scope => scope.Children.Any(v => v.Name == "number")));
        Assert.Equal(Line("// BREAK"), navigatedLine);
        Assert.True(model.Breakpoints[0].Verified);
        Assert.NotEmpty(model.Threads);
        Assert.NotEmpty(model.Frames);
        model.WatchExpression = "number + box.Value";
        model.AddWatchCommand.Execute(null);
        await WaitUntilAsync(model, () => model.Watches.Any(w => w.Value == "48"));
        DebugVariable staleVariable = model.Variables[0].Children.First(v => v.Name == "box");
        await model.ExpandVariableAsync(staleVariable);
        Assert.Contains(staleVariable.Children, v => v.Name == "Value");
        await model.RunToCursorAsync(fixture.SourcePath, Line("// AFTER"));
        await WaitUntilAsync(model, () => model.IsPaused && model.ExecutionLine == Line("// AFTER") && model.Watches.Any(w => w.Value == "49"));
        model.StartCommand.Execute(null);
        await WaitUntilAsync(model, () => !model.IsPaused);
        Assert.Empty(model.Variables);
        Assert.Empty(model.Frames);
        Assert.Null(model.ExecutionFile);
        Assert.All(model.Watches, w => Assert.Equal("Not paused", w.Value));
        await model.ExpandVariableAsync(staleVariable); // Old object references must never be sent to a running debuggee.
        Assert.False(model.DetachCommand.CanExecute(null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => model.StopAsync(false));
        Assert.True(model.IsActive);
        await model.StopAsync(true);
        Assert.False(model.IsActive);
        Assert.False(model.StepOverCommand.CanExecute(null));
        // Reusing the same view model starts a fresh adapter and rebinds persisted breakpoints.
        model.StartCommand.Execute(null);
        await WaitUntilAsync(model, () => model.IsPaused && model.ExecutionLine == Line("// BREAK"));
        await model.StopAsync(true);
    });

    private static async Task WaitUntilAsync(DebuggerViewModel model, Func<bool> predicate)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        while (!predicate())
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(30), $"Debugger timed out. Status: {model.Status}\n{model.Output}");
            await Task.Delay(30);
        }
    }

    private static Task RunOnDispatcherAsync(Func<Task> action)
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); completion.TrySetResult(); }
                catch (Exception ex) { completion.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task;
    }
    private static async Task<JsonElement> NextEventAsync(Channel<(string Name, JsonElement Body)> events, string name)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        while (true)
        {
            (string eventName, JsonElement body) = await events.Reader.ReadAsync(timeout.Token);
            if (eventName == name) return body;
        }
    }

    private sealed class DebugFixture : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "KaneCodeDebuggerTests_" + Guid.NewGuid().ToString("N"));
        public string SourcePath => Path.Combine(DirectoryPath, "Program.cs");
        public string Signal => Path.Combine(DirectoryPath, "exit.signal");
        public string Adapter { get; private set; } = "";
        public DebugLaunchTarget Target { get; private set; } = null!;
        public static async Task<DebugFixture> CreateAsync(string source)
        {
            DebugFixture fixture = new();
            Directory.CreateDirectory(fixture.DirectoryPath);
            try
            {
                fixture.Adapter = await DebugAdapterInstaller.EnsureInstalledAsync("", _ => { }, default);
                string project = Path.Combine(fixture.DirectoryPath, "Sample.csproj");
                File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><AssemblyName>CustomName</AssemblyName><OutputPath>custom-output/</OutputPath><DebugType>portable</DebugType></PropertyGroup></Project>");
                File.WriteAllText(fixture.SourcePath, source);
                using BuildService build = new();
                Assert.Equal(0, await build.BuildAsync(project, "Debug"));
                LaunchProfile profile = new() { WorkingDirectory = ".", CommandLineArgs = "\"two words\"", ApplicationUrl = "http://localhost:54321" };
                fixture.Target = await DebugLaunchResolver.ResolveAsync(project, "Debug", profile, default);
                Assert.Contains("custom-output", fixture.Target.Program);
                Assert.EndsWith("CustomName.dll", fixture.Target.Program);
                Assert.Equal(fixture.DirectoryPath, fixture.Target.WorkingDirectory);
                Assert.Equal(new[] { "two words" }, fixture.Target.Arguments);
                Assert.Equal(profile.ApplicationUrl, fixture.Target.Environment["ASPNETCORE_URLS"]);
                return fixture;
            }
            catch { fixture.Dispose(); throw; }
        }
        public void Dispose()
        {
            try { Directory.Delete(DirectoryPath, recursive: true); } catch (IOException) { }
        }
    }
}
