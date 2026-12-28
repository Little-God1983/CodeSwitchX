using System.Text;
using CodeSwitchX.Core.Transcripts;

namespace CodeSwitchX.Chats;

/// <param name="Items">In the order of the conversation; one whose id was given before takes its place.</param>
/// <param name="HasOlder">There is more before what was read.</param>
/// <param name="Reset">The file was cut or written anew: the items are its newest page, and those given before are gone.</param>
public sealed record ConversationPage(IReadOnlyList<ChatItem> Items, bool HasOlder, bool Reset = false);

/// <summary>
/// A chat's transcript, read from its end (#516): the newest page first, older ones on demand, and what is written on. A transcript reaches
/// hundreds of MB, so it is never read whole. Reads the disk where it is called, and is not thread-safe: one call at a time, off the UI thread.
/// </summary>
/// <param name="find">Where the file is; null while there is none. Asked until it is known.</param>
public sealed class ConversationFile(Func<string?> find, int pageBytes = 4 * 1024 * 1024)
{
    /// <summary>The fewest items a page has, unless the file has no more or <see cref="MostBytes"/> were read for it.</summary>
    internal const int FewestItems = 30;

    /// <summary>The most read for one page: past it, a page is given as it is. A line longer than this is left out.</summary>
    internal const int MostBytes = 64 * 1024 * 1024;

    /// <summary>How much before <see cref="_next"/> is compared to tell that the file is still the one that was read.</summary>
    private const int MarkBytes = 256;

    private string? _path;

    private ConversationReader _reader = new();

    /// <summary>What was read is from <see cref="_first"/> up to <see cref="_next"/>, both at the start of a line.</summary>
    private long _first, _next;

    private byte[] _mark = [];

    public ConversationFile(string path, int pageBytes = 4 * 1024 * 1024)
        : this(() => path, pageBytes)
    {
    }

    /// <summary>The newest page; begins anew, whatever was read before.</summary>
    public ConversationPage ReadNewest()
    {
        _reader = new ConversationReader();
        (_first, _next, _mark) = (0, 0, []);
        using var stream = Open();
        if (stream is null)
        {
            return new ConversationPage([], HasOlder: false);
        }

        _first = _next = EndOfLastLine(stream);
        _mark = MarkBefore(stream, _next);
        return Older(stream);
    }

    /// <summary>The page before what was read; empty when there is none.</summary>
    public ConversationPage ReadOlder()
    {
        using var stream = _first > 0 ? Open() : null;
        // Cut meanwhile, there is nothing to go on from: what follows says so (ReadNew).
        return stream is null || !IsSame(stream) ? new ConversationPage([], HasOlder: false) : Older(stream);
    }

    /// <summary>The conversation from its end, page before page, until <paramref name="enough"/> says so of all that was read, or <paramref name="mostPages"/> were.</summary>
    public ConversationPage ReadBack(int mostPages, Func<ConversationPage, bool> enough, CancellationToken ct = default)
    {
        var all = ReadNewest();
        for (var pages = 1; all.HasOlder && pages < mostPages && !enough(all); pages++)
        {
            ct.ThrowIfCancellationRequested();
            var older = ReadOlder();
            var given = older.Items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
            all = new ConversationPage([.. older.Items, .. all.Items.Where(i => !given.Contains(i.Id))], older.HasOlder);
        }

        return all;
    }

    /// <summary>What was written since, whole lines only.</summary>
    public ConversationPage ReadNew()
    {
        using (var stream = Open())
        {
            if (stream is null)
            {
                return new ConversationPage([], _first > 0);
            }

            if (_next == 0)
            {
                return ReadNewest(); // it was not there, or had no line yet: what it has by now may be long
            }

            if (!IsSame(stream))
            {
                return ReadNewest() with { Reset = true };
            }

            if (stream.Length == _next)
            {
                return new ConversationPage([], _first > 0);
            }
        }

        var tail = TranscriptTailer.ReadNewLines(_path!, _next);
        if (tail.Truncated)
        {
            return ReadNewest() with { Reset = true };
        }

        if (tail.NewOffset != _next)
        {
            _next = tail.NewOffset;
            using var stream = Open();
            _mark = stream is null ? _mark : MarkBefore(stream, _next);
        }

        return new ConversationPage(ItemsOf(tail.Lines), _first > 0);
    }

    private ConversationPage Older(FileStream stream)
    {
        List<ChatItem> items = [];
        var size = pageBytes;
        for (var read = 0L; _first > 0 && items.Count < FewestItems && read < MostBytes;)
        {
            var from = Math.Max(0, _first - size);
            var block = Bytes(stream, from, (int)(_first - from));
            read += block.Length;
            // It begins in the middle of a line, unless at the file's start: that line is the next block's.
            var start = from == 0 ? 0 : Array.IndexOf(block, (byte)'\n') + 1;
            if ((start == 0 && from > 0) || start == block.Length)
            {
                // No line begins in it. One too long to be read is passed over.
                _first = size >= MostBytes ? from : _first;
                size = (int)Math.Min(MostBytes, size * 2L);
                continue;
            }

            items.InsertRange(0, ItemsOf(Encoding.UTF8.GetString(block, start, block.Length - start).Split('\n')));
            _first = from + start;
        }

        return new ConversationPage(items, _first > 0);
    }

    /// <summary>The items of these lines, each once, as it is after the last of them.</summary>
    private List<ChatItem> ItemsOf(IEnumerable<string> lines)
    {
        List<ChatItem> items = [];
        Dictionary<string, int> places = new(StringComparer.Ordinal);
        foreach (var item in lines.SelectMany(_reader.Read))
        {
            if (places.TryGetValue(item.Id, out var place))
            {
                items[place] = item;
            }
            else
            {
                places[item.Id] = items.Count;
                items.Add(item);
            }
        }

        return items;
    }

    private FileStream? Open()
    {
        if ((_path ??= find()) is not { } path)
        {
            return null;
        }

        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Whether what was read last still stands where it stood: Claude Code cuts a retracted message out of the file.</summary>
    private bool IsSame(FileStream stream) => stream.Length >= _next && MarkBefore(stream, _next).AsSpan().SequenceEqual(_mark);

    private static byte[] MarkBefore(FileStream stream, long offset)
    {
        var from = Math.Max(0, offset - MarkBytes);
        return Bytes(stream, from, (int)(offset - from));
    }

    /// <summary>The place after the file's last line end: what follows is still being written.</summary>
    private static long EndOfLastLine(FileStream stream)
    {
        const int Step = 64 * 1024;
        for (var end = stream.Length; end > 0;)
        {
            var from = Math.Max(0, end - Step);
            var at = Array.LastIndexOf(Bytes(stream, from, (int)(end - from)), (byte)'\n');
            if (at >= 0)
            {
                return from + at + 1;
            }

            end = from;
        }

        return 0;
    }

    private static byte[] Bytes(FileStream stream, long from, int count)
    {
        var bytes = new byte[count];
        stream.Position = from;
        var read = stream.ReadAtLeast(bytes, count, throwOnEndOfStream: false);
        return read == count ? bytes : bytes[..read];
    }
}
