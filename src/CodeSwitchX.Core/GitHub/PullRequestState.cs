namespace CodeSwitchX.Core.GitHub;

/// <summary>What came of one of a pull request's checks (#488).</summary>
public enum CheckOutcome
{
    Passed,
    Failing,

    /// <summary>Not done yet: it waits, or it runs.</summary>
    Running,

    /// <summary>Its workflow left it out, or it ended neither way: it says nothing about the pull request.</summary>
    Skipped,
}

/// <param name="Name">The check's name, or a commit status's context.</param>
public sealed record PullRequestCheck(string Name, CheckOutcome Outcome);

/// <summary>One pull request as GitHub has it (#488): whether it is green, and what may hold a merge back. Read when asked for; the app keeps none.</summary>
/// <param name="State">"open", "merged" or "closed".</param>
/// <param name="Mergeable">"mergeable": no conflict with <paramref name="BaseBranch"/>, and no more than that; "conflicting"; or null when GitHub has not worked it out.</param>
/// <param name="Review">"approved", "changes requested", "review required" or null for none asked.</param>
/// <param name="Checks">The checks of its newest commit, each by its last run; empty when it has none. Every run GitHub lists where <c>gh</c> could not tell the last ones.</param>
/// <param name="Branch">The branch it brings in; null when it was not read, as <paramref name="BaseBranch"/> and <paramref name="UpdatedAt"/>.</param>
/// <param name="BaseBranch">The branch it merges into.</param>
public sealed record PullRequestState(int Number, string Title, string State, bool IsDraft, string? Mergeable, string? Review,
    IReadOnlyList<PullRequestCheck> Checks, string? Branch, string? BaseBranch, DateTimeOffset? UpdatedAt);
