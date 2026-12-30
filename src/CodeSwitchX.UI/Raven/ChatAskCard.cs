using CodeSwitchX.Core;
using CodeSwitchX.Core.Sessions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// What a chat asks, on the panel, open until it is answered here, left to VS Code, or the chat stops waiting for it.
/// A question (<see cref="RavenLogKind.Question"/>) has each question with its options to click: a card with one question
/// that takes one option is answered by the click; any other is sent once every question has an option
/// (<see cref="NeedsSend"/>). A permission prompt (<see cref="RavenLogKind.Permission"/>) has what the chat wants to do,
/// allowed or denied with a click.
/// </summary>
public sealed partial class ChatAskCard : ObservableObject
{
    public ChatAskCard(ChatAsk ask)
    {
        Ask = ask;
        Questions = ask.Questions.Select(q => new ChatQuestionView(this, q)).ToList();
        NeedsSend = Questions.Count > 1 || Questions.Any(q => q.MultiSelect);
        Suggestions = (ask.Suggestions ?? []).Select(s => new ChatSuggestionView(this, s)).ToList();
    }

    /// <summary>
    /// The standing rules Claude Code suggests with the prompt, one button each ("Always allow npm test in this folder,
    /// just you"); none when it suggests none. Chosen by a click only, never by voice.
    /// </summary>
    public IReadOnlyList<ChatSuggestionView> Suggestions { get; }

    public ChatAsk Ask { get; }

    public IReadOnlyList<ChatQuestionView> Questions { get; }

    /// <summary>What the chat asks permission for; null for a question.</summary>
    public ChatPermission? Permission => Ask.Permission;

    /// <summary>" wants to run a command", or "'s Explore sub-agent wants to edit a file", as said after the chat's name.</summary>
    public string Wants => Permission is null ? " asks" : WhoWants("'s ", " wants to ");

    /// <summary>The card's line under the chat's name: "Wants to run a command", "Its Explore sub-agent wants to edit a file".</summary>
    public string WantsLine => Permission is null ? "" : WhoWants("Its ", "Wants to ");

    /// <summary>
    /// What the permission is for, after who asks: "<paramref name="ofAgent"/>Explore sub-agent wants to …" for a
    /// sub-agent, "<paramref name="ofChat"/>…" for the chat's main agent.
    /// </summary>
    private string WhoWants(string ofAgent, string ofChat) =>
        (Permission!.Agent is { } agent ? $"{ofAgent}{agent} sub-agent wants to " : ofChat) + Permission.Wants;

    /// <summary>What it wants, as Raven says it: "In Harbor, Docs pass wants to …", with its sub-agent named that asks.</summary>
    /// <param name="what">What follows, with the end of the sentence.</param>
    internal string Asks(string what) => Work.Does(what, Permission?.Agent);

    /// <summary>"Risky: deletes files and pushes to a remote", on the card; null when nothing in it is risky.</summary>
    public string? RiskLine => Permission?.Risks is { Count: > 0 } risks ? "Risky: " + PermissionRisks.Phrase(risks) : null;

    /// <summary>The card has a Send button: more than one question, or one that takes several options.</summary>
    public bool NeedsSend { get; }

    /// <summary>"ContentAutomatorX · Fix the upload retry", once the Yard has named the chat.</summary>
    [ObservableProperty]
    private string _chat = "A chat";

    /// <summary>The Raven chat the card is shown in, once placed: what is said about it is said there too.</summary>
    public RavenChat? ShownIn { get; set; }

    /// <summary>The workspace whose tile shows the chat; null until named, or when it is on none.</summary>
    public Guid? WorkspaceId { get; set; }

    /// <summary>The workspace's name, "ContentAutomatorX"; null until named.</summary>
    public string? Workspace { get; set; }

    /// <summary>The chat as Raven's brain is told it: "ContentAutomatorX, chat "Fix the upload retry"".</summary>
    public string Said { get; set; } = "A chat";

    /// <summary>The chat's title; null until named.</summary>
    public string? Title { get; set; }

    /// <summary>When the chat was last asked something (<see cref="YardChat.AskedAt"/>); null when that is not known.</summary>
    public DateTimeOffset? AskedAt { get; set; }

    /// <summary>The work as the line that reads the card out begins with it (<see cref="WorkNames"/>, #534): set as it is read, by how long ago the user was on it.</summary>
    internal WorkName Work { get => field ?? WorkNames.Of(Workspace ?? "", null, Title ?? "some work", null, default, false, null); set; }

    /// <summary>The Yard naming the chat; read out only once it is done.</summary>
    public Task Naming { get; set; } = Task.CompletedTask;

    /// <summary>The question still waits for an answer here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private bool _isOpen = true;

    /// <summary>How it ended ("Answered: Banana", "Left to VS Code"); null while it is open.</summary>
    [ObservableProperty]
    private string? _outcome;

