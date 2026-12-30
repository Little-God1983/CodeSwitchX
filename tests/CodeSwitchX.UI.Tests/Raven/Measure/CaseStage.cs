using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Api;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>What a brain of a case is made with: what the app gives the brain of a Raven chat (<c>App.ConfigureServices</c>).</summary>
/// <param name="Asked">The server's too: by it the tools that act know that the brain is in the user's question, or in a report's turn.</param>
internal sealed record BrainSetup(AppPaths Paths, BrainRole Role, BrainChat Chat, UnaskedTurns Unasked, AskedChats Asked);

/// <summary>
/// Where a case is played (#502): its made-up Yard behind the app's real server of tools, on a loopback port of its own and with no pipe, which is the user's
/// CodeSwitchX's.
/// </summary>
internal sealed class CaseStage : IAsyncDisposable
{
    /// <summary>How long the server may take to end the calls that are still on: a brain that is gone makes none.</summary>
    internal static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time;
    private readonly int _onScreen;
    private readonly ScenarioYard _yard;
    private readonly ChatAsks _asks;
    private readonly FakeDayRecord _day = new();
    private readonly IDayReports _reports = Substitute.For<IDayReports>();
    private readonly IReadOnlyList<string> _reminded;
    private readonly RavenNotesFile _notes;
    private readonly ActLog _acts = new();
    private readonly EventApiService _server;

    /// <summary>Cancelled at the end: the chats that wait for an answer to their cards give up.</summary>
    private readonly CancellationTokenSource _over = new();

    private CaseStage(AppPaths paths, Scenario scenario, TimeProvider time)
    {
        _time = time;
        _onScreen = scenario.In;
        _reminded = scenario.Reminded;
        _yard = new ScenarioYard(scenario, time);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        _asks = new ChatAsks(bus, time) { Takes = _ => true };
        _asks.Closed += closed => _yard.Work(closed.Ask.SessionId); // answered, the chat goes on
        _notes = new RavenNotesFile(Path.Combine(paths.RavenDirectory, "notes.json"), time);
        var now = time.GetUtcNow();
        for (var i = 0; i < scenario.Days.Count; i++)
        {
            var line = scenario.Days[i];
            _day.Add(new DayLine(now.AddDays(-line.DaysAgo).AddMinutes(i - scenario.Days.Count), line.Kind, WorkspaceId: null, line.Window, SessionId: null, line.Text) { About = line.About, Asked = line.Asked });
        }

        var today = WorkDay.Of(now, TimeZoneInfo.Local);
        List<DayReport> reports = [.. scenario.Reports.Select(r => new DayReport(r.Span, r.Span == ReportSpan.Day ? today.AddDays(-r.DaysAgo) : WorkDay.WeekOf(today.AddDays(-r.DaysAgo)), r.Parts, 1, now))];
        _reports.All.Returns([.. reports.OrderBy(r => r.First)]);

        var asked = new AskedChats();
        _server = new EventApiService(paths, bus, new AccessTokenStore(paths), time, NullLoggerFactory.Instance,
            new EventApiOptions { EnableNamedPipe = false, LoopbackPort = 0 }, _yard, new ScenarioActions(_yard, scenario, _asks, _acts),
            asks: _asks, settings: new ScenarioSettings(_acts), asked: asked, insight: new ScenarioInsight(_yard, time), notes: _notes, day: _day, reports: _reports);
        Brain = new BrainSetup(paths, BrainRole.Raven, new BrainChat(new BrainSessionFile(Path.Combine(paths.RavenDirectory, "sessions.json"))), new UnaskedTurns(), asked);
    }

    public BrainSetup Brain { get; }

    /// <summary>What has reached the app so far.</summary>
    public IReadOnlyList<RecordedAct> Acts => _acts.All;

    /// <inheritdoc cref="ScenarioYard.Everyone"/>
    public IReadOnlyCollection<(string Id, string? SendName)> Chats => _yard.Everyone;

    /// <summary>The server runs, the notes are kept and the cards wait: the brain can be asked.</summary>
    public static async Task<CaseStage> SetAsync(AppPaths paths, Scenario scenario, TimeProvider time, CancellationToken ct)
    {
        paths.EnsureCreated();
        ChatMcpConfig.Reset(ClaudeCliBrain.McpDirectory(paths)); // the user's alone, as the app makes it: the brain's process keeps the token there
        var stage = new CaseStage(paths, scenario, time);
        try
        {
            var yard = stage._yard.Windows.Select(w => new NoteWorkspace(w.Id, w.RootPath)).ToList();
            foreach (var (window, text) in scenario.Notes)
            {
                stage._notes.Add(window is null ? null : yard[stage._yard.Windows.Single(w => w.Name == window).Number - 1], text, yard);
            }

            foreach (var card in stage._yard.Cards)
            {
                _ = stage._asks.HoldAsync(card, stage._over.Token);
            }

            await stage._server.StartAsync(ct);
            return stage;
        }
        catch
        {
            await stage.DisposeAsync();
            throw;
        }
    }

    /// <summary>What the brain is asked with for the turn, by the Yard as it is now.</summary>
    public string TextOf(MeasureTurn turn)
    {
        _notes.Refresh();
        _yard.Saying = turn is UserTurn { Words: var words } ? words : "";
        var known = new Known(_yard.Windows, _yard.Chats, _yard.Entries, _yard.Followed(), _asks.Open(), _notes, _time.GetUtcNow()) { Days = _day.Lines, Reports = _reports.All, Reminded = _reminded };
        return turn switch
        {
            UserTurn said => QuestionText.Of(known, _onScreen, said.Words, said.Card),
            ReportTurn report => QuestionText.Of(known, _onScreen, report),
            _ => throw new InvalidOperationException($"No way to ask with {turn}."),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _over.CancelAsync();
        using var limit = new CancellationTokenSource(StopLimit, _time);
        await _server.StopAsync(limit.Token);
        _asks.Dispose();
        _over.Dispose();
    }
}
