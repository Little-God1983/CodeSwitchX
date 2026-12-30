using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>#486: a chat's row says what its last turn came to, as the chat ledger has it.</summary>
public partial class YardViewModelTests
{
    /// <summary>A ledger the test writes in.</summary>
    private sealed class FakeLedger : IChatLedger
    {
        private readonly Dictionary<string, ChatLedgerEntry> _entries = [];

        public ChatLedgerEntry? Of(string sessionId) => _entries.GetValueOrDefault(sessionId);

        public IReadOnlyList<ChatLedgerEntry> Entries => [.. _entries.Values];

        public IReadOnlyList<ChatLedgerEntry> InTheMaking => [];

        public Task<ChatLedgerEntry?> EntryAsync(string sessionId, DateTimeOffset turnEndedAt, CancellationToken ct) => Task.FromResult(Of(sessionId));

        public Task<CaughtUp> CatchUpAsync(string sessionId, DateTimeOffset after, CancellationToken ct) => Task.FromResult<CaughtUp>(default);

        public event Action<ChatLedgerEntry>? Changed;

        public event Action<ChatLedgerEntry>? Passed
        {
            add { }
            remove { }
        }

        public void Put(ChatLedgerEntry entry, bool announce = true)
        {
            _entries[entry.SessionId] = entry;
            if (announce)
            {
                Announce(entry);
            }
        }

        public void Announce(ChatLedgerEntry entry) => Changed?.Invoke(entry);
    }

    private readonly FakeLedger _ledger = new();

    private async Task<YardViewModel> LedgerYardAsync()
    {
        var pricing = Substitute.For<IPricingProvider>();
        pricing.Pricing.Returns(PricingTable.Default);
        var yard = new YardViewModel(_store, _registry, _engine, pricing, new GitInspector(NoGit), _bus, new ImmediateDispatcher(), _time,
            NullLogger<YardViewModel>.Instance, ledger: _ledger);
        await yard.InitializeAsync(CancellationToken.None);
        return yard;
    }

    private ChatLedgerEntry Done(string id, string outcome, DateTimeOffset? at = null) =>
        new(id, _shop.Id, LedgerKind.Finished, at ?? _time.GetUtcNow(), null, outcome, null);

    private string? TipOf(YardViewModel yard, string id) => yard.FindTile(_shop.Id)!.Chats.Single(c => c.SessionId == id).LastTurnTip;

    private void Shows(string id, SessionState state = SessionState.Working, long version = 0) =>
        _bus.Publish(new SessionChanged(null, Snapshot(id, _shop.Id, state) with { Version = version }));

    [Fact]
    public async Task A_chat_s_row_says_what_its_last_turn_came_to_once_its_entry_is_made()
    {
        var yard = await LedgerYardAsync();
        Shows("s1");
        Shows("s2");
        TipOf(yard, "s1").ShouldBeNull();

        _ledger.Put(Done("s1", "the tests pass"));

        TipOf(yard, "s1").ShouldBe("Finished 12:00: the tests pass");
        TipOf(yard, "s2").ShouldBeNull("another chat's");

        _time.Advance(TimeSpan.FromMinutes(5));
        _ledger.Put(Done("s1", "the PR is merged"));
        TipOf(yard, "s1").ShouldBe("Finished 12:05: the PR is merged");
    }

    /// <summary>After a restart the entries may be read before the chats have their rows, and a row comes and goes with its chat and its tile.</summary>
    [Fact]
    public async Task A_row_made_after_the_entry_says_it_too()
    {
        _resolver.SetRoots(WorkspaceResolver.RootsOf([_app, _shop]));
        _ledger.Put(Done("s1", "the tests pass"));
        var yard = await LedgerYardAsync();

        _engine.Apply(Hook("s1", "UserPromptSubmit", SessionSignal.PromptSubmit, @"c:\repo\shop") with { Prompt = "run the tests" });
        TipOf(yard, "s1").ShouldBe("Finished 12:00: the tests pass");
        _engine.Apply(Hook("s1", "Stop", SessionSignal.Stop, @"c:\repo\shop"));

        // Hidden for being idle and shown again, on the timer's look: no change of the chat's comes with it.
        yard.HideIdleAfter = TimeSpan.Zero;
        yard.FindTile(_shop.Id)!.Chats.ShouldBeEmpty();
        yard.HideIdleAfter = null;
        TipOf(yard, "s1").ShouldBe("Finished 12:00: the tests pass");

        _bus.Publish(new WorkspaceUnregistered(_shop.Id));
        _bus.Publish(new WorkspaceRegistered(_shop));
        TipOf(yard, "s1").ShouldBe("Finished 12:00: the tests pass");
    }

    /// <summary>The chat's row was there before its entry was, which nobody announced to the Yard: its next change brings it.</summary>
    [Fact]
    public async Task A_chat_s_change_brings_its_row_up_to_the_entry()
    {
        var yard = await LedgerYardAsync();
        Shows("s1");
        _ledger.Put(Done("s1", "the tests pass"), announce: false);

        Shows("s1", SessionState.Idle, version: 5);

        TipOf(yard, "s1").ShouldBe("Finished 12:00: the tests pass");
    }

    [Fact]
    public async Task An_entry_of_a_chat_on_no_tile_changes_nothing()
    {
        var yard = await LedgerYardAsync();
        Shows("s1");

        _ledger.Put(Done("elsewhere", "the tests pass"));

        yard.Tiles.SelectMany(t => t.Chats).ShouldHaveSingleItem().LastTurnTip.ShouldBeNull();
    }

    /// <summary>The entries saved before are read while turns end: one may be announced after the entry that took its place.</summary>
    [Fact]
    public async Task An_older_entry_announced_late_does_not_take_a_newer_one_s_place()
    {
        var yard = await LedgerYardAsync();
        Shows("s1");
        _ledger.Put(Done("s1", "the PR is merged"));

        _ledger.Announce(Done("s1", "the tests pass", _time.GetUtcNow().AddHours(-1)));

        TipOf(yard, "s1").ShouldBe("Finished 12:00: the PR is merged");
    }

    [Fact]
    public async Task Once_the_day_is_over_a_turn_is_told_with_its_day()
    {
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Late", new TimeSpan(11, 58, 0), "Late", "Late")); // 23:58 there
        var yard = await LedgerYardAsync();
        Shows("s1");
        _ledger.Put(Done("s1", "the tests pass"));
        TipOf(yard, "s1").ShouldBe("Finished 23:58: the tests pass");

        _time.Advance(TimeSpan.FromMinutes(1));
        TipOf(yard, "s1").ShouldBe("Finished 23:58: the tests pass");
        _time.Advance(TimeSpan.FromMinutes(2));

        TipOf(yard, "s1").ShouldBe("Finished 23 Sep 23:58: the tests pass");
    }

    [Fact]
    public async Task A_closed_Yard_listens_to_the_ledger_no_more()
    {
        var yard = await LedgerYardAsync();
        Shows("s1");

        yard.Dispose();
        _ledger.Put(Done("s1", "the tests pass"));

        TipOf(yard, "s1").ShouldBeNull();
    }
}
