using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeSwitchX.UI.Project;

/// <summary>
/// What a chat that runs in CodeSwitchX is written to with (#530), and what it says before its transcript does: the answer as it is written, the
/// messages it has not taken. One per chat shown. UI thread.
/// </summary>
public sealed partial class ChatWriterViewModel : ObservableObject, IDisposable
{
    /// <summary>The answer is drawn anew at most this often: it may come in dozens of pieces a second.</summary>
    public static readonly TimeSpan LiveEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>How long a message the chat took is still shown when the conversation does not get it: a command has no words there.</summary>
    public static readonly TimeSpan TakenStays = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan DraftAfter = TimeSpan.FromSeconds(1);

    private readonly ChatViewModel _chat;
    private readonly IHostedChats _hosted;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;
    private readonly ITimer _draft;
    private readonly ITimer _live;
    private readonly ITimer _taken;

    /// <summary>What was sent and the conversation does not show yet, in its order.</summary>
    private readonly List<Sent> _sent = [];

    /// <summary>The ids of those that are back in the box: a chat that dies says it of them again.</summary>
    private readonly HashSet<string> _backInBox = [];

    /// <summary>What came back, as it was put in front of the text: one that comes back after it goes behind it.</summary>
    private string _inFront = "";

    /// <summary>What the list puts between what came back and the draft (<see cref="TakenDraft.Text"/>).</summary>
    private const string BetweenDrafts = "\n\n";

    private volatile bool _disposed;
    private string? _notSent;
    private int _liveAsked;

    [ObservableProperty]
    private string _text;

    /// <summary>What went wrong last, until it is over.</summary>
    [ObservableProperty]
    private string? _problem;

    /// <summary>A turn runs that can be stopped.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    private bool _isAtWork;

    public ChatWriterViewModel(ChatViewModel chat, IHostedChats hosted, IUiDispatcher ui, TimeProvider time)
    {
        _chat = chat;
        _hosted = hosted;
        _ui = ui;
        _time = time;
        _text = "";
        _draft = NewTimer(() => _ = SaveDraftAsync());
        _live = NewTimer(ShowLive);
        _taken = NewTimer(ShowWaiting);
        _chat.Items.CollectionChanged += OnItemsChanged;
        _hosted.Changed += OnChanged;
        _hosted.Written += OnWritten;
        _hosted.Returned += OnReturned;
        var draft = TakeOver();
        _text = draft.Text;
        _inFront = string.Join(BetweenDrafts, draft.Returned.Select(m => m.Text));
        Show();
    }

    public string SessionId => _chat.SessionId;

    /// <summary>Whether it goes with this conversation on screen: one closed and opened again is another.</summary>
    internal bool IsOf(ChatViewModel? chat) => ReferenceEquals(_chat, chat);

    /// <summary>The messages the conversation does not show yet, as they were sent.</summary>
    public ObservableCollection<WaitingMessage> Waiting { get; } = [];

