using System.Globalization;
using CodeSwitchX.Chats;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Path = System.IO.Path;

namespace CodeSwitchX.UI.Project;

/// <param name="Kind">'+', '-' or ' ' as in a diff; '@' for a gap between two places of the file.</param>
public sealed record DiffLine(string Text, char Kind);

/// <summary>One thing of a conversation on screen (#516). UI thread.</summary>
public sealed partial class ChatItemViewModel : ObservableObject
{
    /// <summary>The lines of a diff shown before a click shows all of them.</summary>
    internal const int FewLines = 12;

    /// <summary>The most lines "all" is: each is a control of its own, and a file written anew may have tens of thousands.</summary>
    internal const int MostLines = 2000;

    /// <summary>The most characters of a prompt, of a line of a diff and of a whole one: a log pasted whole, or a minified file, holds the app for seconds while it is laid out.</summary>
    internal const int MostWords = 50_000, MostOfLine = 2_000, MostOfDiff = 200_000;

    private readonly List<DiffLine> _lines = [];

    /// <summary>What it is now: a step that ends takes the place of the one that ran.</summary>
    [ObservableProperty]
    private ChatItem _item;

    /// <summary>The user opened it: a step shows its result, a change its whole diff.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiffLines), nameof(MoreLines))]
    private bool _isExpanded;

    /// <summary>The chat works or waits: without that, a step that has no end never gets one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(WaitsForAnswer))]
    private bool _isAtWork;

    /// <summary>Raven points at it (#517): it has a frame for a moment.</summary>
    [ObservableProperty]
    private bool _isPointedAt;

    /// <summary>The first that came while the app was closed (#530): a line above it says so.</summary>
    [ObservableProperty]
    private bool _isFirstWhileClosed;

    public ChatItemViewModel(ChatItem item, string sender, string? at, bool isAtWork)
    {
        _item = item;
        _isAtWork = isAtWork;
        Sender = sender;
        At = at;
        ReadLines();
    }

    public string Id => Item.Id;

    /// <summary>Who wrote a prompt: "You", "Raven" or "Another chat"; "" for anything else.</summary>
    public string Sender { get; }

    /// <summary>Whether the user wrote it: another chat's words never look like theirs.</summary>
    public bool IsMine => Item is PromptItem { FromChat: false };

    /// <summary>When it was written, as the user's clock had it.</summary>
    public string? At { get; }

    /// <summary>A prompt's words, an answer's Markdown or a note; "" for anything else.</summary>
    public string Text => Item switch
    {
        PromptItem prompt => Cut(prompt.Text, MostWords),
        AnswerItem answer => answer.Markdown,
        NoteItem note => note.Text,
        _ => "",
    };

    public string? Pictures => Item is PromptItem { Pictures: > 0 and var count } ? count == 1 ? "1 picture" : $"{count} pictures" : null;

    public string Tool => (Item as StepItem)?.Tool ?? "";

    public string About => (Item as StepItem)?.About ?? "";

    /// <summary>What came of a step; null while there is nothing to show.</summary>
    public string? Result => Item is StepItem { Result: { Length: > 0 } result } ? result : null;

    /// <summary>How a step or a change stands; null for one that never ended, and for anything else.</summary>
    public StepState? State => (Item switch { StepItem step => step.State, ChangeItem change => change.State, _ => (StepState?)null }) switch
    {
        StepState.Running when !IsAtWork => null,
        var state => state,
    };

    public string FilePath => (Item as ChangeItem)?.File ?? "";

    public string FileName => Path.GetFileName(FilePath) is { Length: > 0 } name ? name : FilePath;

    /// <summary>"+12 −3"; null for a change that changed nothing.</summary>
    public string? Counts => Item is ChangeItem { Added: var added, Removed: var removed } && added + removed > 0
        ? string.Create(CultureInfo.InvariantCulture, $"+{added} −{removed}")
        : null;

    /// <summary>Why a file was not changed.</summary>
    public string? Problem => (Item as ChangeItem)?.Problem;

    public IReadOnlyList<DiffLine> DiffLines => IsExpanded ? _lines : [.. _lines.Take(FewLines)];

    /// <summary>What a click on a change does; null when all of it shows already.</summary>
    public string? MoreLines => _lines.Count <= FewLines ? null : IsExpanded ? "Show less" : $"Show all {_lines.Count} lines";

    public IReadOnlyList<AskedQuestion> Questions => (Item as AskItem)?.Questions ?? [];

    /// <summary>The chat waits for the user's answer to it.</summary>
    public bool WaitsForAnswer => IsAtWork && Item is AskItem { Answered: false };

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    partial void OnItemChanged(ChatItem value)
    {
        ReadLines();
        OnPropertyChanged(string.Empty); // nearly all of it reads the item
    }

    private static string Cut(string text, int most)
    {
        if (text.Length <= most)
        {
            return text;
        }

        var keep = char.IsHighSurrogate(text[most - 1]) ? most - 1 : most; // never half an emoji
        return string.Create(CultureInfo.InvariantCulture, $"{text.AsSpan(0, keep)} ⋯ {text.Length - keep:N0} more characters");
    }

    private void ReadLines()
    {
        _lines.Clear();
        if (Item is not ChangeItem change)
        {
            return;
        }

        foreach (var hunk in change.Hunks)
        {
            if (_lines.Count > 0)
            {
                _lines.Add(new DiffLine("⋯", '@'));
            }

            _lines.AddRange(hunk.Lines.Select(l => new DiffLine(Cut(l, MostOfLine), l is ['+' or '-', ..] ? l[0] : ' ')));
        }

        var (shown, words) = (0, 0);
        while (shown < Math.Min(_lines.Count, MostLines) && (words += _lines[shown].Text.Length) <= MostOfDiff)
        {
            shown++;
        }

        if (shown < _lines.Count)
        {
            var left = _lines.Count - shown;
            _lines.RemoveRange(shown, left);
            _lines.Add(new DiffLine($"⋯ {left} more lines", '@'));
        }
    }
}
