using System.Text.Encodings.Web;
using System.Text.Json;

namespace CodeSwitchX.Core.Yard;

/// <summary>Something the user told Raven to remember (#490): their standing word, about one workspace or about everything.</summary>
/// <param name="Id">Eight characters; how a note is named to forget it.</param>
/// <param name="WorkspaceId">The workspace it is about; null for all.</param>
/// <param name="Text">On one line and without a square bracket: the notes go to a brain in a bracketed block, which none of them may close.</param>
/// <param name="At">When it was kept.</param>
public sealed record RavenNote(string Id, Guid? WorkspaceId, string Text, DateTimeOffset At);

/// <summary>
/// The notes Raven keeps on the user's word (#490): they outlive its conversations, which end after 20 quiet minutes, and the app. Thread-safe.
/// Reading them never throws and waits for no save, so the panel may do it on the UI thread.
/// </summary>
public interface IRavenNotes
{
    /// <summary>Every note, oldest first, also those of a workspace that left the Yard.</summary>
    IReadOnlyList<RavenNote> All { get; }

    /// <summary>The notes for all workspaces and this one's own, oldest first; with null only those for all.</summary>
    IReadOnlyList<RavenNote> For(Guid? workspaceId);

    /// <summary>
    /// Keeps the text as a note and returns it. A text the same workspace has a note of already, whatever its case, adds none and returns that one.
    /// Saves on the caller's thread, which must not be the UI thread.
    /// </summary>
    /// <exception cref="YardActionException">
    /// It is empty, 60 notes are kept already, or those kept before cannot be read just now; the message says which.
    /// </exception>
    RavenNote Add(Guid? workspaceId, string text);

    /// <summary>Forgets the note with the id, and saves as <see cref="Add"/> does; false when there is none.</summary>
    bool Remove(string id);
}

/// <summary>
/// The notes in a small JSON file in Raven's folder, read at the first use and written at every change. A file that is there and cannot be read
/// gives no notes, and none is kept until it can: written over, the notes in it would be gone, and the user has no other copy.
/// </summary>
public sealed class RavenNotesFile(string file, TimeProvider time) : IRavenNotes
{
    /// <summary>The most notes kept: they go along with every question, and this and <see cref="LongestNote"/> bound what that costs.</summary>
    public const int MostNotes = 60;

    /// <summary>The most characters of a note.</summary>
    public const int LongestNote = 300;

    /// <summary>As a person reads it too: a line for each value, umlauts and quotes as they were said.</summary>
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Held while the file is read or written; a write can take about a second while another program holds the file (<see cref="AtomicFile"/>).</summary>
    private readonly Lock _gate = new();

    /// <summary>The notes; null until the file was read. Every change makes a new list, so whoever reads them needs no lock.</summary>
    private volatile IReadOnlyList<RavenNote>? _notes;

    public IReadOnlyList<RavenNote> All
    {
        get
        {
            if (_notes is { } notes)
            {
                return notes;
            }

            lock (_gate)
            {
                return Loaded() ?? [];
            }
        }
    }

    public IReadOnlyList<RavenNote> For(Guid? workspaceId) => [.. All.Where(n => n.WorkspaceId is null || n.WorkspaceId == workspaceId)];

    public RavenNote Add(Guid? workspaceId, string text)
    {
        var said = Plain(text);
        if (said.Length == 0)
        {
            throw new YardActionException("The note is empty, so nothing was kept.");
        }

        lock (_gate)
        {
            var notes = Loaded() ?? throw new YardActionException($"Nothing was kept: the notes kept before cannot be read ({file}). Another program "
                + "holds the file just now, or an edit by hand left it damaged.");
            if (notes.FirstOrDefault(n => n.WorkspaceId == workspaceId && n.Text.Equals(said, StringComparison.OrdinalIgnoreCase)) is { } same)
            {
                return same;
            }

            if (notes.Count >= MostNotes)
            {
                throw new YardActionException($"{MostNotes} notes are kept already, and no more go along with a question, so nothing was kept. Ask the user "
                    + "which one to forget for it.");
            }

            var note = new RavenNote(Guid.NewGuid().ToString("N")[..8], workspaceId, said, time.GetUtcNow());
            Keep([.. notes, note]);
            return note;
        }
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            if (Loaded() is not { } notes || notes.All(n => n.Id != id))
            {
                return false;
            }

            Keep([.. notes.Where(n => n.Id != id)]);
            return true;
        }
    }

    /// <summary>
    /// The notes, from the file at the first use; null while it is there and cannot be read (held by another program, damaged by an edit): the next
    /// use reads it again. An entry in it that is no note is left out. Under the lock.
    /// </summary>
    private IReadOnlyList<RavenNote>? Loaded()
    {
        if (_notes is null)
        {
            try
            {
                var kept = File.Exists(file) ? JsonSerializer.Deserialize<List<RavenNote?>>(File.ReadAllText(file)) : null;
                _notes = [.. (kept ?? []).OfType<RavenNote>().Where(n => n is { Id: not null, Text: not null })];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Said by Add, which the user hears; a question goes without the notes this time.
            }
        }

        return _notes;
    }

    /// <summary>
    /// The notes are these from now on, and saved. While the file cannot be written they are kept in memory, and the next change saves them with its
    /// own. Under the lock.
    /// </summary>
    private void Keep(IReadOnlyList<RavenNote> notes)
    {
        _notes = notes; // before the save, which can take a moment: a question asked meanwhile goes with them
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Replace(file, JsonSerializer.Serialize(notes, Readable), ".tmp");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a restart before the next change that can be saved loses it.
        }
    }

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
