# Managed .NET debugger

KaneCode uses [NetCoreDbg](https://github.com/Samsung/netcoredbg) through the
[Debug Adapter Protocol](https://microsoft.github.io/debug-adapter-protocol/).
Debugging is available from the **Debug** menu, the **Debug** toolbar button, and
the dockable **Debugger** panel. The existing Run button starts without debugging.

## Start debugging

1. Open a C# project or solution. Select an executable project under **Build > Build Target**.
   With a solution selected, the current run-target resolver selects its first project;
   explicitly select the intended startup project if the solution has multiple projects.
2. Select **Debug** configuration and the desired launch profile in the toolbar.
3. Click the gutter to the left of the line numbers, or press **F9**, to toggle a breakpoint.
4. Press **F5**. Modified open files are saved, the selected project is built, and the
   debugger starts. Save new untitled files to a path first. Build failures prevent launch.
5. At a breakpoint, a yellow arrow and line highlight identify the selected stack frame.
   Use the Debugger panel to inspect locals, objects, threads, stack frames, and watches.

The first session downloads the official Windows x64 NetCoreDbg **3.2.0-1092** release,
checks the pinned SHA-256 digest, and installs it under
`%LocalAppData%\KaneCode\debuggers\netcoredbg-3.2.0-1092`. Portable mode uses the
application's `portable` settings directory instead. Installation requires internet
access only on first use. To install offline, extract the complete official
`netcoredbg-win64.zip` archive and select its `netcoredbg.exe` under
**Debugger > Settings / Attach**. Keep its companion DLLs beside the executable.

The IDE requires a .NET SDK 8 or newer for building and evaluating project properties.
The target application's .NET runtime must also be installed. Debug symbols must match
the source. Both portable and embedded PDBs are supported by the engine. Release builds
can have optimized-away variables and surprising stepping; Debug configuration is recommended.

## Controls

| Action | Default shortcut |
| --- | --- |
| Start / continue | F5 |
| Start without debugging | Ctrl+F5 |
| Stop debugging | Shift+F5 |
| Pause | Ctrl+Alt+Break |
| Step over | F10 |
| Step into | F11 |
| Step out | Shift+F11 |
| Toggle breakpoint | F9 |
| Run to cursor while paused | Ctrl+F10 |

Shortcuts are customizable in Options. Existing custom key bindings are preserved;
resolve any conflicts there. **Restart** stops and rebuilds the selected launch target.
Source editing is locked during an active session; stop debugging to edit and rebuild.

## Inspection and breakpoints

- **Locals and Call Stack:** select a thread and stack frame to navigate and inspect that
  frame. Expand object nodes to load children. Select a variable, enter a C# value, and
  click **Set Value** to modify it when the engine allows it. Stack traces display up to
  200 frames per thread.
- **Watch:** add C# expressions, expand their results, or remove them. Watches refresh
  when execution stops or the selected frame changes. Invalid expressions display an error.
- **Debug Console:** application output, debugger messages, build output, and exception
  details appear here. Evaluate C# expressions while paused. Evaluations can execute code
  and mutate program state; this is not a stdin terminal.
- **Breakpoints:** enable/disable, delete, or add a C# condition to a source breakpoint.
  Binding status includes the actual resolved line or the reason it remains pending.
  A hollow red marker during a session means the breakpoint is not yet bound; gray means
  disabled. Breakpoint positions follow edits in the active editor before debugging.
- **Exceptions / Functions:** configure the engine's advertised exception filters after
  starting a session. Unhandled exceptions are enabled by default. Enter fully qualified
  function names, one per line, and click Apply; these are also sent when a session starts.
- **Settings / Attach:** set Just My Code or Stop at entry before launching. Enter the PID
  of an existing managed .NET process and click Attach. **Stop** detaches an attached
  process and leaves it running. **Detach** is available for attached sessions only.
  Stopping a launched session terminates that application. The pinned NetCoreDbg engine's
  Windows launch-detach path can terminate the application with `STATUS_DEBUGGER_INACTIVE`,
  so KaneCode disables that operation. Start the application independently and attach
  if you need it to continue after the debugging session ends.

Source breakpoints, watch expressions, function breakpoint names, exception selections,
and debugger preferences persist in `debugger.json` in KaneCode's settings directory.
Source paths are absolute, so breakpoints from other projects remain pending until their
matching modules load. Closing the IDE disconnects the debugger and applies the same
launched-versus-attached process behavior.

## Launch profiles

The selected `Properties/launchSettings.json` profile supplies command-line arguments,
working directory, environment variables, and `applicationUrl` as `ASPNETCORE_URLS`.
Windows argument quoting, including empty arguments and paths with spaces, is preserved.
Relative paths are resolved against the project directory. The default working directory
is the application's output directory, matching KaneCode's existing Run behavior.

`Project` and managed `Executable` profiles are supported. IIS Express, Docker, and WSL
profiles are rejected with an actionable error. `launchBrowser` is not automated; open
the application's URL yourself. Evaluated MSBuild `TargetPath` is used, so custom assembly
names, imported properties, and output directories work. For multi-targeted projects,
the first target framework is selected.

## Scope compared with Visual Studio

This is a functional managed debugger with the common source-debugging workflow. It does
not yet have full Visual Studio feature parity. Features still absent include:

- Hot Reload / Edit and Continue and Set Next Statement.
- Native or mixed managed/native debugging, disassembly, registers, and memory windows.
- Data breakpoints, breakpoint hit counts, logpoints, and tracepoints.
- Remote/container debugging, child-process debugging, and multiple simultaneous sessions.
- Interactive debuggee stdin, automatic browser launch, process-picker UI, and test debugging.
- Source Link / symbol-server configuration, custom source maps, and downloadable sources.
- Profiling, diagnostic timelines, time-travel debugging, and specialized visualizers.

The adapter client uses request correlation, byte-accurate framing, request deadlines,
cancellation, and process cleanup. UI inspection results are scoped to the current pause
and selection so late responses cannot replace the state of a newer pause.

## Validation

Normal tests cover fragmented UTF-8 protocol messages, malformed/truncated frames,
out-of-order responses, cancellation, and launch-argument quoting. Real debugger tests
are opt-in because they download an engine and build and debug temporary .NET programs:

```powershell
$env:KANECODE_DEBUGGER_INTEGRATION = '1'
dotnet test KaneCode.Tests/KaneCode.Tests.csproj --filter 'FullyQualifiedName~DebugAdapterClientTests|FullyQualifiedName~DebuggerIntegrationTests'
```

The integration suite exercises conditional source breakpoints, locals and object
expansion, expression evaluation, variable edits, stepping, pause, exceptions, exit,
attach/detach, MSBuild output resolution, and the WPF panel/view model's navigation,
watches, run-to-cursor, and repeated sessions. It creates temporary projects and preserves
the user's debugger settings.
