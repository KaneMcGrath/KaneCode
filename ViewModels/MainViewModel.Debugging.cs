using KaneCode.Infrastructure;
using KaneCode.Models;
using KaneCode.Services;
using KaneCode.Services.Debugging;
using System.IO;
using System.Windows.Input;

namespace KaneCode.ViewModels;

internal sealed partial class MainViewModel
{
    public DebuggerViewModel Debugger { get; }
    public ICommand ToggleBreakpointCommand { get; }
    public ICommand RunToCursorCommand { get; }

    private void ToggleDebugBreakpoint()
    {
        if (ActiveTab is not null && _editor is not null)
            Debugger.ToggleBreakpoint(ActiveTab.FilePath, _editor.TextArea.Caret.Line);
    }

    private async Task<DebugLaunchTarget> PrepareDebugLaunchAsync(CancellationToken token)
    {
        string project = ResolveRunnableProjectPath() ?? throw new InvalidOperationException("Select an executable project in Build > Build Target before starting the debugger.");
        string configuration = SelectedConfiguration;
        RefreshLaunchProfiles();
        LaunchProfile? profile = SelectedRunProfile?.Profile;
        // Build the exact text displayed in the editor. Unsaved new files need an explicit destination first.
        foreach (OpenFileTab tab in OpenTabs.Where(t => t.IsDirty).ToArray())
        {
            if (!Path.IsPathRooted(tab.FilePath)) throw new InvalidOperationException($"Save '{tab.FileName}' before debugging.");
            EditorService.WriteFile(tab.FilePath, tab.Document.Text);
            tab.IsDirty = false;
        }
        Debugger.AppendOutput($"Building {project} ({configuration})...\n");
        int result = await _buildService.BuildAsync(project, configuration, token, line => Debugger.AppendOutput(line + "\n"));
        token.ThrowIfCancellationRequested();
        if (result != 0) throw new InvalidOperationException("Build failed. Fix the errors shown in the debugger output before starting a debug session.");
        DebugLaunchTarget target = await DebugLaunchResolver.ResolveAsync(project, configuration, profile, token);
        Debugger.AppendOutput($"Debugging {target.Program}\nWorking directory: {target.WorkingDirectory}\n");
        return target;
    }
}
