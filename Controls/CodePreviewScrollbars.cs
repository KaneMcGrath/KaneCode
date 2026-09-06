using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using KaneCode.Services;
using Microsoft.CodeAnalysis.Classification;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace KaneCode.Controls;

/// <summary>A cached, bounded code minimap with click and drag navigation.</summary>
public sealed class CodePreviewScrollbars : Control
{
    public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(
        nameof(Editor), typeof(TextEditor), typeof(CodePreviewScrollbars),
        new PropertyMetadata(null, OnEditorChanged));

    private readonly DispatcherTimer _refreshTimer;
    private static readonly DependencyPropertyDescriptor SyntaxHighlightingDescriptor =
        DependencyPropertyDescriptor.FromProperty(TextEditor.SyntaxHighlightingProperty, typeof(TextEditor));
    private TextEditor? _attachedEditor;
    private DrawingGroup? _preview;
    private IReadOnlyList<ClassifiedSpan>? _classifications;
    private double _dragOffset;

    public TextEditor? Editor
    {
        get => (TextEditor?)GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    public CodePreviewScrollbars()
    {
        Width = 100;
        ClipToBounds = true;
        Focusable = false;
        Cursor = Cursors.Arrow;
        ToolTip = "Code preview — click or drag to scroll";
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _refreshTimer.Tick += RefreshPreview;
        Loaded += (_, _) => AttachEditor();
        Unloaded += (_, _) => DetachEditor();
        SizeChanged += (_, _) => ScheduleRefresh();
    }

    private static void OnEditorChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        CodePreviewScrollbars preview = (CodePreviewScrollbars)sender;
        preview.DetachEditor();
        if (preview.IsLoaded)
            preview.AttachEditor();
    }

    private void AttachEditor()
    {
        if (_attachedEditor != null || Editor == null)
            return;
        _attachedEditor = Editor;
        _attachedEditor.TextChanged += OnTextChanged;
        _attachedEditor.DocumentChanged += OnTextChanged;
        SyntaxHighlightingDescriptor.AddValueChanged(_attachedEditor, OnTextChanged);
        _attachedEditor.TextArea.TextView.ScrollOffsetChanged += OnViewportChanged;
        _attachedEditor.TextArea.TextView.VisualLinesChanged += OnViewportChanged;
        ScheduleRefresh();
    }

    private void DetachEditor()
    {
        _refreshTimer.Stop();
        if (_attachedEditor != null)
        {
            _attachedEditor.TextChanged -= OnTextChanged;
            _attachedEditor.DocumentChanged -= OnTextChanged;
            SyntaxHighlightingDescriptor.RemoveValueChanged(_attachedEditor, OnTextChanged);
            _attachedEditor.TextArea.TextView.ScrollOffsetChanged -= OnViewportChanged;
            _attachedEditor.TextArea.TextView.VisualLinesChanged -= OnViewportChanged;
            _attachedEditor = null;
        }
        ReleaseMouseCapture();
        _preview = null;
        _classifications = null;
        InvalidateVisual();
    }

    private void OnTextChanged(object? sender, EventArgs e) => ScheduleRefresh();
    private RoslynClassificationColorizer? ClassificationColorizer =>
        _attachedEditor?.TextArea.TextView.LineTransformers.OfType<RoslynClassificationColorizer>().FirstOrDefault();

