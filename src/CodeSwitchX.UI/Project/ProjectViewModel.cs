using CodeSwitchX.UI.Yard;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeSwitchX.UI.Project;

/// <summary>The project on screen in the app's own view (#516): its tile's chats, and which of them is shown. UI thread.</summary>
public sealed partial class ProjectViewModel : ObservableObject
{
    /// <summary>The chat each project showed last in this run: it comes back at it.</summary>
    private readonly Dictionary<Guid, string> _lastShown = [];

    /// <summary>The project's tile, whose rows are the chat list; null before the first and once the project is removed.</summary>
    [ObservableProperty]
    private WorkspaceTileViewModel? _tile;

    /// <summary>The chat shown, by its session id; null for none. It stays when its row leaves the list, until another is chosen.</summary>
    [ObservableProperty]
    private string? _chatId;

    /// <summary>The row of the chat shown; null when it has none.</summary>
    [ObservableProperty]
    private ChatRowViewModel? _selectedChat;

    /// <summary>Shows the project, at <paramref name="chat"/> when it names one: else at the one shown last, one that waits for the user, or the first.</summary>
    public void Show(WorkspaceTileViewModel tile, string? chat)
    {
        Tile = tile;
        ShowChat(chat
            ?? (_lastShown.GetValueOrDefault(tile.Id) is { } last && RowOf(last) is not null ? last : null)
            ?? (tile.Chats.FirstOrDefault(c => c.NeedsUser) ?? tile.Chats.FirstOrDefault())?.SessionId);
    }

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

    private void ShowChat(string? chat)
    {
        ChatId = chat;
        SelectedChat = chat is null ? null : RowOf(chat);
        if (chat is not null && Tile is { } tile)
        {
            _lastShown[tile.Id] = chat;
        }
    }

    /// <summary>The list lets go of a row that left it: the chat stays on screen, as the user is reading it.</summary>
    partial void OnSelectedChatChanged(ChatRowViewModel? value)
    {
        if (value is not null && value.SessionId != ChatId)
        {
            ShowChat(value.SessionId);
        }
    }

    private ChatRowViewModel? RowOf(string chat) => Tile?.Chats.FirstOrDefault(c => string.Equals(c.SessionId, chat, StringComparison.OrdinalIgnoreCase));
}
