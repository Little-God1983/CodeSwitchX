using CodeSwitchX.Core.GitHub;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// What runs for a repository's line right now (#441): a pull or a merge of its checkout, a read of its repository on GitHub. An object the
/// line refers to, not a part of the line: a changed line has its tile build every line anew, which closes the tooltip that is open and
/// drops the keyboard off the line.
/// </summary>
public sealed partial class GitLineBusy : ObservableObject
{
    /// <summary>The job of the checkout that runs, as the panel's button says it: "Pulling main…", "Merging #405…"; null when none does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _jobText;

    /// <summary>GitHub is being read for the repository: its pills may change in a moment.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isReadingGitHub;

    /// <summary>In words, for a screen reader; empty while nothing runs, as WPF takes no null there.</summary>
    public string StatusText => JobText ?? (IsReadingGitHub ? "Reading GitHub…" : string.Empty);
}

/// <summary>
/// Keeps the <see cref="GitLineBusy"/> of every line the Yard shows (#441), one per folder however many tiles show it, up to date with the
/// Yard's jobs and its reads of GitHub. On the UI thread in the app; under a lock, as a build's read makes a line off it.
/// </summary>
internal sealed class YardBusyLines
{
    private readonly Lock _gate = new();
    private readonly YardGitJobs _jobs;
    private readonly GitHubActivity? _gitHub;
    private readonly Dictionary<string, Entry> _byFolder = new(StringComparer.Ordinal);
    private readonly List<Read> _reads = [];

    public YardBusyLines(YardGitJobs jobs, GitHubActivity? gitHub)
    {
        _jobs = jobs;
        _gitHub = gitHub;
    }

    /// <summary>A line's folder: what its checkout's jobs run under and the repository it was last shown with.</summary>
    private sealed class Entry
    {
        public GitLineBusy Busy { get; } = new();

        public string JobKey { get; set; } = string.Empty;

        public GitHubRepo? Repo { get; set; }
    }

    /// <summary>A read of GitHub that has not ended: the folders it was asked for, and the repositories those belong to as far as is known.</summary>
    internal sealed class Read(IReadOnlySet<string> folders, IReadOnlySet<GitHubRepo> repos)
    {
        public bool Covers(string folder, GitHubRepo? repo) => folders.Contains(folder) || (repo is not null && repos.Contains(repo));
    }

    /// <summary>What runs for the line in the folder <paramref name="path"/>: the same object each time, so a line read again stays equal to the one shown.</summary>
    /// <param name="gitDir">The checkout's git directory; null when git could not tell.</param>
    public GitLineBusy Of(string path, string? gitDir, GitHubRepo? repo)
    {
        lock (_gate)
        {
            var folder = YardGitJobs.Key(path);
            if (!_byFolder.TryGetValue(folder, out var entry))
            {
                _byFolder[folder] = entry = new Entry();
            }

            entry.JobKey = PanelCheckout.KeyOf(path, gitDir);
            entry.Repo = repo;
            Update(folder, entry);
            return entry.Busy;
        }
    }

    /// <summary>A job of the checkout known by <paramref name="key"/> started or ended.</summary>
    public void JobChanged(string key)
    {
        lock (_gate)
        {
            foreach (var (folder, entry) in _byFolder.Where(p => p.Value.JobKey == key))
            {
                Update(folder, entry);
            }
        }
    }

    /// <summary>
    /// A read of GitHub for <paramref name="folders"/> is asked for; <see cref="Ended"/> once its result is in. A folder known to be in no
    /// repository on GitHub takes no part: there is nothing to read for it. One no read has looked at yet does.
    /// </summary>
    public Read Started(IEnumerable<string> folders)
    {
        var read = folders.Where(f => _gitHub is not null && (_gitHub.ForFolder(f) is not null || !_gitHub.Knows(f))).ToList();
        var started = new Read(read.Select(YardGitJobs.Key).ToHashSet(StringComparer.Ordinal), read.Select(f => _gitHub!.ForFolder(f)?.Repo).OfType<GitHubRepo>().ToHashSet());
        lock (_gate)
        {
            _reads.Add(started);
            UpdateAll();
        }

        return started;
    }

    public void Ended(Read read)
    {
        lock (_gate)
        {
            _reads.Remove(read);
            UpdateAll();
        }
    }

    private void UpdateAll()
    {
        foreach (var (folder, entry) in _byFolder)
        {
            Update(folder, entry);
        }
    }

    private void Update(string folder, Entry entry)
    {
        entry.Busy.JobText = _jobs.RunningText(entry.JobKey);
        entry.Busy.IsReadingGitHub = _reads.Any(r => r.Covers(folder, entry.Repo));
    }
}
