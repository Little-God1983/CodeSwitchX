using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CodeSwitchX.UI.Project;

/// <summary>The box a chat that runs in CodeSwitchX is written to with (#530). It grows with its text, up to <see cref="MostHeight"/>.</summary>
public partial class ChatWriterView : UserControl
{
    public ChatWriterView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is ChatWriterViewModel)
            {
                Box.CaretIndex = Box.Text.Length; // behind what was written before
            }
        };
    }

    /// <summary>How high the box may get before it scrolls.</summary>
    internal double MostHeight
    {
        set => Box.MaxHeight = Math.Max(60, value);
    }

    /// <summary>The keyboard goes to the box, once it shows.</summary>
    internal void TakeKeyboard() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Box.Focus());

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.Enter, KeyboardDevice.Modifiers: ModifierKeys.None } || DataContext is not ChatWriterViewModel writer)
        {
            return; // with Shift it is the box's own: a new line
        }

        e.Handled = true;
        writer.SendCommand.Execute(null);
    }
}
