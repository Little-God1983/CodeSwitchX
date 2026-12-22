using System.Text.Encodings.Web;
using System.Text.Json;
using CodeSwitchX.Core.Paths;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.Core.Yard;

/// <summary>Something the user told Raven to remember (#490): their standing word, about one workspace or about everything.</summary>
/// <param name="Id">Eight characters; how a note is named to forget it.</param>
/// <param name="WorkspaceId">The workspace it is about; null for all.</param>
/// <param name="Text">On one line and without a square bracket: the notes go to a brain in a bracketed block, which none of them may close.</param>
/// <param name="At">When the user said it, the last time they did.</param>
/// <param name="Root">The root folder of that workspace, which outlives its id (<see cref="IsOf"/>); null for all, and in a note kept before notes had it.</param>
public sealed record RavenNote(string Id, Guid? WorkspaceId, string Text, DateTimeOffset At, string? Root = null)
{
    /// <summary>
    /// The note is about the workspace: it has its id, or, while no workspace on the Yard has the note's id, its root folder. One is renamed by removing
    /// it and adding its folder again, and has a new id then.
    /// </summary>
    /// <param name="yard">The workspaces on the Yard now.</param>
    public bool IsOf(NoteWorkspace workspace, IReadOnlyCollection<NoteWorkspace> yard) => WorkspaceId is { } id
        && (workspace.Id == id || (yard.All(w => w.Id != id) && FolderKey(Root) is { } folder && folder == FolderKey(workspace.Root)));

    /// <summary>What a folder is compared by: neither case nor a separator at its end counts. Null for what is no path, as an edit by hand can leave it.</summary>
    private static string? FolderKey(string? folder)
    {
        try
        {
            return string.IsNullOrWhiteSpace(folder) ? null : PathNormalizer.Normalize(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return null;
        }
    }
}

/// <summary>A workspace on the Yard, by what tells whose note one is (<see cref="RavenNote.IsOf"/>).</summary>
/// <param name="Root">Its root folder; null where that is not known.</param>
public sealed record NoteWorkspace(Guid Id, string? Root);

/// <summary>A change to the notes (#490). It holds from now on, saved or not.</summary>
/// <param name="Note">The note kept, or the one forgotten.</param>
/// <param name="Saved">False when it could not be saved: it ends with the app then, unless a later change can be, which saves it too.</param>
public sealed record RavenNoteChange(RavenNote Note, bool Saved);

/// <summary>
/// The notes Raven keeps on the user's word (#490): they outlive its conversations, which end after 20 quiet minutes, and the app. Thread-safe.
/// <see cref="All"/> and <see cref="For"/> are what is in memory, for the panel to read on the UI thread: they never throw, and wait for no file and
/// no save. The others read or write the file on the caller's thread, which must not be the UI thread.
/// </summary>
public interface IRavenNotes
{
    /// <summary>Every note, oldest first, also those of a workspace that left the Yard; as last read (<see cref="Refresh"/>), so none before that.</summary>
    IReadOnlyList<RavenNote> All { get; }

    /// <summary>The notes for all workspaces and this one's own, oldest first; with null only those for all.</summary>
    /// <param name="yard">The workspaces on the Yard now, by which a note's own is told (<see cref="RavenNote.IsOf"/>).</param>
    IReadOnlyList<RavenNote> For(NoteWorkspace? workspace, IReadOnlyCollection<NoteWorkspace> yard);

    /// <summary>
    /// Has the notes as their file has them: read at the first call, and again once the file was changed since, as by hand. Returns why it cannot be
    /// read, in a sentence to tell the user; null when all is well. Until it can, <see cref="All"/> stays as it was last read.
    /// </summary>
    string? Refresh();

    /// <summary>
    /// Keeps the text as a note about the workspace, or about everything with null. A text the same workspace has a note of already, whatever its case and
    /// with a full stop at its end or without, adds none and gives that one, which is the newest then: of two that contradict each other the later
    /// holds, and this is the user's latest word.
    /// </summary>
    /// <param name="yard">
    /// The workspaces on the Yard now: every note is saved with the id and the root folder its workspace has there, also one that was added again.
    /// </param>
    /// <exception cref="YardActionException">
    /// It is empty, 60 notes are kept already, or those kept before cannot be read just now; the message says which.
    /// </exception>
    RavenNoteChange Add(NoteWorkspace? workspace, string text, IReadOnlyCollection<NoteWorkspace> yard);

