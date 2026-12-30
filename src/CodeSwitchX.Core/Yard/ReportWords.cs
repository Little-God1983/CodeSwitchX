using System.Globalization;
using System.Text;

namespace CodeSwitchX.Core.Yard;

/// <summary>The reports of the days and weeks as Raven's brain reads them (#537), with the frame of the record (<see cref="DayWords"/>): what stands in them may say anything.</summary>
public static class ReportWords
{
    /// <summary>The most characters of the last days' reports a conversation begins with.</summary>
    public const int MostOfTheLastDays = 10_000;

    /// <summary>The days in front of a conversation that begins anew.</summary>
    private const int LastDaysAre = 7;

    /// <summary>"Tuesday 29 December", or "The week from Monday 21 December to Sunday 27 December".</summary>
    public static string TitleOf(DayReport report) =>
        report.Span == ReportSpan.Day ? DayWords.DayOf(report.First) : $"The week from {DayWords.DayOf(report.First)} to {DayWords.DayOf(report.Last)}";

    /// <summary>Under its title a line for each project: "Harbor: The pages are online. Decided: The banner stays green. Open then: Which lamp to buy."</summary>
    public static string Text(DayReport report)
    {
        var text = new StringBuilder(TitleOf(report)).Append(':');
        foreach (var part in report.Parts)
        {
            text.Append('\n').Append(DayWords.Plain(part.Project)).Append(':');
            Add("", part.Done);
            Add(" Decided:", part.Decided);
            Add(" Open then:", part.Open);
        }

        return text.ToString();

        void Add(string what, string said)
        {
            if (DayWords.Plain(said) is { Length: > 0 } words)
            {
                text.Append(what).Append(' ').Append(words).Append(words[^1] is '.' or '!' or '?' or '…' ? "" : ".");
            }
        }
    }

    /// <summary>The seven days before today, in front of a conversation that begins anew; "" for none. Of too much the last days stay.</summary>
    public static string LastDays(IReadOnlyList<DayReport> reports, DateOnly today)
    {
        var found = Newest([.. reports.Where(r => r.Span == ReportSpan.Day && r.First < today && r.First >= today.AddDays(-LastDaysAre)).OrderBy(r => r.First)], MostOfTheLastDays, out _);
        return found.Length == 0 ? "" : $"[The days before today, each as its report has it, oldest first. {DayWords.WhatItIs}\n{found}]\n";
    }

    /// <summary>
    /// What there is of the days from the first to the last one: a week that is one of them by its own report, and by itself each day that no such week has. One day alone that has no report, as
    /// one of more than a year ago, by its week's. "" for nothing.
    /// </summary>
    /// <param name="project">Whether a part is of the project asked for; null for all.</param>
    public static string Of(IReadOnlyList<DayReport> reports, DateOnly from, DateOnly to, Func<ReportPart, bool>? project, int most)
    {
        var isInItsWeek = from == to && !reports.Any(r => r.Span == ReportSpan.Day && r.First == from);
        List<DayReport> weeks = [.. reports.Where(r => r.Span == ReportSpan.Week && (isInItsWeek ? r.First <= from && from <= r.Last : r.First >= from && r.Last <= to)
            && (project is null || r.Parts.Any(project)))]; // what its report leaves out of a project, its days have
        var found = weeks.Concat(reports.Where(r => r.Span == ReportSpan.Day && r.First >= from && r.First <= to && !weeks.Exists(w => w.First <= r.First && r.First <= w.Last)))
            .Select(r => project is null ? r : r with { Parts = [.. r.Parts.Where(project)] }).Where(r => r.Parts.Count > 0).OrderBy(r => r.First);
        var text = Newest([.. found], most - DayWords.WhatItIs.Length - 100, out var left);
        var instead = isInItsWeek ? $"There is no report of {DayWords.DayOf(from)} by itself: this is of its whole week.\n" : "";
        return text.Length == 0 ? "" : $"{DayWords.WhatItIs}\n{instead}{(left > 0 ? $"{left} earlier {(left == 1 ? "report has" : "reports have")} no room here: ask for less at once.\n" : "")}{text}";
    }

    /// <summary>
    /// The days meant by "this week" and "last week", by a day as <see cref="WorkDay.Named"/> knows it, and by a month as 2026-12, whose weeks are those that begin in it. Null for anything else.
    /// </summary>
    public static (DateOnly From, DateOnly To)? Named(string? said, DateOnly today)
    {
        var name = said?.Trim().ToLowerInvariant() ?? "";
        var monday = WorkDay.WeekOf(today);
        if (name is "" or "this week" or "last week")
        {
            return name == "last week" ? (monday.AddDays(-7), monday.AddDays(-1)) : (monday, monday.AddDays(6));
        }

        if (DateOnly.TryParseExact(name, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
        {
            // To the end of the last week that begins in it, which has a report as a whole; the days of the one before its first Monday stand by themselves.
            return (month, WorkDay.WeekOf(month.AddMonths(1).AddDays(-1)).AddDays(6));
        }

        return WorkDay.Named(name, today) is { } day ? (day, day) : null;
    }

    /// <summary>The last of them that have room together; the last one always.</summary>
    /// <param name="left">How many have none.</param>
    private static string Newest(IReadOnlyList<DayReport> reports, int room, out int left)
    {
        List<string> told = [];
        for (left = reports.Count; left > 0; left--)
        {
            var text = Text(reports[left - 1]);
            if ((room -= text.Length + 1) < 0 && told.Count > 0)
            {
                break;
            }

            told.Insert(0, text);
        }

        return string.Join('\n', told);
    }
}
