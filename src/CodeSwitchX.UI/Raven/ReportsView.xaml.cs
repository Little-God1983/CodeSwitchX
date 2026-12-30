using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CodeSwitchX.UI.Raven;

public partial class ReportsView : UserControl
{
    public ReportsView() => InitializeComponent();

    /// <summary>The bin gives way to "Delete" and "Keep", and the other way round: the keyboard goes from the one that is hidden to the one that takes its place.</summary>
    private void OnButtonShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is Button shown && FocusManager.GetFocusScope(shown) is { } scope
            && FocusManager.GetFocusedElement(scope) is Button before && before != shown && before.DataContext == shown.DataContext)
        {
            shown.Focus();
            FocusManager.SetFocusedElement(scope, shown);
        }
    }
}
