using System.Windows;

namespace CodeSwitchX.UI.Shell;

/// <summary>Asks whether Exit closes the VS Code windows too, or only CodeSwitchX (#420), and whether it stops the chats at work here (#530).</summary>
public partial class ExitWindow : Window
{
    public ExitWindow(string question, string detail)
    {
        InitializeComponent();
        Question.Text = question;
        Detail.Text = detail;
    }

    /// <summary>What the user chose; Cancel when the window is closed otherwise.</summary>
    public ExitChoice Choice { get; private set; } = ExitChoice.Cancel;

    /// <summary>
    /// Shows the question over <paramref name="owner"/> until it is answered. The tray's Exit can come while the owner is
    /// minimized, which would hide a window it owns; restoring it would bring the Cab's VS Code up too, over the question.
    /// So then the question stands on its own, centred, in the taskbar and on top: the shell, restored meanwhile by the tray
    /// or a hotkey, takes no input while it is open, and the Cab's VS Code must not cover it. The shell stays as it was.
    /// </summary>
    public static ExitChoice Ask(Window owner, string question, string detail) => Ask(owner, new ExitWindow(question, detail));

    public static ChatsExitChoice AskAboutChats(Window owner, string question, string detail)
    {
        var dialog = new ExitWindow(question, detail);
        (dialog.All.Content, dialog.All.ToolTip) = ("Stop all chats", "Ends what the chats are doing and closes CodeSwitchX");
        (dialog.Only.Content, dialog.Only.ToolTip) = ("Keep the chats running", "Closes CodeSwitchX; the chats go on in the background");
        return Ask(owner, dialog) switch
        {
            ExitChoice.CloseAll => ChatsExitChoice.Stop,
            ExitChoice.CloseOnly => ChatsExitChoice.Keep,
            _ => ChatsExitChoice.Cancel,
        };
    }

    private static ExitChoice Ask(Window owner, ExitWindow dialog)
    {
        if (owner.WindowState != WindowState.Minimized && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ShowInTaskbar = true;
            dialog.Topmost = true;
        }

        dialog.ShowDialog();
        return dialog.Choice;
    }

    private void CloseAll(object sender, RoutedEventArgs e) => Choose(ExitChoice.CloseAll);

    private void CloseOnly(object sender, RoutedEventArgs e) => Choose(ExitChoice.CloseOnly);

    private void Cancel(object sender, RoutedEventArgs e) => Choose(ExitChoice.Cancel);

    private void Choose(ExitChoice choice)
    {
        Choice = choice;
        Close();
    }
}