    /// <summary>
    /// It ended with VS Code asking it in the chat's tab (left there, opened there, or not answered in time): the card shows
    /// why in a coloured box instead of its options, so it reads as moved, not broken (#298).
    /// </summary>
    [ObservableProperty]
    private bool _askedInVsCode;

    /// <summary>It went to VS Code to be asked there, done there or not yet: its options are there, so the card hides them.</summary>
    [ObservableProperty]
    private bool _handedToVsCode;

    /// <summary>Raven's brain proposed to allow it on the user's word: the user's next yes, found by the app, allows it.</summary>
    [ObservableProperty]
    private bool _awaitsYes;

    /// <summary>The card's line while it awaits the yes.</summary>
    public static string AwaitsYesLine => "Say yes to allow it, or click.";

    /// <summary>The button that leaves the answer to the chat itself: in its VS Code tab, or in CodeSwitchX (#531).</summary>
    public string LeaveText => Ask.RunsHere ? "Answer in the chat" : "Answer in VS Code";

    public string LeaveToolTip => Ask.RunsHere ? "Open the chat, which asks it there too"
        : Permission is null ? "Leave the question to the chat's VS Code tab, which asks it there" : "Leave it to the prompt in the chat's VS Code tab";

    /// <summary>Every question has an option chosen, and the card is still open.</summary>
    public bool CanSend => IsOpen && Questions.All(q => q.HasAnswer);

    /// <summary>The answers as they go to the chat: one per question, several options joined by ", ".</summary>
    public IReadOnlyList<string> Answers() => Questions.Select(q => q.Answer).ToList();

    internal void ChoiceChanged() => OnPropertyChanged(nameof(CanSend));
}

/// <summary>One "always allow" button of a permission card: a rule Claude Code suggested with the prompt.</summary>
public sealed class ChatSuggestionView
{
    /// <summary>How much of a long rule the button shows; its tooltip shows all of it.</summary>
    public const int MaxButtonChars = 60;

    internal ChatSuggestionView(ChatAskCard card, ChatPermissionSuggestion suggestion)
    {
        Card = card;
        Suggestion = suggestion;
    }

    public ChatAskCard Card { get; }

    public ChatPermissionSuggestion Suggestion { get; }

    /// <summary>The button: "Always allow npm test in this folder, just you"; a long rule is cut, where it is kept is not.</summary>
    public string Text
    {
        get
        {
            var label = TextCut.Cut(Suggestion.Label.ReplaceLineEndings(" "), MaxButtonChars);
            return Suggestion.Where.Length == 0 ? label : $"{label} {Suggestion.Where}";
        }
    }

    /// <summary>All of the rule, and what the click does.</summary>
    public string ToolTip => $"{Suggestion.Said}. The chat carries on." + (Suggestion.Effect.Length > 0 ? " " + Suggestion.Effect : "");
}

/// <summary>One question of a card, with its options.</summary>
public sealed partial class ChatQuestionView : ObservableObject
{
    internal ChatQuestionView(ChatAskCard card, ChatQuestion question)
    {
        Card = card;
        Text = question.Text;
        Header = question.Header;
        MultiSelect = question.MultiSelect;
        Options = question.Options.Select(o => new ChatOptionView(this, o)).ToList();
    }

    public ChatAskCard Card { get; }

    public string Text { get; }

    public string? Header { get; }

    public bool MultiSelect { get; }

    public IReadOnlyList<ChatOptionView> Options { get; }

    /// <summary>The user's own answer, where the card takes one (#530): instead of the options. What the user did last counts.</summary>
    [ObservableProperty]
    private string _ownWords = "";

    public bool HasAnswer => !string.IsNullOrWhiteSpace(OwnWords) || Options.Any(o => o.IsChosen);

    public string Answer => !string.IsNullOrWhiteSpace(OwnWords) ? OwnWords.Trim() : string.Join(", ", Options.Where(o => o.IsChosen).Select(o => o.Label));

    /// <summary>Picks the option: alone where one is taken, toggled where several are.</summary>
    internal void Choose(ChatOptionView option)
    {
        OwnWords = "";
        if (MultiSelect)
        {
            option.IsChosen = !option.IsChosen;
        }
        else
        {
            foreach (var other in Options)
            {
                other.IsChosen = ReferenceEquals(other, option);
            }
        }

        Card.ChoiceChanged();
    }

    partial void OnOwnWordsChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            foreach (var option in Options)
            {
                option.IsChosen = false;
            }
        }

        Card.ChoiceChanged();
    }
}

/// <summary>One option of a question; chosen on the card until it is sent.</summary>
public sealed partial class ChatOptionView : ObservableObject
{
    internal ChatOptionView(ChatQuestionView question, ChatQuestionOption option)
    {
        Question = question;
        Label = option.Label;
        Description = option.Description;
    }

    public ChatQuestionView Question { get; }

    public string Label { get; }

    public string? Description { get; }

    [ObservableProperty]
    private bool _isChosen;
}
