using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace CodeSwitchX.UI.Project;

/// <summary>Starts a chat in the project on screen (#530): in its first folder, or by the arrow in one that is chosen.</summary>
public partial class NewChatButton : UserControl
{
    public NewChatButton()
    {
        InitializeComponent();
    }

    /// <summary>The project's folders to choose from.</summary>
    internal ContextMenu FoldersMenu()
    {
        var menu = new ContextMenu { PlacementTarget = Choose, Placement = PlacementMode.Bottom };
        if (DataContext is ProjectViewModel project)
        {
            foreach (var folder in project.Folders)
            {
                menu.Items.Add(new MenuItem { Header = folder.Name.Replace("_", "__", StringComparison.Ordinal), ToolTip = folder.Path, Command = project.NewChatCommand, CommandParameter = folder });
            }
        }

        return menu;
    }

    private void OnChoose(object sender, RoutedEventArgs e) => FoldersMenu().IsOpen = true;
}