    /// <summary>Forgets the note with the id; null when there is none.</summary>
    /// <param name="yard">As <see cref="Add"/> takes it.</param>
    /// <exception cref="YardActionException">The notes cannot be read just now.</exception>
    RavenNoteChange? Remove(string id, IReadOnlyCollection<NoteWorkspace> yard);
}

/// <summary>
/// The notes in a small JSON file in Raven's folder, which the user may read and edit: read again once it was changed, and written at every change.
/// While it is there and cannot be read, the notes stay as last read, and none is kept or forgotten: written over, those in it would be gone, and the
/// user has no other copy.
/// </summary>
public sealed class RavenNotesFile(string file, TimeProvider time, ILogger<RavenNotesFile>? logger = null) : IRavenNotes
{
    /// <summary>The most notes kept: they go along with every question, and this and <see cref="LongestNote"/> bound what that costs.</summary>
    public const int MostNotes = 60;

    /// <summary>The most characters of a note.</summary>
    public const int LongestNote = 300;

    /// <summary>As a person reads and writes it too: a line for each value, umlauts and quotes as they were said, the names in any case.</summary>
    private static readonly JsonSerializerOptions ByHand = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNameCaseInsensitive = true,
    };

    /// <summary>Held while the file is read or written; a write can take about a second while another program holds the file (<see cref="AtomicFile"/>).</summary>
    private readonly Lock _gate = new();

    /// <summary>The notes; null until the file was read. Every change makes a new list, so whoever reads them needs no lock.</summary>
    private volatile IReadOnlyList<RavenNote>? _notes;

    /// <summary>The notes the file has, as last read or saved; where <see cref="_notes"/> differs, the change could not be saved. Under the lock.</summary>
    private IReadOnlyList<RavenNote> _inFile = [];

    /// <summary>How the file was (<see cref="Look"/>) when it was last read, found damaged or saved; null to read it in any case. Under the lock.</summary>
    private (DateTime WrittenAt, long Length)? _seen;

    /// <summary>As it was then, no notes can be read from it. Under the lock.</summary>
    private bool _damaged;

    public IReadOnlyList<RavenNote> All => _notes ?? [];

    public IReadOnlyList<RavenNote> For(NoteWorkspace? workspace, IReadOnlyCollection<NoteWorkspace> yard) =>
        [.. All.Where(n => n.WorkspaceId is null || (workspace is not null && n.IsOf(workspace, yard)))];

    public string? Refresh()
    {
        lock (_gate)
        {
            return ReadIfChanged() ? null : Unreadable;
        }
    }

    public RavenNoteChange Add(NoteWorkspace? workspace, string text, IReadOnlyCollection<NoteWorkspace> yard)
    {
        var said = Plain(text);
        if (said.Length == 0)
        {
            throw new YardActionException("The note is empty, so nothing was kept.");
        }

        lock (_gate)
        {
            var notes = Current();
            var same = notes.FirstOrDefault(n => (workspace is null ? n.WorkspaceId is null : n.IsOf(workspace, yard))
                && Compared(n.Text).Equals(Compared(said), StringComparison.OrdinalIgnoreCase));
            if (same is null && notes.Count >= MostNotes)
            {
                throw new YardActionException($"{MostNotes} notes are kept already, and no more go along with a question, so nothing was kept. Ask the user "
                    + "which one to forget for it.");
            }

            var note = same is null ? new RavenNote(NewId(), workspace?.Id, said, time.GetUtcNow(), workspace?.Root) : same with { At = time.GetUtcNow() };
            return new RavenNoteChange(note, Save([.. notes.Where(n => n != same), note], yard));
        }
    }

    public RavenNoteChange? Remove(string id, IReadOnlyCollection<NoteWorkspace> yard)
    {
        lock (_gate)
        {
            var notes = Current();
            return notes.FirstOrDefault(n => n.Id == id) is { } note ? new RavenNoteChange(note, Save([.. notes.Where(n => n != note)], yard)) : null;
        }
    }

    /// <summary>What <see cref="Refresh"/> says, and a change is refused with: true of keeping a note, of forgetting one and of listing them.</summary>
    private string Unreadable => $"The user's notes cannot be read just now ({file}): another program holds the file, or an edit by hand left it damaged. "
        + "Nothing was kept or forgotten.";

    /// <summary>The notes a change is made to, as the file has them now, so that none in it is written over with what it was before. Under the lock.</summary>
    private IReadOnlyList<RavenNote> Current() => ReadIfChanged() && _notes is { } notes ? notes : throw new YardActionException(Unreadable);

