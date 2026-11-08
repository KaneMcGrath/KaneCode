using KaneCode.Theming;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using KaneCode.Services;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Media;

namespace KaneCode.Controls;

/// <summary>
/// Displays side-by-side file content for Git diff viewing and highlights changed lines.
/// </summary>
public partial class GitDiffPanel : UserControl
{
    public GitDiffPanel()
    {
        InitializeComponent();
        EditorTheme.Apply(LeftEditor);
        EditorTheme.Apply(RightEditor);
    }

    protected override void OnPropertyChanged(System.Windows.DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == BackgroundProperty)
        {
            LeftEditor?.TextArea.TextView.Redraw();
            RightEditor?.TextArea.TextView.Redraw();
        }
    }

    public void SetDiff(string relativePath, string leftText, string rightText)
    {
        HeaderText.Text = $"Diff: {relativePath}";

        LeftEditor.Text = leftText;
        RightEditor.Text = rightText;

        ApplyLineColorization(leftText, rightText);
    }

    private void ApplyLineColorization(string leftText, string rightText)
    {
        GitLineDiffResult result = GitLineDiff.ComputeSideChanges(leftText, rightText);

        Dictionary<int, Brush> leftLineBrushes = new Dictionary<int, Brush>();
        Dictionary<int, Brush> rightLineBrushes = new Dictionary<int, Brush>();

        foreach (GitLineChange change in result.LeftChanges)
        {
            leftLineBrushes[change.LineNumber] = ResolveBrush(change.ChangeType);
        }

        foreach (GitLineChange change in result.RightChanges)
        {
            rightLineBrushes[change.LineNumber] = ResolveBrush(change.ChangeType);
        }

        LeftEditor.TextArea.TextView.LineTransformers.Clear();
        RightEditor.TextArea.TextView.LineTransformers.Clear();

        LeftEditor.TextArea.TextView.LineTransformers.Add(new DiffLineColorizer(leftLineBrushes));
        RightEditor.TextArea.TextView.LineTransformers.Add(new DiffLineColorizer(rightLineBrushes));

        LeftEditor.TextArea.TextView.Redraw();
        RightEditor.TextArea.TextView.Redraw();
    }

    private static Brush ResolveBrush(GitLineChangeType changeType) => changeType switch
    {
        GitLineChangeType.Added => ThemeBrushes.Get("DiffAddedBackground"),
        GitLineChangeType.Deleted => ThemeBrushes.Get("DiffDeletedBackground"),
        _ => ThemeBrushes.Get("DiffModifiedBackground")
    };

    private sealed class DiffLineColorizer : DocumentColorizingTransformer
    {
        private readonly IReadOnlyDictionary<int, Brush> _lineBrushes;

        public DiffLineColorizer(IReadOnlyDictionary<int, Brush> lineBrushes)
        {
            _lineBrushes = lineBrushes;
        }

        protected override void ColorizeLine(DocumentLine line)
        {
            if (!_lineBrushes.TryGetValue(line.LineNumber, out Brush? brush))
            {
                return;
            }

            ChangeLinePart(line.Offset, line.EndOffset, visualElement =>
            {
                visualElement.TextRunProperties.SetBackgroundBrush(brush);
            });
        }
    }
}
