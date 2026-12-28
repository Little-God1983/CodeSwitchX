using System.Windows;
using System.Windows.Controls;

namespace CodeSwitchX.UI.Yard;

/// <summary>A chat's row, on its tile and in its project's view (#516).</summary>
public partial class ChatRowView : UserControl
{
    public ChatRowView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// A chat row's own menu opens (#386): the row finds out what it offers now. Not handled, so the board hears it too and
    /// holds its order while the menu is open.
    /// </summary>
    private void OnChatMenuOpening(object sender, ContextMenuEventArgs e) => ((sender as FrameworkElement)?.DataContext as ChatRowViewModel)?.MenuOpening();
}
