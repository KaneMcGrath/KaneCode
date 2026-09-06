using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Editing;
using System.Windows.Input;

namespace KaneCode.Controls;

internal sealed class EditorCompletionWindow : CompletionWindow
{
    public EditorCompletionWindow(TextArea textArea) : base(textArea)
    {
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // AvalonEdit forwards editor key events here. Leave these unhandled so
        // its normal caret movement (including Ctrl/Shift variants) can run.
        if (e.Key is Key.Home or Key.End)
        {
            return;
        }

        base.OnKeyDown(e);
    }
}
