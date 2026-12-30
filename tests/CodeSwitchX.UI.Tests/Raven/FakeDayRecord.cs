using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>A record of the day in memory, with nothing in it that was not added.</summary>
internal sealed class FakeDayRecord : IDayRecord
{
    private readonly List<DayLine> _lines = [];

    public IReadOnlyList<DayLine> Lines => [.. _lines.OrderBy(l => l.At)];

    public bool IsUnread => false;

    public void Add(DayLine line) => _lines.Add(line);

    public List<DateOnly> Deleted { get; } = [];

    /// <summary>What <see cref="DeleteDayAsync"/> answers.</summary>
    public bool Deletes { get; set; } = true;

    public Task<bool> DeleteDayAsync(DateOnly day)
    {
        Deleted.Add(day);
        _lines.RemoveAll(l => WorkDay.Of(l.At, TimeZoneInfo.Utc) == day);
        return Task.FromResult(Deletes);
    }

    public Task FlushAsync() => Task.CompletedTask;
}
