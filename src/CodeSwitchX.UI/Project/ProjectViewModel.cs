using System.Collections.Specialized;
using System.ComponentModel;
using CodeSwitchX.Chats;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Yard;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Project;

/// <summary>The project on screen in the app's own view (#516): its tile's chats, and the one of them that is read. UI thread.</summary>
public sealed partial class ProjectViewModel : ObservableObject
{
    private readonly Func<string, ChatViewModel> _open;
    private readonly ChatAsks _asks;
    private readonly IUiDispatcher _ui;
    private readonly IHostedChats? _hosted;
    private readonly HostedPrompts? _prompts;
    private readonly TimeProvider _time;

    /// <summary>When the last prompt's card went.</summary>
    private DateTimeOffset _promptGone = DateTimeOffset.MinValue;
    private readonly ChatMove? _move;
    private readonly ITimer _looksElsewhere;

    /// <summary>How often it is looked whether the chat shown runs in a terminal: nothing tells of that.</summary>
    public static readonly TimeSpan LookElsewhereEvery = TimeSpan.FromSeconds(2);

    private bool _inTerminal;

    /// <summary>The chat on its way out of VS Code, which need not be the one shown any more; null for none.</summary>
    private string? _moving;

    /// <summary>Why a chat did not come here.</summary>
    private (string Chat, string Why)? _notMoved;

    /// <summary>The chat shown is closed: it ran here and was closed while the user looked at it, or it is an earlier one. It has no tab in VS Code to close.</summary>
    private bool _closedHere;

    /// <summary>From when to when the app was closed (#530); null when that is not known. What a chat wrote meanwhile is marked the first time it is opened.</summary>
    public (DateTimeOffset From, DateTimeOffset To)? Closed { get; set; }

    private readonly HashSet<string> _openedSince = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The chat each project showed last in this run: it comes back at it.</summary>
    private readonly Dictionary<Guid, string> _lastShown = [];

    /// <summary>The project's tile, whose rows are the chat list; null before the first and once the project is removed.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenInVsCodeCommand), nameof(NewChatCommand))]
    private WorkspaceTileViewModel? _tile;

    /// <summary>The chat shown, by its session id; null for none. It stays when its row leaves the list, until another is chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Footer), nameof(CanAnswerHere), nameof(CanContinueHere), nameof(CanOpenThere), nameof(HasNoChat), nameof(IsReadOnly))]
    private string? _chatId;

    /// <summary>Where a new chat of the project can start, its first folder first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeveralFolders))]
    private IReadOnlyList<YardFolder> _folders = [];

    /// <summary>The row of the chat shown; null when it has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Footer), nameof(CanAnswerHere), nameof(CanContinueHere), nameof(CanOpenThere))]
    private ChatRowViewModel? _selectedChat;

    /// <summary>The conversation of the chat shown; null for none. Closed while the project is not on screen.</summary>
    [ObservableProperty]
    private ChatViewModel? _chat;

    /// <summary>What the chat shown is written to with; null for one that runs in VS Code (#530), and while the project is not on screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadOnly))]
    private ChatWriterViewModel? _writer;

    /// <summary>What the chat shown asks, the oldest of it; null for nothing, and for a chat that runs in VS Code (#530).</summary>
    [ObservableProperty]
    private ChatPromptViewModel? _prompt;

    /// <summary>The shell shows the project: off the screen, nobody reads and no transcript is followed.</summary>
    [ObservableProperty]
    private bool _isOnScreen;

