using System.Windows;
using System.Windows.Controls;

namespace CodeSwitchX.UI.Project;

/// <summary>A project in the app's own window (#516): its chats, and the one that is read.</summary>
public partial class ProjectView : UserControl
{
    public ProjectView()
    {
        InitializeComponent();
    }

    /// <summary>The keyboard writes in the chat, or scrolls the conversation of one that is only read.</summary>
    internal void TakeKeyboard()
    {
        if (DataContext is ProjectViewModel { Writer: not null })
        {
            Writing.TakeKeyboard();
        }
        else
        {
            Conversation.Scroller.Focus();
        }
    }

    /// <summary>The user chose a chat, or took one over: they write next.</summary>
    private void OnWriterChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is ChatWriterViewModel && IsKeyboardFocusWithin)
        {
            Writing.TakeKeyboard();
        }
    }

    private void OnReadingSized(object sender, SizeChangedEventArgs e) => Writing.MostHeight = Asking.MostHeight = e.NewSize.Height * 0.4;
}