    /// <summary>
    /// Reads the file when it is not the one last read or saved; false while it is there and cannot be read, and the notes stay as they were. One another
    /// program holds is tried again at the next use, and one that is damaged once it was changed: as often as it is read, the log says that it failed.
    /// Under the lock.
    /// </summary>
    private bool ReadIfChanged()
    {
        var now = Look(); // before it is read: if it changes in between, it is read once more
        if (now is not null && now == _seen)
        {
            return !_damaged;
        }

        try
        {
            IReadOnlyList<RavenNote> read = now is { Length: < 0 } ? [] : Parsed(File.ReadAllText(file));
            _notes = WithUnsaved(read);
            _inFile = read;
            _damaged = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger?.LogWarning(ex, "Raven's notes could not be read from {File}; until they can be, questions go with those last read, and none is kept or forgotten", file);
            if (ex is not JsonException)
            {
                return false;
            }

            _damaged = true;
        }

        _seen = now;
        return !_damaged;
    }

    /// <summary>
    /// When the file was last written, and how long it is, which tells one edited within the clock's tick; a length of -1 when there is none, and null
    /// when that cannot be told. Exists alone says false then too: the notes would be taken for gone, and the next one written over them.
    /// </summary>
    private (DateTime WrittenAt, long Length)? Look()
    {
        try
        {
            var info = new FileInfo(file);
            var writtenAt = info.LastWriteTimeUtc; // throws when the file system gives no answer; a file that is not there has a time too
            return info.Exists ? (writtenAt, info.Length) : (default, -1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The notes in the file, which a person may have edited. An entry without a text is no note and left out. One without an id of its own, written by
    /// hand or copied from another, gets a new one: by its id it is named to forget it.
    /// </summary>
    private static List<RavenNote> Parsed(string json)
    {
        List<RavenNote> notes = [];
        foreach (var entry in JsonSerializer.Deserialize<List<RavenNote?>>(json, ByHand) ?? [])
        {
            if (!string.IsNullOrWhiteSpace(entry?.Text))
            {
                var named = !string.IsNullOrWhiteSpace(entry.Id) && notes.All(n => !n.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));
                notes.Add(named ? entry : entry with { Id = NewId() });
            }
        }

        return notes;
    }

    /// <summary>
    /// The notes just read, with the changes that could not be saved made to them too: those hold until the app closes, whoever wrote the file since.
    /// Under the lock.
    /// </summary>
    private IReadOnlyList<RavenNote> WithUnsaved(IReadOnlyList<RavenNote> read)
    {
        if (_notes is not { } notes || ReferenceEquals(notes, _inFile))
        {
            return read;
        }

        var forgotten = _inFile.ExceptBy(notes.Select(n => n.Id), n => n.Id);
        var kept = notes.ExceptBy(_inFile.Select(n => n.Id), n => n.Id);
        return [.. read.ExceptBy(forgotten.Select(n => n.Id), n => n.Id), .. kept];
    }

    /// <summary>
    /// The notes are these from now on, each bound to its workspace (<see cref="Bound"/>), and saved; false while the file cannot be written. They are
    /// kept in memory then, and the next change saves them with its own. Under the lock.
    /// </summary>
    private bool Save(IReadOnlyList<RavenNote> kept, IReadOnlyCollection<NoteWorkspace> yard)
    {
        IReadOnlyList<RavenNote> notes = [.. kept.Select(n => Bound(n, yard))];
        _notes = notes; // before the save, which can take a moment: a question asked meanwhile goes with them
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Replace(file, JsonSerializer.Serialize(notes, ByHand), ".tmp");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(ex, "Raven's notes could not be saved to {File}; the change holds until the app closes, unless a later one can be saved", file);
            return false;
        }

        (_inFile, _seen) = (notes, Look());
        return true;
    }

    /// <summary>
    /// The note with the id and the root folder its workspace has on the Yard now. One whose workspace is not there stays as it is, and so does one that
    /// two workspaces in the same folder might have had: nothing tells which it was, and it is a note of both.
    /// </summary>
    private static RavenNote Bound(RavenNote note, IReadOnlyCollection<NoteWorkspace> yard) =>
        yard.Where(w => note.IsOf(w, yard)).ToList() is [var its] ? note with { WorkspaceId = its.Id, Root = its.Root ?? note.Root } : note;

    private static string NewId() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// What tells whether two texts are one note: a full stop at the end does not count, as it does not when a note is named to forget it. Told with one
    /// and without, a wish was two notes, and the same words fitted both (review of #490).
    /// </summary>
    private static string Compared(string text) => text.TrimEnd('.');

    /// <summary>The text as a note has it: on one line, square brackets as round ones, and too long, cut at a word with "…" after it.</summary>
    private static string Plain(string? text)
    {
        var line = TextCut.OneLine(text).Replace('[', '(').Replace(']', ')');
        if (line.Length <= LongestNote)
        {
            return line;
        }

        var space = line.LastIndexOf(' ', LongestNote - 1); // the one right after what fits before the "…" too: that ends with a whole word then
        return space > 0 ? line[..space] + "…" : TextCut.Cut(line, LongestNote);
    }
}