    public ProjectViewModel(Func<string, ChatViewModel> open, ChatAsks asks, IUiDispatcher ui, IHostedChats? hosted = null,
        HostedPrompts? prompts = null, TimeProvider? time = null, ChatMove? move = null, EarlierChats? earlier = null, ILogger<EarlierChatsViewModel>? logger = null)
    {
        _open = open;
        _asks = asks;
        _ui = ui;
        _hosted = hosted;
        _prompts = prompts;
        _time = time ?? TimeProvider.System;
        _move = move;
        Earlier = new EarlierChatsViewModel(earlier, ShowEarlier, ui, _time, logger ?? NullLogger<EarlierChatsViewModel>.Instance);
        _looksElsewhere = _time.CreateTimer(_ => ui.Post(LookElsewhere), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (hosted is not null)
        {
            hosted.Changed += id => ui.Post(() =>
            {
                Earlier.Refresh();
                if (IsShown(id))
                {
                    if (Writer?.SessionId == id && !RunsHere(id) && Chat is { IsLoading: false, Items.Count: 0 })
                    {
                        ShowChat(FirstChat(but: id)); // closed, and nothing was said in it: there is nothing to read or to continue
                        return;
                    }

                    TakeWriter();
                }
            });
        }

        if (prompts is not null)
        {
            prompts.Changed += id => ui.Post(() =>
            {
                if (IsShown(id))
                {
                    TakePrompt();
                }
            });
        }

        // Who holds a prompt changes while the chat waits all along.
        asks.Opened += _ => ui.Post(TellWhereToAnswer);
        asks.Closed += _ => ui.Post(TellWhereToAnswer);
    }

    /// <summary>The project's conversations that are not on its list any more (#548).</summary>
    public EarlierChatsViewModel Earlier { get; }

    /// <summary>The user goes back to the Yard.</summary>
    public event Action? BackRequested;

    /// <summary>The user goes to the project's VS Code, at this chat when one is shown.</summary>
    public event Action<Guid, string?>? VsCodeRequested;

    /// <summary>The user answers the prompt of the chat shown in Raven's panel, on this project's window.</summary>
    public event Action<Guid>? AnswerRequested;

    /// <summary>Raven's panel holds the prompt this chat waits with; else VS Code has it, or it waits for nothing.</summary>
    public bool CanAnswerHere => SelectedChat is { NeedsUser: true } chat && _asks.Holds(chat.SessionId);

    /// <summary>The chat shown is only read here: a line says where to write.</summary>
    public bool IsReadOnly => Writer is null && ChatId is not null;

    public bool HasNoChat => ChatId is null;

    public bool HasSeveralFolders => Folders.Count > 1;

    /// <summary>Why the chat shown cannot be continued here now, for the user; null when it can.</summary>
    public string? WhyNotHere => ChatId is null ? "No chat is open in this project."
        : CanAnswerHere ? "This chat waits for your answer."
        : _inTerminal ? ChatMove.InTerminal
        : SelectedChat is { NeedsUser: true } ? ChatMove.Waits
        : SelectedChat is { State: SessionState.Working } or { HasOpenJobs: true } ? ChatMove.AtWork
        : null;

    /// <summary>The chat shown is on its way out of VS Code.</summary>
    public bool IsMovingHere => _moving is not null && IsShown(_moving);

    public bool CanContinueHere => _move is not null && _moving is null && ChatId is not null && Writer is null && WhyNotHere is null;

    /// <summary>VS Code can show the chat: one in a terminal would run there a second time.</summary>
    public bool CanOpenThere => ChatId is not null && !CanAnswerHere && !_inTerminal && !IsMovingHere;

    /// <summary>What the line below the conversation says: the chat is only read here, and this is where to write or answer.</summary>
    public string Footer => IsMovingHere ? "Moving the chat here…"
        : _notMoved is { } failed && IsShown(failed.Chat) ? failed.Why
        : WhyNotHere ?? (_closedHere ? "This chat is closed. Continue it here to write again." : "To write here, continue this chat in CodeSwitchX. Its tab in VS Code closes.");

    /// <summary>Whether the chat runs in CodeSwitchX, at rest or not: VS Code is not to open it.</summary>
    public bool RunsHere(string chat) => _hosted?.Has(chat) == true;

    /// <summary>Shows the project, at <paramref name="chat"/> when it names one: else at the one shown last, one that waits for the user, or the first.</summary>
    public void Show(WorkspaceTileViewModel tile, string? chat)
    {
        Tile = tile;
        if (chat is not null && RunsHere(chat))
        {
            Earlier.IsOpen = false; // the list has it
        }

        Folders = YardDirectory.FoldersOf(tile.Workspace, WorkspaceProbe.FoldersOf);
        ShowChat(chat
            ?? (_lastShown.GetValueOrDefault(tile.Id) is { } last && RowOf(last) is not null ? last : null)
            ?? FirstChat());
    }

    /// <summary>Shows the place in the chat on screen, with a frame around it (#517); false when that chat is not the one shown, or has no such item any more.</summary>
    public Task<bool> PointAtAsync(string sessionId, string itemId, CancellationToken ct) =>
        Chat is { } chat && string.Equals(chat.SessionId, sessionId, StringComparison.OrdinalIgnoreCase) ? chat.PointAtAsync(itemId, ct) : Task.FromResult(false);

    /// <summary>The project is gone: nothing is shown.</summary>
    public void Clear()
    {
        if (Tile is { } tile)
        {
            _lastShown.Remove(tile.Id);
        }

        Tile = null;
        ShowChat(null);
    }

    /// <summary>What is written and not sent is kept: the app ends.</summary>
    public Task FlushAsync() => Writer?.SaveDraftAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private void Back() => BackRequested?.Invoke();

    [RelayCommand(CanExecute = nameof(HasProject))]
    private void OpenInVsCode()
    {
        if (Tile is { } tile)
        {
            VsCodeRequested?.Invoke(tile.Id, ChatId is { } chat && !RunsHere(chat) ? chat : null);
        }
    }

    [RelayCommand]
    private void Answer()
    {
        if (Tile is { } tile)
        {
            AnswerRequested?.Invoke(tile.Id);
        }
    }

    private bool HasProject => Tile is not null;

    /// <summary>Takes the chat shown out of VS Code. The user may go on to another meanwhile.</summary>
    [RelayCommand]
    private async Task ContinueHereAsync()
    {
        if (!CanContinueHere || _move is not { } move || Tile is not { } tile || ChatId is not { } chat)
        {
            return;
        }

        var (hasTab, folders) = (SelectedChat?.HasTab == true, Folders.Select(f => f.Path).ToList());
        (_moving, _notMoved) = (chat, null);
        TellWhereToAnswer();
        string? why = null;
        try
        {
            // Off this thread: Claude Code's records and the companions' are read.
            await Task.Run(() => move.ContinueAsync(chat, tile.Workspace, hasTab, folders, CancellationToken.None)).ConfigureAwait(false);
        }
        catch (YardActionException ex)
        {
            why = ex.Message;
        }

        _ui.Post(() =>
        {
            _moving = null;
            if (RunsHere(chat) && IsShown(chat))
            {
                Earlier.IsOpen = false; // it is on the list now
            }

            if (why is not null && RunsHere(chat))
            {
                if (Writer is { } writer && writer.SessionId == chat)
                {
                    writer.Tell(why + " The next message tries again.");
                }
            }
            else if (why is not null)
            {
                _notMoved = (chat, why);
                Earlier.Refresh(); // it may be gone
            }

            TellWhereToAnswer();
        });
    }

    /// <summary>Whether the chat shown, when it is one that is only read here, runs in a terminal.</summary>
    private void LookElsewhere()
    {
        if (_move is not { } move || !IsOnScreen || Writer is not null || ChatId is not { } chat)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            var runs = move.RunsInTerminal(chat);
            _ui.Post(() =>
            {
                if (IsShown(chat) && _inTerminal != runs)
                {
                    _inTerminal = runs;
                    TellWhereToAnswer();
                }
            });
        });
    }

    private bool IsShown(string chat) => string.Equals(chat, ChatId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Starts a chat that runs in CodeSwitchX and shows it at once; its Claude Code starts meanwhile.</summary>
    /// <param name="folder">Null for the project's first. The others go along.</param>
    [RelayCommand(CanExecute = nameof(CanStartChat))]
    private async Task NewChatAsync(YardFolder? folder)
    {
        if (Tile is not { } tile || _hosted is null || Folders.Count == 0)
        {
            return;
        }

        folder ??= Folders[0];
        var id = await _hosted.NewAsync(tile.Id, folder.Path, [.. Folders.Where(f => f != folder).Select(f => f.Path)], model: null, effort: null, CancellationToken.None).ConfigureAwait(false);
        _ui.Post(() =>
        {
            if (Tile == tile)
            {
                Earlier.IsOpen = false; // the list has it
                ShowChat(id);
            }
        });
        try
        {
            await _hosted.WakeAsync(id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (YardActionException ex)
        {
            _ui.Post(() =>
            {
                if (Writer?.SessionId == id)
                {
                    Writer.Tell(ex.Message);
                }
            });
        }
    }

    private bool CanStartChat => HasProject && _hosted is not null;

    /// <summary>One of the earlier chats is read. Nothing of it runs until the user continues it.</summary>
    private void ShowEarlier(string chat)
    {
        ShowChat(chat);
        _closedHere = true;
        TellWhereToAnswer();
    }

    /// <param name="but">A chat that is gone, though its row may still be there.</param>
    private string? FirstChat(string? but = null)
    {
        var chats = Tile?.Chats.Where(c => but is null || !string.Equals(c.SessionId, but, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
        return (chats.Find(c => c.NeedsUser) ?? chats.FirstOrDefault())?.SessionId;
    }

    private void ShowChat(string? chat)
    {
        var left = ChatId;
        if (left != chat)
        {
            (_inTerminal, _notMoved, _closedHere) = (false, null, false);
        }

        ChatId = chat;
        SelectedChat = chat is null ? null : RowOf(chat);
        if (chat is not null && Tile is { } tile)
        {
            _lastShown[tile.Id] = chat;
        }

        Earlier.Mark(chat);
        Read();
        if (left is not null && left != chat)
        {
            _ = _hosted?.CloseUnusedAsync(left); // after the read: what was written in it is its draft now
        }
    }

    /// <summary>The chat shown is read, and written to when it runs in CodeSwitchX.</summary>
    private void Read()
    {
        ReadChat();
        TakeWriter();
        LookElsewhere();
        var every = IsOnScreen && ChatId is not null ? LookElsewhereEvery : Timeout.InfiniteTimeSpan;
        _looksElsewhere.Change(every, every);
    }

    private void TakeWriter()
    {
        var chat = Chat is { IsClosed: false } shown && _hosted?.Has(shown.SessionId) == true ? shown : null;
        if (Chat is { } read)
        {
            read.IsHosted = _hosted?.Has(read.SessionId) == true;
        }

        if (Writer?.SessionId == chat?.SessionId && Writer?.IsOf(chat) != false)
        {
            return;
        }

        _closedHere = Writer is { } before && IsShown(before.SessionId) && !RunsHere(before.SessionId);
        Writer?.Dispose();
        Writer = chat is null ? null : new ChatWriterViewModel(chat, _hosted!, _ui, _time);
        TellWhereToAnswer();
        TakePrompt();
    }

    /// <summary>The oldest prompt has the card. The card stays the same while that one is open: the user may be typing on it.</summary>
    private void TakePrompt()
    {
        var open = Writer is { } writer ? _prompts?.Open(writer.SessionId) ?? [] : [];
        if (open is not [var first, ..])
        {
            _promptGone = Prompt is null ? _promptGone : _time.GetUtcNow();
            Prompt = null;
            return;
        }

        if (Prompt?.Card.Ask.Id != first.Id || Prompt.Card.Ask.SessionId != first.SessionId)
        {
            var next = new ChatPromptViewModel(first, _prompts!, _ui);
            if (Prompt is not null || _time.GetUtcNow() - _promptGone < ChatPromptViewModel.Unread)
            {
                next.OpenAfterAMoment(_time);
            }

            Prompt = next;
        }

        Prompt.WaitBehind(open.Count - 1);
    }

    /// <summary>Reads the chat shown, while the project is on screen; the one before is closed. One that is read already goes on.</summary>
    private void ReadChat()
    {
        var chat = ChatId;
        if (!IsOnScreen && Chat?.SessionId == chat)
        {
            Chat?.Dispose(); // what it says stands on while the view goes
            return;
        }

        if (Chat?.SessionId == chat && Chat is not { IsClosed: true })
        {
            return;
        }

        Chat?.Dispose();
        if (!IsOnScreen)
        {
            Chat = null;
            return;
        }

        Chat = chat is null ? null : _open(chat);
        if (Chat is not null && Closed is { } closed && _openedSince.Add(Chat.SessionId))
        {
            Chat.MarkClosed(closed.From, closed.To);
        }

        TellAtWork();
        _ = Chat?.LoadAsync(CancellationToken.None); // it says itself what went wrong
    }

    partial void OnIsOnScreenChanged(bool value) => Read();

    partial void OnTileChanged(WorkspaceTileViewModel? oldValue, WorkspaceTileViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.Chats.CollectionChanged -= OnChatsChanged;
        }

        if (newValue is not null)
        {
            newValue.Chats.CollectionChanged += OnChatsChanged;
        }

        Earlier.Of(newValue);
    }

    /// <summary>The chat stays on screen when its row goes, as the user is reading it; a project without a chat shows the first that comes.</summary>
    private void OnChatsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Move)
        {
            Earlier.Refresh();
        }

        if (ChatId is null)
        {
            ShowChat(FirstChat());
        }
        else
        {
            SelectedChat = RowOf(ChatId);
        }
    }

    partial void OnSelectedChatChanged(ChatRowViewModel? oldValue, ChatRowViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnRowChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnRowChanged;
            if (newValue.SessionId != ChatId)
            {
                ShowChat(newValue.SessionId);
            }
        }

        TellAtWork();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatRowViewModel.State) or nameof(ChatRowViewModel.HasOpenJobs))
        {
            _notMoved = null; // it is another matter now
            TellAtWork();
            TellWhereToAnswer();
        }
    }

    private void TellAtWork()
    {
        if (Chat is { } chat)
        {
            chat.IsAtWork = SelectedChat is { State: SessionState.Working or SessionState.Waiting };
        }
    }

    private void TellWhereToAnswer()
    {
        OnPropertyChanged(nameof(Footer));
        OnPropertyChanged(nameof(CanAnswerHere));
        OnPropertyChanged(nameof(WhyNotHere));
        OnPropertyChanged(nameof(IsMovingHere));
        OnPropertyChanged(nameof(CanContinueHere));
        OnPropertyChanged(nameof(CanOpenThere));
    }

    private ChatRowViewModel? RowOf(string chat) => Tile?.Chats.FirstOrDefault(c => string.Equals(c.SessionId, chat, StringComparison.OrdinalIgnoreCase));
}
