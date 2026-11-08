using KaneCode.Theming;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using KaneCode.Models;
using KaneCode.ViewModels;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace KaneCode.Controls;

internal sealed class DebugBreakpointMargin : AbstractMargin, IBackgroundRenderer
{
    private readonly DebuggerViewModel _debugger;
    private readonly Func<string?> _getFile;
    private readonly Dictionary<SourceBreakpoint, TextAnchor> _anchors = [];
    private TextDocument? _trackedDocument;

    public DebugBreakpointMargin(DebuggerViewModel debugger, Func<string?> getFile)
    {
        _debugger = debugger;
        _getFile = getFile;
        ToolTip = "Click to toggle a breakpoint (F9). Hollow circles are pending or disabled; yellow marks paused execution.";
        Cursor = Cursors.Hand;
        _debugger.StateChanged += Refresh;
    }

    public KnownLayer Layer => KnownLayer.Background;
    protected override Size MeasureOverride(Size availableSize) => new(20, 0);

    public void Refresh()
    {
        if (TextView?.Document is TextDocument document)
        {
            if (_trackedDocument != document)
            {
                if (_trackedDocument is not null) _trackedDocument.Changed -= DocumentChanged;
                _anchors.Clear();
                _trackedDocument = document;
                document.Changed += DocumentChanged;
            }
            foreach (SourceBreakpoint removed in _anchors.Keys.Where(b => !_debugger.Breakpoints.Contains(b)).ToArray()) _anchors.Remove(removed);
            foreach (SourceBreakpoint breakpoint in CurrentBreakpoints())
            {
                if ((!_anchors.TryGetValue(breakpoint, out TextAnchor? existing) || existing.IsDeleted || existing.Line != breakpoint.Line) && breakpoint.Line <= document.LineCount)
                {
                    TextAnchor anchor = document.CreateAnchor(document.GetLineByNumber(breakpoint.Line).Offset);
                    anchor.MovementType = AnchorMovementType.AfterInsertion;
                    anchor.SurviveDeletion = true;
                    _anchors[breakpoint] = anchor;
                }
            }
        }
        InvalidateVisual();
        TextView?.InvalidateLayer(Layer);
    }

    private void DocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_debugger.IsActive) return;
        foreach (KeyValuePair<SourceBreakpoint, TextAnchor> entry in _anchors.ToArray())
            if (!entry.Value.IsDeleted) entry.Key.Line = entry.Value.Line;
        Refresh();
    }

    private IEnumerable<SourceBreakpoint> CurrentBreakpoints() => _debugger.Breakpoints.Where(b => string.Equals(b.FilePath, _getFile(), StringComparison.OrdinalIgnoreCase));

    protected override void OnRender(DrawingContext drawingContext)
    {
        TextView? view = TextView;
        if (view is null || !view.VisualLinesValid) return;
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        foreach (VisualLine visual in view.VisualLines)
        {
            int line = visual.FirstDocumentLine.LineNumber;
            double y = visual.VisualTop - view.VerticalOffset + visual.Height / 2;
            SourceBreakpoint? breakpoint = CurrentBreakpoints().FirstOrDefault(b => (b.BoundLine ?? b.Line) == line);
            if (breakpoint is not null)
            {
                Brush brush = breakpoint.Enabled ? ThemeBrushes.Get("DebugBreakpointForeground") : ThemeBrushes.Get("ControlDisabledForeground");
                drawingContext.DrawEllipse(breakpoint.Enabled && (!_debugger.IsActive || breakpoint.Verified) ? brush : Brushes.Transparent, new Pen(brush, 2), new Point(9, y), 6, 6);
            }
            if (IsExecutionLine(line))
            {
                StreamGeometry arrow = new();
                using (StreamGeometryContext context = arrow.Open())
                {
                    context.BeginFigure(new Point(3, y - 5), true, true);
                    context.LineTo(new Point(17, y), true, false);
                    context.LineTo(new Point(3, y + 5), true, false);
                }
                drawingContext.DrawGeometry(ThemeBrushes.Get("DebugExecutionForeground"), new Pen(ThemeBrushes.Get("DebugExecutionBorder"), 1), arrow);
            }
        }
    }

    private bool IsExecutionLine(int line) => _debugger.ExecutionLine == line && string.Equals(_debugger.ExecutionFile, _getFile(), StringComparison.OrdinalIgnoreCase);

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid) return;
        foreach (VisualLine line in textView.VisualLines)
        {
            if (IsExecutionLine(line.FirstDocumentLine.LineNumber))
                drawingContext.DrawRectangle(ThemeBrushes.Get("DebugExecutionBackground"), null,
                    new Rect(0, line.VisualTop - textView.VerticalOffset, textView.ActualWidth, line.Height));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (TextView is not TextView view || !view.VisualLinesValid || _getFile() is not string file) return;
        double y = e.GetPosition(this).Y + view.VerticalOffset;
        VisualLine? visual = view.VisualLines.FirstOrDefault(v => y >= v.VisualTop && y < v.VisualTop + v.Height);
        if (visual is not null) _debugger.ToggleBreakpoint(file, visual.FirstDocumentLine.LineNumber);
        e.Handled = true;
    }

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += OnVisualLinesChanged;
        Refresh();
    }
    private void OnVisualLinesChanged(object? sender, EventArgs e) => Refresh();
}
