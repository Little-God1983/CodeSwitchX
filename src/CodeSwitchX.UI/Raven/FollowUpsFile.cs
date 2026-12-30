using System.IO;
using System.Text.Json;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Yard;
using Microsoft.Extensions.Logging;
using Path = System.IO.Path;

namespace CodeSwitchX.UI.Raven;

/// <summary>A follow-up as it is saved (#503): what a <see cref="Missions.Mission"/> needs to be followed again once the app is started again.</summary>
/// <remarks>
/// Not with which turn it was due: the ledger has that chat's last turn, and it is offered again.
/// </remarks>
/// <param name="AskedIn">Written by the versions that had a Raven chat for each window (#534), and not read any more. So is <paramref name="WrittenIn"/>.</param>
/// <param name="LetGo">As <see cref="Missions.Mission.LetGo"/>.</param>
/// <param name="Replaced">The one it took the place of, as <see cref="Missions.Mission.Replaced"/>.</param>
/// <param name="Answers">
/// What Raven had asked right before the user's lines (<see cref="UserLine.Answers"/>, #511): one for each of <paramref name="UserLines"/>, null for a line it had asked nothing before; null
/// when it had before none. Beside the lines and not in them, so a file of the version before is read as it is, and that version reads this one's: gone back to, it loses the questions alone.
/// </param>
/// <param name="Then">As <see cref="Missions.Mission.Then"/> (#535); null for none.</param>
internal sealed record FollowUpRecord(string? CallId, string SessionId, Guid WorkspaceId, string Title, string Workspace, Guid? AskedIn, Guid? WrittenIn,
    IReadOnlyList<string> UserLines, string? Sent, DateTimeOffset NotedAt, int Step, bool Aloud, bool OnlyWritten, bool WasWorking, ChatLedgerEntry? LetGo,
    FollowUpRecord? Replaced, IReadOnlyList<string?>? Answers = null, IReadOnlyList<string>? Then = null);

/// <summary>
/// What Raven follows for the user (<see cref="Missions"/>), in a small JSON file in Raven's folder, so it outlives a restart of the app (#503): one comes with every stable
/// build, and what the user had asked to hear of was gone without a word. Thread-safe; nothing here throws, as only a follow-up is lost with it.
/// </summary>
public sealed class FollowUpsFile(string file, ILogger<FollowUpsFile>? logger = null)
{
    /// <summary>What a follow-up took the place of is written inside it, and that one's again: as deep as nobody goes on telling a chat things while it is at one turn.</summary>
    private static readonly JsonSerializerOptions Nested = new() { MaxDepth = 512 };

    private readonly Lock _gate = new();

    /// <summary>What is still to be written, or could not be: the latest only, as each has all that is followed. Null for nothing. Under the lock.</summary>
    private IReadOnlyList<FollowUpRecord>? _next;

    /// <summary>The writer, until it finds nothing more to write. Under the lock.</summary>
    private Task _writing = Task.CompletedTask;

    /// <summary>It has not found that yet: what is saved now it still takes. Under the lock.</summary>
    private bool _isWriting;

    /// <summary>What was followed as the app was last closed; none when there is no file, or it cannot be read. Reads on the caller's thread, which must not be the UI thread.</summary>
    internal IReadOnlyList<FollowUpRecord> Load()
    {
        try
        {
            return File.Exists(file) ? [.. (JsonSerializer.Deserialize<List<FollowUpRecord?>>(File.ReadAllText(file), Nested) ?? []).OfType<FollowUpRecord>().Where(IsWhole)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            logger?.LogWarning(ex, "What Raven followed before could not be read from {File}: it follows none of it any more", file);
            return [];
        }
    }

    /// <summary>What it cannot be followed without is there: a file changed by hand may say anything.</summary>
    private static bool IsWhole(FollowUpRecord record) =>
        record is { SessionId.Length: > 0, Title: not null, Workspace: not null, UserLines.Count: > 0 } && record.UserLines.All(l => l is not null)
            && (record.Replaced is not { } replaced || IsWhole(replaced));

    /// <summary>
    /// What is followed now takes the place of what the file has. It is only handed over here, for the UI thread to go on: one background writer writes it, and of several
    /// saved meanwhile only the last.
    /// </summary>
    internal void Save(IReadOnlyList<FollowUpRecord> records)
    {
        lock (_gate)
        {
            _next = records;
            Begin();
        }
    }

    /// <summary>
    /// Completes once all that was saved before is written, or has failed to be: the app waits for it as it closes. What failed before is tried once more: left at that, the next
    /// start followed what had been reported long since. Never faults.
    /// </summary>
    public Task FlushAsync()
    {
        lock (_gate)
        {
            Begin();
            return _writing;
        }
    }

    /// <summary>The writer begins, where there is something to write and it is not at it. Under the lock.</summary>
    private void Begin()
    {
        if (_next is not null && !_isWriting)
        {
            _isWriting = true;
            _writing = Task.Run(WriteAll);
        }
    }

    private void WriteAll()
    {
        while (true)
        {
            IReadOnlyList<FollowUpRecord> records;
            lock (_gate)
            {
                if (_next is not { } next)
                {
                    _isWriting = false;
                    return;
                }

                (records, _next) = (next, null);
            }

            if (Write(records))
            {
                continue;
            }

            lock (_gate)
            {
                if (_next is null) // what was saved since has all of this, and is tried now
                {
                    (_next, _isWriting) = (records, false);
                    return;
                }
            }
        }
    }

    /// <returns>Whether it is in the file.</returns>
    private bool Write(IReadOnlyList<FollowUpRecord> records)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Replace(file, JsonSerializer.Serialize(records, Nested), ".tmp");
            return true;
        }
        catch (Exception ex)
        {
            // Followed all the same until the app closes, and tried again as it changes and as the app closes.
            logger?.LogWarning(ex, "What Raven follows could not be saved to {File}: until it can be, a restart of the app loses it", file);
            return false;
        }
    }
}