    /// <summary>What is written is kept when the chat is left.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        TakeReturned();
        _disposed = true; // what comes back from here on is in front of what is saved now
        _chat.Items.CollectionChanged -= OnItemsChanged;
        _hosted.Changed -= OnChanged;
        _hosted.Written -= OnWritten;
        _hosted.Returned -= OnReturned;
        _draft.Dispose();
        _live.Dispose();
        _taken.Dispose();
        _ = SaveDraftAsync();
    }

    /// <summary>Says why the chat did not start.</summary>
    internal void Tell(string problem)
    {
        _notSent = problem;
        Show();
    }

    /// <summary>Never fails: the list logs what goes wrong.</summary>
    internal Task SaveDraftAsync() => _hosted.SaveDraftAsync(SessionId, Text);

    /// <summary>Another may be sent while this one is on its way: a chat at rest takes a few seconds to start.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SendAsync()
    {
        var text = Text.TrimEnd();
        if (text.Length == 0)
        {
            return;
        }

        var sent = new Sent(new WaitingMessage(Guid.NewGuid().ToString(), text, _time.GetUtcNow()));
        _sent.Add(sent);
        Text = "";
        _inFront = "";
        _notSent = null;
        Show();
        _chat.ShowEnd();
        var sending = _hosted.SendAsync(SessionId, sent.Message.Id, text, CancellationToken.None);
        _ = SaveDraftAsync(); // after: the message is kept with what is on its way by then
        try
        {
            await sending.ConfigureAwait(false);
        }
        catch (YardActionException)
        {
            // it came back (OnReturned)
        }

        _ui.Post(() =>
        {
            sent.IsAccepted = true;
            Show();
        });
    }

    [RelayCommand(CanExecute = nameof(IsAtWork))]
    private async Task StopAsync()
    {
        try
        {
            await _hosted.StopTurnAsync(SessionId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (YardActionException ex)
        {
            _ui.Post(() =>
            {
                _notSent = ex.Message;
                Show();
            });
        }
    }

    /// <summary>In front of what was typed meanwhile, and behind what came back before.</summary>
    private void PutBack(string text)
    {
        var (front, typed) = StillInFront() ? (_inFront, Text[_inFront.Length..]) : ("", Text);
        _inFront = front.Length == 0 ? text : $"{front}\r\n\r\n{text}";
        Text = typed.Length == 0 ? _inFront : front.Length == 0 ? $"{text}\r\n\r\n{typed}" : $"{_inFront}{typed}";
    }

    /// <summary>The user may have written on right behind it, or changed it: then it is what they typed.</summary>
    private bool StillInFront() => _inFront.Length > 0 && Text.StartsWith(_inFront, StringComparison.Ordinal)
        && (Text.Length == _inFront.Length || Text[_inFront.Length..].ReplaceLineEndings("\n").StartsWith(BetweenDrafts, StringComparison.Ordinal));

    partial void OnTextChanged(string value)
    {
        if (!_disposed)
        {
            _draft.Change(DraftAfter, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => ShowWaiting();

    private void OnChanged(string sessionId)
    {
        if (IsThis(sessionId))
        {
            _ui.Post(Show);
        }
    }

    private void OnWritten(string sessionId, string text)
    {
        if (IsThis(sessionId) && Interlocked.Exchange(ref _liveAsked, 1) == 0 && !_disposed)
        {
            _live.Change(LiveEvery, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnReturned(string sessionId)
    {
        if (IsThis(sessionId))
        {
            _ui.Post(TakeReturned);
        }
    }

    private void TakeReturned()
    {
        if (!_disposed && TakeOver().Returned is { Count: > 0 } returned)
        {
            PutBack(string.Join("\r\n\r\n", returned.Select(m => m.Text)));
            Show();
        }
    }

    private TakenDraft TakeOver()
    {
        var draft = _hosted.TakeDraft(SessionId);
        if (draft.Returned.Count > 0)
        {
            _backInBox.UnionWith(draft.Returned.Select(m => m.Id));
            _sent.RemoveAll(s => _backInBox.Contains(s.Message.Id));
            _notSent = draft.Reason;
        }

        return draft;
    }

    private void Show()
    {
        if (_disposed)
        {
            return;
        }

        var chat = _hosted.Get(SessionId);
        IsAtWork = chat?.Status is { State: not HostedState.Idle };
        Problem = _notSent ?? chat?.Trouble;
        ShowLive();
        ShowWaiting();
    }

    private void ShowLive()
    {
        Volatile.Write(ref _liveAsked, 0); // before the look: what is written from here on is shown by the next one
        if (!_disposed)
        {
            var status = _hosted.Get(SessionId)?.Status;
            _chat.ShowLive(status?.LiveText ?? "", status?.LastAnswerId);
        }
    }

    /// <summary>
    /// A message is shown until the conversation has it, or it was taken and does not come there. A chat that took it writes it down in the same moment.
    /// </summary>
    private void ShowWaiting()
    {
        if (_disposed)
        {
            return;
        }

        var now = _time.GetUtcNow();
        var chat = _hosted.Get(SessionId);
        List<WaitingMessage> waits = [.. chat?.Status?.Waiting ?? [], .. chat?.Sending ?? []];
        foreach (var message in waits.Where(m => !_sent.Exists(s => s.Message.Id == m.Id) && !_backInBox.Contains(m.Id)))
        {
            _sent.Add(new Sent(message) { IsAccepted = true }); // sent before the chat was left, or the app was started anew
        }

        foreach (var sent in _sent.Where(s => s.IsAccepted && s.TakenAt is null && waits.All(m => m.Id != s.Message.Id)))
        {
            sent.TakenAt = now;
            _taken.Change(TakenStays, Timeout.InfiniteTimeSpan);
            _ = _chat.LookNowAsync();
        }

        _sent.RemoveAll(s => _chat.Shows(s.Message.Id) || s.TakenAt + TakenStays <= now);
        if (!Waiting.Select(w => w.Id).SequenceEqual(_sent.Select(s => s.Message.Id)))
        {
            Waiting.Clear();
            foreach (var sent in _sent)
            {
                Waiting.Add(sent.Message with { Text = CrossSessionMessage.WordsOf(sent.Message.Text) });
            }
        }
    }

    private bool IsThis(string sessionId) => string.Equals(sessionId, SessionId, StringComparison.OrdinalIgnoreCase);

    private ITimer NewTimer(Action act) => _time.CreateTimer(_ => _ui.Post(() =>
    {
        if (!_disposed)
        {
            act();
        }
    }), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    private sealed class Sent(WaitingMessage message)
    {
        public WaitingMessage Message => message;

        /// <summary>The ask is answered: from here on the chat host says whether it waits.</summary>
        public bool IsAccepted { get; set; }

        public DateTimeOffset? TakenAt { get; set; }
    }
}
