using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CodeSwitchX.UI.Project;

/// <summary>The project's earlier chats, with a box to search them (#548).</summary>
public partial class EarlierChatsView : UserControl
{
    public EarlierChatsView()
    {
        InitializeComponent();
    }

    /// <summary>Opened, the user can type at once what they look for.</summary>
    private void OnWordsShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Words.Focus());
        }
    }
}
