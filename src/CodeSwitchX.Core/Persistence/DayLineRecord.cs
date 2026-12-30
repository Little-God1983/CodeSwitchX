using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Persistence;

/// <summary>A <see cref="DayLine"/> as stored (#536).</summary>
public sealed class DayLineRecord
{
    public const int MaxNameLength = 400;

    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public DayLineKind Kind { get; set; }
    public Guid? WorkspaceId { get; set; }
    public string Project { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string? About { get; set; }
    public string? Asked { get; set; }

    /// <summary>As it is, however long: what was sent stands here word for word.</summary>
    public string Text { get; set; } = string.Empty;

    public static DayLineRecord FromLine(DayLine line) => new()
    {
        At = line.At,
        Kind = line.Kind,
        WorkspaceId = line.WorkspaceId,
        Project = TextCut.Cut(line.Project, MaxNameLength),
        SessionId = line.SessionId,
        About = line.About is { } about ? TextCut.Cut(about, MaxNameLength) : null,
        Asked = line.Asked,
        Text = line.Text,
    };

    public DayLine ToLine() => new(At, Kind, WorkspaceId, Project, SessionId, Text) { About = About, Asked = Asked };
}
