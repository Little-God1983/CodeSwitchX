using System.Windows.Controls;

namespace CodeSwitchX.UI.Project;

/// <summary>A project in the app's own window (#516): its chats, and the one that is read.</summary>
public partial class ProjectView : UserControl
{
    public ProjectView()
    {
        InitializeComponent();
    }

    /// <summary>The keyboard scrolls the conversation.</summary>
    internal void TakeKeyboard() => Conversation.Scroller.Focus();
}
