using System.Windows;
using System.Windows.Controls;
using CodeSwitchX.Chats;

namespace CodeSwitchX.UI.Project;

/// <summary>How each kind of a conversation's items is drawn (#516).</summary>
public sealed class ChatItemTemplates : DataTemplateSelector
{
    public DataTemplate? Prompt { get; set; }
    public DataTemplate? Answer { get; set; }
    public DataTemplate? Step { get; set; }
    public DataTemplate? Change { get; set; }
    public DataTemplate? Ask { get; set; }
    public DataTemplate? Note { get; set; }

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container) => (item as ChatItemViewModel)?.Item switch
    {
        PromptItem => Prompt,
        AnswerItem => Answer,
        StepItem => Step,
        ChangeItem => Change,
        AskItem => Ask,
        NoteItem => Note,
        _ => null,
    };
}
