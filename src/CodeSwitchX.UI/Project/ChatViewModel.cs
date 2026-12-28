using System.Collections.ObjectModel;
using System.Globalization;
using CodeSwitchX.Chats;
using CodeSwitchX.UI.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Project;

/// <summary>
/// A chat's conversation on screen (#516), read from its transcript and followed while it is open. The file is read on the pool, one read at
/// a time; everything else is on the UI thread.
/// </summary>
public sealed partial class ChatViewModel : ObservableObject, IDisposable
{
    /// <summary>How often what the chat wrote on is looked for. No file watcher: Windows does not reliably tell of a file that is held open.</summary>
    public static readonly TimeSpan LookInterval = TimeSpan.FromMilliseconds(500);

    private readonly ConversationFile _file;
    private readonly Func<string, bool> _fromRaven;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;
    private readonly ILogger<ChatViewModel> _logger;
    private readonly SemaphoreSlim _reads = new(1, 1);
    private readonly CancellationTokenSource _closed = new();
    private readonly Dictionary<string, ChatItemViewModel> _byId = new(StringComparer.Ordinal);
    private ITimer? _looks;
    private int _loadingOlder;
    private bool _failed;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _hasOlder;

    /// <summary>Why there is nothing to read; null when there is something.</summary>
    [ObservableProperty]
    private string? _problem;

    /// <summary>The chat works or waits for the user: a step without an end still runs.</summary>
    [ObservableProperty]
    private bool _isAtWork;

    /// <param name="fromRaven">Whether a messaging socket is one of Raven's.</param>
    public ChatViewModel(string sessionId, ConversationFile file, Func<string, bool> fromRaven, IUiDispatcher ui, TimeProvider time, ILogger<ChatViewModel> logger)
    {
        SessionId = sessionId;
        _file = file;
        _fromRaven = fromRaven;
        _ui = ui;
        _time = time;
        _logger = logger;
    }

    public string SessionId { get; }

    /// <summary>Nothing is read any more.</summary>
    public bool IsClosed => _closed.IsCancellationRequested;

    public ObservableCollection<ChatItemViewModel> Items { get; } = [];

    /// <summary>Shows the newest page and follows the chat from then on. Never throws for a file that cannot be read: <see cref="Problem"/> says it.</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        IsLoading = true;
        await ReadAsync(_file.ReadNewest, page =>
        {
            Apply(page, older: false);
            IsLoading = false;
            _looks ??= _time.CreateTimer(_ => _ = LookAsync(), null, LookInterval, LookInterval);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Shows what was said before; nothing while that is on its way or none is left.</summary>
    public async Task LoadOlderAsync()
    {
        if (!HasOlder || Interlocked.Exchange(ref _loadingOlder, 1) == 1)
        {
            return;
        }

        try
        {
            var goOn = true;
            while (goOn)
            {
                goOn = false; // unless a page comes that holds nothing to show, and there are more
                await ReadAsync(_file.ReadOlder, page =>
                {
                    Apply(page, older: true);
                    goOn = page is { Items.Count: 0, HasOlder: true };
                }, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            Volatile.Write(ref _loadingOlder, 0);
        }
    }

    public void Dispose()
    {
        _closed.Cancel();
        _looks?.Dispose();
    }

    partial void OnIsAtWorkChanged(bool value)
    {
        foreach (var item in Items)
        {
            item.IsAtWork = value;
        }
    }

    /// <summary>A tick that finds a read going on is passed over: the next one is half a second away.</summary>
    private async Task LookAsync()
    {
        if (_reads.CurrentCount > 0)
        {
            await ReadAsync(_file.ReadNew, page => Apply(page, older: false), CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Reads a page and shows it with <paramref name="show"/>; done once it shows, or the chat is closed.</summary>
    private async Task ReadAsync(Func<ConversationPage> read, Action<ConversationPage> show, CancellationToken ct)
    {
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
            await _reads.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var page = await Task.Run(read, stop.Token).ConfigureAwait(false);
                await OnUiAsync(() => show(page)).ConfigureAwait(false);
                _failed = false;
            }
            finally
            {
                _reads.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // closed: nobody looks at it any more
        }
        catch (Exception ex)
        {
            if (!_failed)
            {
                _failed = true; // it is looked for twice a second: said once
                _logger.LogWarning(ex, "The conversation of chat {SessionId} could not be read", SessionId);
            }

            await OnUiAsync(() =>
            {
                Problem = Items.Count == 0 ? $"The conversation could not be read: {ex.Message}" : null;
                IsLoading = false;
                _looks ??= _time.CreateTimer(_ => _ = LookAsync(), null, LookInterval, LookInterval);
            }).ConfigureAwait(false);
        }
    }

    private Task OnUiAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(() =>
        {
            try
            {
                if (!_closed.IsCancellationRequested)
                {
                    action();
                }

                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    private void Apply(ConversationPage page, bool older)
    {
        if (page.Reset)
        {
            Restart(page.Items);
        }
        else
        {
            var place = 0;
            foreach (var item in page.Items)
            {
                if (_byId.TryGetValue(item.Id, out var shown))
                {
                    shown.Item = item;
                }
                else
                {
                    Items.Insert(older ? place++ : Items.Count, _byId[item.Id] = Shown(item));
                }
            }
        }

        HasOlder = page.HasOlder;
        Problem = Items.Count == 0 && !HasOlder ? "This chat has no conversation yet." : null;
    }

    /// <summary>The file was written anew: what is still in it stays as the user left it.</summary>
    private void Restart(IReadOnlyList<ChatItem> items)
    {
        var before = _byId.ToDictionary();
        _byId.Clear();
        Items.Clear();
        foreach (var item in items)
        {
            if (before.TryGetValue(item.Id, out var shown))
            {
                shown.Item = item;
            }

            Items.Add(_byId[item.Id] = shown ?? Shown(item));
        }
    }

    private ChatItemViewModel Shown(ChatItem item) => new(item, SenderOf(item), TimeOf(item.At), IsAtWork);

    private string SenderOf(ChatItem item) => item is not PromptItem prompt ? ""
        : prompt.SenderSocket is { } socket && _fromRaven(socket) ? "Raven"
        : prompt.FromChat ? "Another chat"
        : "You";

    /// <summary>"14:32", with its day when that is not today.</summary>
    private string? TimeOf(DateTimeOffset? at)
    {
        if (at is not { } utc)
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTime(utc, _time.LocalTimeZone);
        return local.ToString(local.Date == _time.GetLocalNow().Date ? "HH:mm" : "d MMM HH:mm", CultureInfo.InvariantCulture);
    }
}
