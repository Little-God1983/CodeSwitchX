using System.Globalization;

namespace CodeSwitchX.Core.Yard;

/// <summary>A day of the user's work (#536): it ends at four in the morning, so that work past midnight counts to the evening before.</summary>
public static class WorkDay
{
    /// <summary>When it begins, by the clock on the wall.</summary>
    public static readonly TimeSpan Begins = TimeSpan.FromHours(4);

    public static DateOnly Of(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime - Begins);

    /// <summary>The moment the day begins.</summary>
    public static DateTimeOffset Start(DateOnly day, TimeZoneInfo zone)
    {
        var wall = day.ToDateTime(TimeOnly.FromTimeSpan(Begins));
        while (zone.IsInvalidTime(wall))
        {
            wall = wall.AddMinutes(15); // a clock that is put forward over four in the morning
        }

        // Of an hour that comes twice the first: what is of the second is the same day's.
        var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }

    /// <summary>The Monday of the day's week.</summary>
    public static DateOnly WeekOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>When something was, as people say it, to begin a sentence with: "This morning", "Last night", "On Monday evening", "On 3 December".</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var day = Of(at, zone);
        var part = TimeZoneInfo.ConvertTime(at, zone).Hour switch
        {
            < 4 => "night",
            < 12 => "morning",
            < 17 => "afternoon",
            < 22 => "evening",
            _ => "night",
        };
        return (Of(now, zone).DayNumber - day.DayNumber, part) switch
        {
            ( <= 0, "night") => "Tonight",
            ( <= 0, _) => $"This {part}",
            (1, "night") => "Last night",
            (1, _) => $"Yesterday {part}",
            ( < 7, _) => string.Create(CultureInfo.InvariantCulture, $"On {day:dddd} {part}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"On {day:d MMMM}"),
        };
    }

    /// <summary>The day meant by "today", "yesterday", a weekday, which is the last one before today, or a date as 2026-12-24; null for anything else.</summary>
    public static DateOnly? Named(string said, DateOnly today)
    {
        var name = said.Trim().ToLowerInvariant();
        name = name.StartsWith("on ", StringComparison.Ordinal) ? name[3..].TrimStart() : name;
        if (DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        return name switch
        {
            "today" => today,
            "yesterday" => today.AddDays(-1),
            _ => Enumerable.Range(1, 7).Select(ago => (DateOnly?)today.AddDays(-ago)).FirstOrDefault(d => d!.Value.DayOfWeek.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)),
        };
    }
}
