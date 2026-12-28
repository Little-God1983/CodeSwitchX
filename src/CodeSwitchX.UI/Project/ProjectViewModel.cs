using System.Collections.Specialized;
using System.ComponentModel;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Yard;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeSwitchX.UI.Project;

/// <summary>The project on screen in the app's own view (#516): its tile's chats, and the one of them that is read. UI thread.</summary>
public sealed partial class ProjectViewModel : ObservableObject
{
    private readonly Func<string, ChatViewModel> _open;
    private readonly ChatAsks _asks;

    /// <summary>The chat each project showed last in this run: it comes back at it.</summary>
    private readonly Dictionary<Guid, string> _lastShown = [];

    /// <summary>The project's tile, whose rows are the chat list; null before the first and once the project is removed.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenInVsCodeCommand))]
    private WorkspaceTileViewModel? _tile;

    /// <summary>The chat shown, by its session id; null for none. It stays when its row leaves the list, until another is chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Footer), nameof(CanAnswerHere))]
    private string? _chatId;

    /// <summary>The row of the chat shown; null when it has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Footer), nameof(CanAnswerHere))]
    private ChatRowViewModel? _selectedChat;

    /// <summary>The conversation of the chat shown; null for none. Closed while the project is not on screen.</summary>
    [ObservableProperty]
    private ChatViewModel? _chat;

    /// <summary>The shell shows the project: off the screen, nobody reads and no transcript is followed.</summary>
    [ObservableProperty]
    private bool _isOnScreen;

    public ProjectViewModel(Func<string, ChatViewModel> open, ChatAsks asks, IUiDispatcher ui)
    {
        _open = open;
        _asks = asks;
        // Who holds a prompt changes while the chat waits all along.
        asks.Opened += _ => ui.Post(TellWhereToAnswer);
        asks.Closed += _ => ui.Post(TellWhereToAnswer);
    }

    /// <summary>The user goes back to the Yard.</summary>
    public event Action? BackRequested;

    /// <summary>The user goes to the project's VS Code, at this chat when one is shown.</summary>
    public event Action<Guid, string?>? VsCodeRequested;

    /// <summary>The user answers the prompt of the chat shown in Raven's panel, on this project's window.</summary>
    public event Action<Guid>? AnswerRequested;

    /// <summary>Raven's panel holds the prompt this chat waits with; else VS Code has it, or it waits for nothing.</summary>
    public bool CanAnswerHere => SelectedChat is { NeedsUser: true } chat && _asks.Holds(chat.SessionId);

    /// <summary>What the line below the conversation says: the view is there to read, and this is where to write or answer.</summary>
    public string Footer => ChatId is null ? "No chat is open in this project."
        : CanAnswerHere ? "This chat waits for your answer."
        : SelectedChat is { NeedsUser: true } ? "This chat waits for your answer in VS Code."
        : "To write in this chat, open it in VS Code.";

    /// <summary>Shows the project, at <paramref name="chat"/> when it names one: else at the one shown last, one that waits for the user, or the first.</summary>
    public void Show(WorkspaceTileViewModel tile, string? chat)
    {
        Tile = tile;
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

    [RelayCommand]
    private void Back() => BackRequested?.Invoke();

    [RelayCommand(CanExecute = nameof(HasProject))]
    private void OpenInVsCode()
    {
        if (Tile is { } tile)
        {
            VsCodeRequested?.Invoke(tile.Id, ChatId);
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

    private string? FirstChat() => (Tile?.Chats.FirstOrDefault(c => c.NeedsUser) ?? Tile?.Chats.FirstOrDefault())?.SessionId;

    private void ShowChat(string? chat)
    {
        ChatId = chat;
        SelectedChat = chat is null ? null : RowOf(chat);
        if (chat is not null && Tile is { } tile)
        {
            _lastShown[tile.Id] = chat;
        }

        Read();
    }

    /// <summary>Reads the chat shown, while the project is on screen; the one before is closed. One that is read already goes on.</summary>
    private void Read()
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
    }

    /// <summary>The chat stays on screen when its row goes, as the user is reading it; a project without a chat shows the first that comes.</summary>
    private void OnChatsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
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
        if (e.PropertyName is nameof(ChatRowViewModel.State))
        {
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
    }

    private ChatRowViewModel? RowOf(string chat) => Tile?.Chats.FirstOrDefault(c => string.Equals(c.SessionId, chat, StringComparison.OrdinalIgnoreCase));
}
