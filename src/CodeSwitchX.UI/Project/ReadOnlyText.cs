using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CodeSwitchX.UI.Project;

/// <summary>
/// Text in a conversation that can be marked and copied (#516). A text box is a scroll area of its own, which would keep the wheel and the
/// keys that scroll for itself, and pull the list to its caret at every click: all of that is left to the list it stands in.
/// </summary>
public static class ReadOnlyText
{
    /// <summary>A <see cref="RichTextBox"/>'s text, as Markdown.</summary>
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.RegisterAttached("Markdown", typeof(string), typeof(ReadOnlyText),
        new PropertyMetadata(null, (o, e) => ((RichTextBox)o).Document = MarkdownDocument.Of((string?)e.NewValue ?? "")));

    public static readonly DependencyProperty IsInListProperty = DependencyProperty.RegisterAttached("IsInList", typeof(bool), typeof(ReadOnlyText),
        new PropertyMetadata(false, OnIsInListChanged));

    public static string? GetMarkdown(DependencyObject o) => (string?)o.GetValue(MarkdownProperty);

    public static void SetMarkdown(DependencyObject o, string? value) => o.SetValue(MarkdownProperty, value);

    public static bool GetIsInList(DependencyObject o) => (bool)o.GetValue(IsInListProperty);

    public static void SetIsInList(DependencyObject o, bool value) => o.SetValue(IsInListProperty, value);

    private static void OnIsInListChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var text = (TextBoxBase)o;
        text.PreviewMouseWheel -= PassOn;
        text.PreviewKeyDown -= PassOn;
        text.RequestBringIntoView -= StayPut;
        if (e.NewValue is true)
        {
            text.PreviewMouseWheel += PassOn;
            text.PreviewKeyDown += PassOn;
            text.RequestBringIntoView += StayPut;
        }
    }

    private static void PassOn(object sender, MouseWheelEventArgs e)
    {
        if (VisualTreeHelper.GetParent((DependencyObject)sender) is UIElement around)
        {
            e.Handled = true;
            around.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = sender });
        }
    }

    /// <summary>The caret these keys would move is not to be seen. With Shift they mark text, and stay its own.</summary>
    private static void PassOn(object sender, KeyEventArgs e)
    {
        var scroll = (e.KeyboardDevice.Modifiers, e.Key) switch
        {
            (ModifierKeys.None, Key.Up) => ScrollBar.LineUpCommand,
            (ModifierKeys.None, Key.Down) => ScrollBar.LineDownCommand,
            (ModifierKeys.None, Key.PageUp) => ScrollBar.PageUpCommand,
            (ModifierKeys.None, Key.PageDown) => ScrollBar.PageDownCommand,
            (ModifierKeys.Control, Key.Home) => ScrollBar.ScrollToTopCommand,
            (ModifierKeys.Control, Key.End) => ScrollBar.ScrollToBottomCommand,
            _ => null,
        };
        if (scroll is not null && VisualTreeHelper.GetParent((DependencyObject)sender) is IInputElement around)
        {
            e.Handled = true;
            scroll.Execute(null, around); // from around it: within the text it would be the text's own scroll area that hears it
        }
    }

    private static void StayPut(object sender, RequestBringIntoViewEventArgs e) => e.Handled = true;
}
