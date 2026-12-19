using CodeSwitchX.Core.ComfyRegistry;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.Core.Tests.ComfyRegistry;

public class ComfyRegistryActivityTests
{
    private readonly List<string> _reads = [];
    private Func<string, ComfyRegistryStatus?> _answer = _ => Status("1.0.0");
    private readonly ComfyRegistryActivity _activity;
    private int _changes;

    public ComfyRegistryActivityTests()
    {
        _activity = new ComfyRegistryActivity((name, _) =>
        {
            lock (_reads)
            {
                _reads.Add(name);
            }

            return Task.FromResult(_answer(name));
        }, NullLogger<ComfyRegistryActivity>.Instance);
        _activity.Changed += (_, _) => _changes++;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ComfyRegistryStatus Status(string version) => new([new ComfyPackVersion(version, ComfyReview.Accepted, "accepted")]);

    [Fact]
    public async Task A_round_reads_each_pack_once_and_says_so_once()
    {
        await _activity.RefreshAsync(["acme-pack", "Acme-Pack", "other"], Ct);

        _reads.Count.ShouldBe(2);
        _changes.ShouldBe(1);
        _activity.For("acme-pack").ShouldNotBeNull().Newest!.Version.ShouldBe("1.0.0");
    }

    [Fact]
    public async Task An_unchanged_result_keeps_its_instance_and_says_nothing()
    {
        await _activity.RefreshAsync(["acme-pack"], Ct);
        var first = _activity.For("acme-pack");

        await _activity.RefreshAsync(["acme-pack"], Ct);

        _activity.For("acme-pack").ShouldBeSameAs(first);
        _changes.ShouldBe(1);
        _answer = _ => Status("1.1.0");
        await _activity.RefreshAsync(["acme-pack"], Ct);
        _changes.ShouldBe(2);
    }

    [Fact]
    public async Task A_failed_read_keeps_the_last_result_and_the_other_packs()
    {
        await _activity.RefreshAsync(["acme-pack"], Ct);
        var first = _activity.For("acme-pack");
        Func<ComfyRegistryStatus?>[] failures =
        [
            () => throw new HttpRequestException("offline"),
            () => throw new TaskCanceledException("the client's timeout"),
            () => null,
        ];

        foreach (var fail in failures)
        {
            _answer = name => name == "acme-pack" ? fail() : Status("2.0.0");
            await _activity.RefreshAsync(["acme-pack", "other"], Ct);
        }

        _activity.For("acme-pack").ShouldBeSameAs(first);
        _activity.For("other").ShouldNotBeNull();
    }

    [Fact]
    public async Task A_cancelled_round_ends_and_the_next_one_runs()
    {
        using var stop = new CancellationTokenSource();
        _answer = _ =>
        {
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
            return null;
        };
        await Should.ThrowAsync<OperationCanceledException>(() => _activity.RefreshAsync(["acme-pack"], stop.Token));

        _answer = _ => Status("1.0.0");
        await _activity.RefreshAsync(["acme-pack"], Ct);

        _activity.For("acme-pack").ShouldNotBeNull();
    }

    [Fact]
    public async Task A_pack_is_unasked_once_until_it_is_let_go()
    {
        _activity.TakeUnasked(["acme-pack", "ACME-pack", "other"]).ShouldBe(["acme-pack", "other"]);
        _activity.TakeUnasked(["acme-pack"]).ShouldBeEmpty();
        await _activity.RefreshAsync(["acme-pack", "other"], Ct);

        _activity.Retain(["Other"]);

        _activity.For("acme-pack").ShouldBeNull();
        _activity.For("other").ShouldNotBeNull();
        _activity.TakeUnasked(["acme-pack", "other"]).ShouldBe(["acme-pack"]);
    }
}
