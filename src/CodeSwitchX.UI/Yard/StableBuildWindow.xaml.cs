using System.Windows;
using System.Windows.Automation;

namespace CodeSwitchX.UI.Yard;

/// <summary>Asks whether a stable build starts, and whether it raises the version (#478).</summary>
public partial class StableBuildWindow : Window
{
    public StableBuildWindow(StableBuildQuestion question)
    {
        InitializeComponent();
        Question.Text = question.Text;
        Detail.Text = question.Detail;
        RaiseText.Text = question.Raise;
        Unticked.Text = question.Unticked;
        AutomationProperties.SetName(Raise, question.Raise);
    }

    /// <summary>What the user chose; Cancel when the window is closed otherwise.</summary>
    public StableBuildAnswer Answer { get; private set; } = StableBuildAnswer.Cancel;

    private void Build(object sender, RoutedEventArgs e)
    {
        Answer = Raise.IsChecked == true ? StableBuildAnswer.BuildNewVersion : StableBuildAnswer.BuildSameVersion;
        Close();
    }
}
