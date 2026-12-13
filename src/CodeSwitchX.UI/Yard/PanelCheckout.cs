using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// The checkout of the repository line the GitHub panel was opened from (#407): where the panel's Pull acts, never a worktree.
/// </summary>
/// <param name="Path">The line's folder.</param>
/// <param name="Branch">The line's branch when the panel opened (the Yard keeps the panel's up to date); null when git could not tell.</param>
/// <param name="ChatIsWorking">Whether a chat is working, or waiting mid-turn, on any tile that shows the checkout, read at the press. By tile, not by chat folder: it errs on the careful side.</param>
/// <param name="Jobs">The Yard's jobs, which outlive the panel.</param>
/// <param name="GitDir">The checkout's git directory; null when git could not tell, and the folder stands in for it.</param>
/// <param name="ChangedFiles">Changed files git tracks when the panel opened (#429; the Yard keeps the panel's up to date); null when git could not tell.</param>
/// <param name="ReadGit">Reads the checkout's git now, not at the next round (#429); the Yard brings the panel up to date with what it finds. Null where nobody can.</param>
/// <param name="Files">The changed files when the panel opened, for its Changes tab (#444; the Yard keeps them up to date); null when git could not tell.</param>
/// <param name="Head">The commit the checkout was at when the panel opened, for its Graph tab (#441; the Yard keeps the panel's up to date); null when git could not tell.</param>
/// <param name="History">Reads the checkout's newest commits for the Graph tab (#441): null when git gave no answer. Null itself where nobody can, and the panel has no such tab.</param>
public sealed record PanelCheckout(string Path, string? Branch, Func<bool> ChatIsWorking, YardGitJobs Jobs, string? GitDir = null, int? ChangedFiles = null, Action? ReadGit = null,
    ChangedFileList? Files = null, string? Head = null, Func<CancellationToken, Task<IReadOnlyList<GraphCommit>?>>? History = null)
{
    /// <summary>
    /// What the Yard's jobs know the checkout by (#412): its repository's git directory, so two lines of one checkout share one job, and so
    /// do a linked worktree and the main one, whose refs a pull writes alike. Worked out on each read: a copy made with <c>with</c> keeps no stale one.
    /// </summary>
    public string Key => KeyOf(Path, GitDir);

    /// <summary>The <see cref="Key"/> of the checkout in the folder <paramref name="path"/>, for a line that has no panel (#441).</summary>
    public static string KeyOf(string path, string? gitDir) => YardGitJobs.Key(YardGitJobs.CommonGitDir(gitDir) ?? path);

    /// <summary>The working tree, by its own git directory: shared by a line on a subfolder, not by a linked worktree. An outcome goes to a panel of it.</summary>
    public string Tree => YardGitJobs.Key(GitDir ?? Path);
}
