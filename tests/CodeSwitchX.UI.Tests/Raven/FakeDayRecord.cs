using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>A record of the day in memory, with nothing in it that was not added.</summary>
internal sealed class FakeDayRecord : IDayRecord
{
    private readonly List<DayLine> _lines = [];

    public IReadOnlyList<DayLine> Lines => [.. _lines.OrderBy(l => l.At)];

    public bool IsUnread => false;

    public void Add(DayLine line) => _lines.Add(line);

    public Task FlushAsync() => Task.CompletedTask;
}
