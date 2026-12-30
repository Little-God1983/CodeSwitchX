using System.Text.Json;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Persistence;

/// <summary>A <see cref="DayReport"/> as stored (#537).</summary>
public sealed class DayReportRecord
{
    public ReportSpan Span { get; set; }
    public DateOnly First { get; set; }

    /// <summary>The parts, as JSON.</summary>
    public string Parts { get; set; } = "[]";

    public int Lines { get; set; }
    public DateTimeOffset WrittenAt { get; set; }

    public static DayReportRecord FromReport(DayReport report) => new()
    {
        Span = report.Span,
        First = report.First,
        Parts = JsonSerializer.Serialize(report.Parts),
        Lines = report.Lines,
        WrittenAt = report.WrittenAt,
    };

    /// <exception cref="JsonException">The parts are none.</exception>
    public DayReport ToReport() => new(Span, First, JsonSerializer.Deserialize<List<ReportPart>>(Parts) ?? [], Lines, WrittenAt);
}