    private void OnViewportChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(_classifications, ClassificationColorizer?.ClassifiedSpans))
            ScheduleRefresh();
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty || e.Property == BackgroundProperty)
            ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        // Throttle rather than debounce: continuous typing still updates the preview.
        if (IsLoaded && !_refreshTimer.IsEnabled)
            _refreshTimer.Start();
    }

    private void RefreshPreview(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        TextDocument? document = _attachedEditor?.Document;
        _preview = null;
        if (document == null || ActualHeight <= 0 || ActualWidth <= 0)
        {
            InvalidateVisual();
            return;
        }

        DrawingGroup drawing = new DrawingGroup();
        // Reuse AvalonEdit's cached multiline state, including comments and strings
        // that start on lines omitted from the downsampled preview. The editor owns it.
        IHighlighter? highlighter = _attachedEditor?.TextArea.GetService(typeof(IHighlighter)) as IHighlighter;
        Dictionary<HighlightingBrush, Brush> brushes = new Dictionary<HighlightingBrush, Brush>();
        Dictionary<Brush, Brush> semanticBrushes = new Dictionary<Brush, Brush>();
        _classifications = ClassificationColorizer?.ClassifiedSpans;
        Brush defaultBrush = Foreground.CloneCurrentValue();
        using (DrawingContext context = drawing.Open())
        {
            // At most one sample per three device-independent pixels, with bounded
            // line lengths. Never format an entire large document or a huge line.
            int rows = Math.Min(document.LineCount, Math.Max(1, (int)(ActualHeight / 3)));
            double lineHeight = Math.Min(3, ActualHeight / document.LineCount);
            Typeface typeface = new Typeface("Consolas");
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            for (int row = 0; row < rows; row++)
            {
                int lineNumber = 1 + (int)((long)row * document.LineCount / rows);
                DocumentLine line = document.GetLineByNumber(lineNumber);
                string text = document.GetText(line.Offset, Math.Min(line.Length, 100));
                int[] columns = new int[text.Length + 1];
                for (int index = 0; index < text.Length; index++)
                    columns[index + 1] = columns[index] + (text[index] == '\t' ? 4 : 1);
                text = text.Replace("\t", "    ");
                FormattedText formatted = new FormattedText(text, CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, 3, defaultBrush, pixelsPerDip);
                if (highlighter != null && text.Length > 0)
                {
                    HighlightedLine highlighted = highlighter.HighlightLine(lineNumber);
                    foreach (HighlightedSection section in highlighted.Sections)
                    {
                        int start = Math.Clamp(section.Offset - line.Offset, 0, columns.Length - 1);
                        int end = Math.Clamp(section.Offset + section.Length - line.Offset, 0, columns.Length - 1);
                        HighlightingBrush? foreground = section.Color.Foreground;
                        if (end <= start || foreground == null)
                            continue;
                        if (!brushes.TryGetValue(foreground, out Brush? brush))
                        {
                            // Clone so freezing our drawing never freezes editor/theme resources.
                            brush = foreground.GetBrush(null).CloneCurrentValue();
                            brushes.Add(foreground, brush);
                        }
                        formatted.SetForegroundBrush(brush, columns[start], columns[end] - columns[start]);
                    }
                }
                if (_classifications != null)
                {
                    int first = RoslynClassificationColorizer.FindFirstSpanAtOrAfter(line.Offset, _classifications);
                    for (int index = first; index < _classifications.Count; index++)
                    {
                        ClassifiedSpan span = _classifications[index];
                        if (span.TextSpan.Start >= line.Offset + columns.Length - 1)
                            break;
                        int start = Math.Clamp(span.TextSpan.Start - line.Offset, 0, columns.Length - 1);
                        int end = Math.Clamp(span.TextSpan.End - line.Offset, 0, columns.Length - 1);
                        Brush? source = RoslynClassificationColorizer.GetBrushForClassification(span.ClassificationType);
                        if (end <= start || source == null)
                            continue;
                        if (!semanticBrushes.TryGetValue(source, out Brush? brush))
                        {
                            brush = source.CloneCurrentValue();
                            semanticBrushes.Add(source, brush);
                        }
                        formatted.SetForegroundBrush(brush, columns[start], columns[end] - columns[start]);
                    }
                }
                context.DrawText(formatted, new Point(4, (lineNumber - 1) * lineHeight));
            }
        }
        drawing.Freeze();
        _preview = drawing;
        InvalidateVisual();
    }

    private double PreviewHeight => Math.Min(ActualHeight, (Editor?.Document?.LineCount ?? 1) * 3.0);

    private Rect GetViewport()
    {
        TextView? view = Editor?.TextArea.TextView;
        TextDocument? document = Editor?.Document;
        if (view == null || document == null || ActualHeight <= 0)
            return Rect.Empty;
        double top = view.GetDocumentLineByVisualTop(view.VerticalOffset).LineNumber - 1;
        double bottom = view.GetDocumentLineByVisualTop(view.VerticalOffset + view.ActualHeight).LineNumber;
        double scale = PreviewHeight / document.LineCount;
        double height = Math.Min(PreviewHeight, Math.Max(8, (bottom - top) * scale));
        return new Rect(0, Math.Min(top * scale, PreviewHeight - height), ActualWidth, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(Background, null, new Rect(RenderSize));
        if (_preview != null)
        {
            drawingContext.PushOpacity(0.65);
            drawingContext.DrawDrawing(_preview);
            drawingContext.Pop();
        }
        Rect viewport = GetViewport();
        if (!viewport.IsEmpty)
        {
            drawingContext.PushOpacity(IsMouseOver || IsMouseCaptured ? 0.25 : 0.13);
            drawingContext.DrawRectangle(Foreground, null, viewport);
            drawingContext.Pop();
            drawingContext.PushOpacity(0.5);
            drawingContext.DrawRectangle(Foreground, null, new Rect(0, viewport.Top, 2, viewport.Height));
            drawingContext.Pop();
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Rect viewport = GetViewport();
        if (viewport.IsEmpty)
            return;
        double y = e.GetPosition(this).Y;
        _dragOffset = viewport.Contains(e.GetPosition(this)) ? y - viewport.Top : viewport.Height / 2;
        CaptureMouse();
        Navigate(y);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured)
            Navigate(e.GetPosition(this).Y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Editor == null)
            return;
        int lines = SystemParameters.WheelScrollLines;
        double distance = lines < 0 ? Editor.TextArea.TextView.ActualHeight : lines * Editor.TextArea.TextView.DefaultLineHeight;
        Editor.ScrollToVerticalOffset(Editor.VerticalOffset - e.Delta / 120.0 * distance);
        e.Handled = true;
    }

    private void Navigate(double y)
    {
        TextDocument? document = Editor?.Document;
        if (document == null || PreviewHeight <= 0)
            return;
        double fraction = Math.Clamp((y - _dragOffset) / PreviewHeight, 0, 1);
        int line = Math.Clamp(1 + (int)(fraction * document.LineCount), 1, document.LineCount);
        Editor!.ScrollToVerticalOffset(Editor.TextArea.TextView.GetVisualTopByDocumentLine(line));
    }
}
