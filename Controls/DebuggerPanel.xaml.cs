using KaneCode.Models;
using KaneCode.ViewModels;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KaneCode.Controls;

public partial class DebuggerPanel : UserControl
{
    public DebuggerPanel() => InitializeComponent();
    private DebuggerViewModel? ViewModel => DataContext as DebuggerViewModel;
    public event Action<string, int>? NavigateRequested;

    private async void Variable_Expanded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem { DataContext: DebugVariable variable } && ViewModel is DebuggerViewModel model)
            await model.GuardAsync(() => model.ExpandVariableAsync(variable));
    }
    private void Variables_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (ViewModel is DebuggerViewModel model) model.SelectedVariable = e.NewValue as DebugVariable;
    }
    private void Breakpoint_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BreakpointGrid.SelectedItem is SourceBreakpoint breakpoint && BreakpointGrid.CurrentColumn?.DisplayIndex == 1)
            NavigateRequested?.Invoke(breakpoint.FilePath, breakpoint.BoundLine ?? breakpoint.Line);
    }
    private void BrowseAdapter_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new() { Filter = "NetCoreDbg (netcoredbg.exe)|netcoredbg.exe|Executables (*.exe)|*.exe", Title = "Select debug adapter" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true && ViewModel is DebuggerViewModel model) model.AdapterPath = dialog.FileName;
    }
    private void Output_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
    private void Console_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.EvaluateCommand.CanExecute(null) == true)
        {
            ViewModel.EvaluateCommand.Execute(null);
            e.Handled = true;
        }
    }
}
