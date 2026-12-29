using System.ComponentModel;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Hooks;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeSwitchX.UI.Project;

/// <summary>A question or a permission prompt of a chat that runs in CodeSwitchX, answered in the chat (#530). It goes once the chat has the answer. UI thread.</summary>
public sealed partial class ChatPromptViewModel : ObservableObject
{
    /// <summary>How long a card that took another's place is not answered: the second click of a double click would answer what nobody has read.</summary>
    internal static readonly TimeSpan Unread = TimeSpan.FromMilliseconds(700);

    private readonly HostedPrompts _prompts;
    private readonly IUiDispatcher _ui;
    private ITimer? _opens;

    /// <summary>Told to the chat with a deny.</summary>
    [ObservableProperty]
    private string _reason = "";

    /// <summary>Why the answer did not get there; null once another is on its way.</summary>
    [ObservableProperty]
    private string? _problem;

    /// <summary>"2 more wait after this one."; null when none does.</summary>
    [ObservableProperty]
    private string? _behind;

    public ChatPromptViewModel(ChatAsk ask, HostedPrompts prompts, IUiDispatcher ui)
    {
        _prompts = prompts;
        _ui = ui;
        Card = new ChatAskCard(ask);
        Card.PropertyChanged += OnCardChanged; // the card goes with this
    }

    public ChatAskCard Card { get; }

    public bool IsQuestion => Card.Permission is null;

    public bool IsPermission => Card.Permission is not null;

    /// <summary>The plan to go on with, as Markdown; null for anything else.</summary>
    public string? Plan => IsPlan ? Card.Permission!.Subject : null;

    /// <summary>The command, the file or the whole input; null for a question and a plan.</summary>
    public string? Subject => IsPlan ? null : Card.Permission?.Subject;

    // A plan without its text is shown as any other tool.
    private bool IsPlan => Card.Permission is { ToolName: ChatAskParser.PlanTool } permission && permission.Wants != $"use {ChatAskParser.PlanTool}";

    /// <summary>It takes the place of another card, which the user may just be answering.</summary>
    internal void OpenAfterAMoment(TimeProvider time)
    {
        Card.IsOpen = false;
        _opens = time.CreateTimer(_ => _ui.Post(() =>
        {
            Card.IsOpen = true;
            _opens?.Dispose();
        }), null, Unread, Timeout.InfiniteTimeSpan);
    }

    internal void WaitBehind(int count) => Behind = count switch
    {
        <= 0 => null,
        1 => "1 more waits after this one.",
        _ => $"{count} more wait after this one.",
    };

    /// <summary>A click on the only answer of the only question is the answer.</summary>
    [RelayCommand]
    private Task ChooseAsync(ChatOptionView? option)
    {
        if (option is null || !Card.IsOpen)
        {
            return Task.CompletedTask;
        }

        option.Question.Choose(option);
        return Card.NeedsSend ? Task.CompletedTask : SendAsync();
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendAsync() => TellAsync(() => _prompts.AnswerAsync(Card.Ask, Card.Answers()));

    private bool CanSend => IsQuestion && Card.CanSend;

    [RelayCommand]
    private Task AllowAsync() => TellAsync(() => _prompts.PermitAsync(Card.Ask, allow: true, message: null, always: null));

    [RelayCommand]
    private Task DenyAsync() => TellAsync(() => _prompts.PermitAsync(Card.Ask, allow: false, Reason, always: null));

    [RelayCommand]
    private Task AlwaysAllowAsync(ChatSuggestionView? rule) =>
        rule is null ? Task.CompletedTask : TellAsync(() => _prompts.PermitAsync(Card.Ask, allow: true, message: null, rule.Suggestion));

    /// <summary>Told once; again only when it did not get there.</summary>
    private async Task TellAsync(Func<Task> answer)
    {
        if (!Card.IsOpen)
        {
            return;
        }

        Card.IsOpen = false;
        Problem = null;
        try
        {
            await answer().ConfigureAwait(false);
        }
        catch (YardActionException ex)
        {
            _ui.Post(() =>
            {
                Problem = ex.Message;
                Card.IsOpen = true;
            });
        }
    }

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatAskCard.CanSend))
        {
            SendCommand.NotifyCanExecuteChanged();
        }
    }
}
