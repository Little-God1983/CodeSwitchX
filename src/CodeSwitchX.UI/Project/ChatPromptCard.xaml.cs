using System.Windows.Controls;
using System.Windows.Input;

namespace CodeSwitchX.UI.Project;

/// <summary>What a chat asks, and the buttons to answer it with (#530). The buttons stay in sight; a long input scrolls above them.</summary>
public partial class ChatPromptCard : UserControl
{
    public ChatPromptCard()
    {
        InitializeComponent();
    }

    /// <summary>How high the card may get before what it shows scrolls.</summary>
    internal double MostHeight
    {
        get => Frame.MaxHeight;
        set => Frame.MaxHeight = Math.Max(160, value);
    }

    private void OnOwnWordsKey(object sender, KeyEventArgs e) => Send(e, prompt => prompt.SendCommand);

    private void OnReasonKey(object sender, KeyEventArgs e) => Send(e, prompt => prompt.DenyCommand);

    private void Send(KeyEventArgs e, Func<ChatPromptViewModel, ICommand> commandOf)
    {
        if (e.Key != Key.Enter || DataContext is not ChatPromptViewModel prompt)
        {
            return;
        }

        e.Handled = true;
        if (commandOf(prompt) is var command && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }
}
