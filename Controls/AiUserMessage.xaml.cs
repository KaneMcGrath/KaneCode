using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KaneCode.Controls;

public partial class AiUserMessage : UserControl
{
    private readonly string _original;
    private readonly Func<string, Task> _send;

    internal AiUserMessage(UIElement body, string original, Func<string, Task> send)
    {
        InitializeComponent();
        Body.Content = body;
        _original = original;
        _send = send;
        Editor.TextChanged += (_, _) => ForkButton.IsEnabled = !string.IsNullOrWhiteSpace(Editor.Text);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        ReadView.Visibility = Visibility.Collapsed;
        EditView.Visibility = Visibility.Visible;
        Editor.Text = _original;
        Editor.CaretIndex = Editor.Text.Length;
        Editor.Focus();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        EditView.Visibility = Visibility.Collapsed;
        ReadView.Visibility = Visibility.Visible;
        EditButton.Focus();
    }

    private async void Expand_Click(object sender, RoutedEventArgs e)
    {
        AiChatInputWindow popup = new(Editor.Text, Window.GetWindow(this));
        bool send = popup.ShowDialog() == true;
        Editor.Text = popup.InputBox.Text;
        Editor.CaretIndex = Editor.Text.Length;
        Editor.Focus();
        if (send)
        {
            await _send(Editor.Text);
        }
    }

    private async void Fork_Click(object sender, RoutedEventArgs e)
    {
        await _send(Editor.Text);
    }

    private async void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel_Click(sender, e);
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            await _send(Editor.Text);
        }
    }

    private void Editor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        Editor.ContextMenu = AiChatPanel.BuildSpellCheckContextMenu(Editor);
    }
}
