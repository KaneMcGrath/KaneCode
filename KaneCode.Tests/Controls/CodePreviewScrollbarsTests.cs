using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using KaneCode.Controls;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KaneCode.Tests.Controls;

public class CodePreviewScrollbarsTests
{
    [Fact]
    public void PreviewRendersCodeAndUpdatesAfterDocumentReplacement()
    {
        RunSta(() =>
        {
            TextEditor editor = new TextEditor { Text = string.Join("\n", Enumerable.Repeat("public class Example { }", 1000)) };
            CodePreviewScrollbars preview = new CodePreviewScrollbars
            {
                Editor = editor, Background = Brushes.Black, Foreground = Brushes.White
            };
            DockPanel panel = new DockPanel();
            DockPanel.SetDock(preview, Dock.Right);
            panel.Children.Add(preview);
            panel.Children.Add(editor);
            Window window = new Window
            {
                Content = panel, Width = 500, Height = 400,
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false
            };
            try
            {
                window.Show();
                DrainDispatcher();
                byte[] populated = Render(preview);
                Assert.False(HasColoredPixels(populated));
                editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("C#");
                DrainDispatcher();
                Assert.True(HasColoredPixels(Render(preview)));
                editor.SyntaxHighlighting = null;
                DrainDispatcher();
                Assert.False(HasColoredPixels(Render(preview)));
                editor.Document = new TextDocument();
                DrainDispatcher();
                byte[] empty = Render(preview);
                Assert.False(populated.SequenceEqual(empty));

                // Edits to the replacement document must also refresh the preview.
                editor.Document.Text = string.Join("\n", Enumerable.Repeat("return 42;", 500));
                DrainDispatcher();
                Assert.False(empty.SequenceEqual(Render(preview)));

                MouseWheelEventArgs wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                {
                    RoutedEvent = Mouse.MouseWheelEvent
                };
                preview.RaiseEvent(wheel);
                DrainDispatcher();
                Assert.True(wheel.Handled);
                Assert.True(editor.VerticalOffset > 0);

                preview.Editor = null;
                DrainDispatcher();
                Render(preview);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static byte[] Render(FrameworkElement element)
    {
        element.UpdateLayout();
        int width = (int)element.ActualWidth;
        int height = (int)element.ActualHeight;
        RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        DrawingVisual visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, width, height));
        bitmap.Render(visual);
        byte[] pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    private static bool HasColoredPixels(byte[] pixels)
    {
        for (int index = 0; index < pixels.Length; index += 4)
        {
            if (Math.Abs(pixels[index] - pixels[index + 1]) > 10 ||
                Math.Abs(pixels[index + 1] - pixels[index + 2]) > 10)
                return true;
        }
        return false;
    }

    private static void DrainDispatcher()
    {
        DispatcherFrame frame = new DispatcherFrame();
        DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(200)
        };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        Thread thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "WPF test timed out.");
        if (failure != null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}

