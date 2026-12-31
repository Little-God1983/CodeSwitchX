using System.Globalization;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Yard;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Project;

/// <summary>A conversation in the list of earlier chats.</summary>
public sealed partial class EarlierChatRow(EarlierChat chat, DateTimeOffset now, Action<string> open) : ObservableObject
{
    /// <summary>It is the one being read.</summary>
    [ObservableProperty]
    private bool _isShown;

    public EarlierChat Chat { get; } = chat;

    public string Title => Chat.Title;

    public string Age { get; } = ChatRowViewModel.FormatElapsed(now - chat.LastUsedAt);

    public string Tip => $"{Title}\nLast used {Chat.LastUsedAt.ToLocalTime().ToString("f", CultureInfo.GetCultureInfo("en-US"))}";

    [RelayCommand]
    private void Open() => open(Chat.Id);
}

/// <summary>"Earlier chats" of the project on screen (#548): in place of its chat list while it is open. UI thread.</summary>
/// <param name="source">Null where there is none: the list cannot be opened.</param>
/// <param name="open">Shows the conversation of the chat with this id.</param>
public sealed partial class EarlierChatsViewModel(EarlierChats? source, Action<string> open, IUiDispatcher ui, TimeProvider time, ILogger<EarlierChatsViewModel> logger) : ObservableObject
{
    internal const string Looking = "Looking…";
    internal const string None = "No earlier chats in this project.";
    internal const string NoneFits = "No title has these words.";
    internal const string Failed = "The earlier chats could not be read. The log says why.";

    private WorkspaceTileViewModel? _tile;
    private IReadOnlyList<EarlierChatRow> _all = [];
    private string? _shown;

    /// <summary>What there is is known: before that, and when it could not be read, the message says so whatever is searched for.</summary>
    private bool _isKnown;

    /// <summary>Which look at the chats is the latest: what an older one found is not the project's any more, or not what is there now.</summary>
    private int _look;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _search = "";

    /// <summary>Those that fit <see cref="Search"/>, the latest used first.</summary>
    [ObservableProperty]
    private IReadOnlyList<EarlierChatRow> _rows = [];

    /// <summary>What stands in place of rows; null while there are some.</summary>
    [ObservableProperty]
    private string? _message;

    public bool IsThere => source is not null;

    /// <summary>The project on screen is this one: another's list closes.</summary>
    public void Of(WorkspaceTileViewModel? tile)
    {
        if (_tile != tile)
        {
            _tile = tile;
            IsOpen = false;
        }
    }

    /// <summary>The chat that is read now; null for none.</summary>
    public void Mark(string? chat)
    {
        _shown = chat;
        foreach (var row in _all)
        {
            row.IsShown = IsRead(row);
        }
    }

    /// <summary>A chat came to the project's list, or left it.</summary>
    public void Refresh()
    {
        if (IsOpen)
        {
            _ = LookAsync();
        }
    }

    partial void OnIsOpenChanged(bool value)
    {
        _look++;
        (_all, _isKnown) = ([], false);
        Search = "";
        Narrow();
        if (value)
        {
            Message = Looking;
            _ = LookAsync();
        }
    }

    partial void OnSearchChanged(string value) => Narrow();

    /// <summary>Never faults.</summary>
    private async Task LookAsync()
    {
        if (source is null || _tile is not { } tile)
        {
            return;
        }

        var look = ++_look;
        var listed = tile.ListedOnYard;
        IReadOnlyList<EarlierChat>? found = null;
        try
        {
            found = await Task.Run(() => source.OfAsync(tile.Id, listed, CancellationToken.None)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The earlier chats of {Project} could not be read", tile.Name);
        }

        ui.Post(() =>
        {
            if (look != _look)
            {
                return;
            }

            if (found is null)
            {
                (_all, _isKnown, Rows, Message) = ([], false, [], Failed);
                return;
            }

            if (_isKnown && _all.Select(r => r.Chat).SequenceEqual(found))
            {
                return; // a click on a row that is made anew between its press and its release does nothing
            }

            _isKnown = true;
            var now = time.GetUtcNow();
            _all = [.. found.Select(c => new EarlierChatRow(c, now, open))];
            Mark(_shown);
            Narrow();
        });
    }

    private void Narrow()
    {
        Rows = [.. _all.Where(r => r.Chat.Fits(Search))];
        if (_isKnown)
        {
            Message = Rows.Count > 0 ? null : _all.Count > 0 ? NoneFits : None;
        }
    }

    private bool IsRead(EarlierChatRow row) => string.Equals(row.Chat.Id, _shown, StringComparison.OrdinalIgnoreCase);
}
