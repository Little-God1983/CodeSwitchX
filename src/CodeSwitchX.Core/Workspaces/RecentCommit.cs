namespace CodeSwitchX.Core.Workspaces;

/// <summary>One of a branch's latest commits (#488), as Raven tells it; the graph's commits carry their parents and labels too (<see cref="GraphCommit"/>).</summary>
/// <param name="Hash">The short hash.</param>
/// <param name="At">When it was written, by its author's clock.</param>
/// <param name="Subject">The first line of its message; empty for a commit without one.</param>
public sealed record RecentCommit(string Hash, string Author, DateTimeOffset At, string Subject);
