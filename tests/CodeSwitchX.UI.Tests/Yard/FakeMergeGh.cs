using CodeSwitchX.Core.GitHub;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>
/// gh as <see cref="GitHubMerger"/> sees it (#408): every merge answers <see cref="Answer"/>, merged by default, and every draft marked
/// ready (#528) <see cref="ReadyAnswer"/>, done by default. The read of a draft's head before it answers <see cref="ViewAnswer"/>.
/// </summary>
internal sealed class FakeMergeGh : IGhCli
{
    public GhAnswer Answer { get; set; } = new(string.Empty);

    /// <summary>What <c>gh pr ready</c> answers.</summary>
    public GhAnswer ReadyAnswer { get; set; } = new(string.Empty);

    /// <summary>What <c>gh pr view</c> answers: a read that failed by default, which stops nothing.</summary>
    public GhAnswer ViewAnswer { get; set; } = new(null);

    /// <summary>Set to make every run throw instead of answering.</summary>
    public Exception? Throws { get; set; }

    /// <summary>The login and arguments of each run: a merge's, a mark's, a head's read.</summary>
    public List<(string Login, IReadOnlyList<string> Arguments)> Runs { get; } = [];

    public Task<GhAccounts> AccountsAsync(CancellationToken ct) => Task.FromResult(GhAccounts.Of(["me"]));

    public Task<GhAnswer> ListAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        lock (Runs)
        {
            Runs.Add((login, arguments));
        }

        return Throws is not null ? Task.FromException<GhAnswer>(Throws) : Task.FromResult(arguments switch
        {
            ["pr", "ready", ..] => ReadyAnswer,
            ["pr", "view", ..] => ViewAnswer,
            _ => Answer,
        });
    }

    public Task<GhAnswer> AnswerAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct) => ListAsAsync(login, arguments, ct);
}
