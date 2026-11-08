using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Rendering;
using System.Windows.Media;

namespace KaneCode.Theming;

/// <summary>Applies the same interaction roles to main, diff and preview editors.</summary>
public static class EditorTheme
{
    public static void Apply(TextEditor editor)
    {
        TextArea area = editor.TextArea;
        area.SetResourceReference(TextArea.SelectionBrushProperty, "EditorSelectionBackground");
        area.SetResourceReference(TextArea.SelectionForegroundProperty, "EditorSelectionForeground");
        area.SelectionBorder = new Pen(ThemeBrushes.Get("EditorSelectionBackground"), 1);
        area.Caret.CaretBrush = ThemeBrushes.Get("EditorCaretForeground");
        area.TextView.SetResourceReference(TextView.CurrentLineBackgroundProperty, "EditorCurrentLineBackground");
        area.TextView.CurrentLineBorder = new Pen(ThemeBrushes.Get("EditorCurrentLineBorder"), 1);
        FoldingMargin.SetFoldingMarkerBrush(area, ThemeBrushes.Get("EditorFoldingForeground"));
        FoldingMargin.SetFoldingMarkerBackgroundBrush(area, ThemeBrushes.Get("EditorFoldingBackground"));
        FoldingMargin.SetSelectedFoldingMarkerBrush(area, ThemeBrushes.Get("AccentForeground"));
        FoldingMargin.SetSelectedFoldingMarkerBackgroundBrush(area, ThemeBrushes.Get("ControlSelectionBackground"));
    }
}
