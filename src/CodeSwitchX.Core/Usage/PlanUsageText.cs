using System.Globalization;
using System.Text.RegularExpressions;

namespace CodeSwitchX.Core.Usage;

/// <summary>
/// What <c>claude -p "/usage"</c> prints, made into figures (#370). The text is meant for people, so anything that does not
/// read exactly as expected gives no figure instead of a wrong one:
/// <code>
/// Current session: 54% used · resets Nov 3, 10:39pm (Europe/Berlin)
/// Current week (all models): 38% used · resets Nov 9, 6am (Europe/Berlin)
/// </code>
/// The minutes are left out on the hour. The text has no year, and its zone is an IANA name in brackets. Its time can be a
/// minute before the real reset, so it says about when, not exactly when.
/// <para>
/// A line is parts set apart by a dot, and only the percent and the reset are read. Any other part is passed over, before
/// the reset or after it: Claude Code 2.1.345 began to say how far the window is ("64% used · 2h 49m of 5h · resets …",
/// "… · day 5 of 7 · resets …"), and with a reader that knew no such part both limits left the bar (#465). A part that
/// speaks of a reset is never passed over: one that cannot be read gives no figure, and so do two of them.
/// </para>
/// </summary>
public static partial class PlanUsageText
{
    private static readonly string[] ResetFormats = ["yyyy MMM d, h:mmtt", "yyyy MMM d, htt"];

    public static PlanLimits Parse(string text, DateTimeOffset now)
    {
        PlanLimit? fiveHour = null;
        PlanLimit? week = null;
        foreach (var line in text.Split('\n'))
        {
            if (Limit().Match(line.Trim()) is not { Success: true } match)
            {
                continue;
            }

            var limit = LimitOf(match, now);
            if (match.Groups["name"].ValueSpan.SequenceEqual("session"))
            {
                fiveHour ??= limit;
            }
            else
            {
                week ??= limit;
            }
        }

        return new PlanLimits(fiveHour, week);
    }

    private static PlanLimit? LimitOf(Match match, DateTimeOffset now)
    {
        if (!int.TryParse(match.Groups["percent"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var percent))
        {
            return null;
        }

        var parts = Dot().Split(match.Groups["rest"].Value);
        if (parts[0].Length > 0)
        {
            return null; // more text after "used" that is no part of its own
        }

        DateTimeOffset? resetsAt = null;
        foreach (var part in parts.Skip(1).Where(p => p.Contains("reset", StringComparison.OrdinalIgnoreCase)))
        {
            if (resetsAt is not null || ResetOf(part, now) is not { } at)
            {
                return null;
            }

            resetsAt = at;
        }

        return new PlanLimit(percent, resetsAt);
    }

    /// <summary>The reset of a part that reads "resets Nov 3, 10:39pm (Europe/Berlin)", and of no other.</summary>
    private static DateTimeOffset? ResetOf(string part, DateTimeOffset now)
    {
        const string Word = "resets";
        var open = part.IndexOf('(');
        if (!part.StartsWith(Word, StringComparison.Ordinal) || open <= Word.Length || !char.IsWhiteSpace(part[Word.Length])
            || part.IndexOf(')') != part.Length - 1 || part.LastIndexOf('(') != open)
        {
            return null;
        }

        return ResetOf(part[Word.Length..open].Trim(), part[(open + 1)..^1], now);
    }

    /// <summary>The text has no year: of the years it can be in, the one that puts it nearest to now, so a reset across New Year lands in the next year and one just passed stays in the old one.</summary>
    private static DateTimeOffset? ResetOf(string when, string zoneName, DateTimeOffset now)
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or System.Security.SecurityException)
        {
            return null;
        }

        DateTimeOffset? nearest = null;
        for (var year = now.Year - 1; year <= now.Year + 1; year++)
        {
            if (DateTime.TryParseExact($"{year} {when}", ResetFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            {
                // By the offset, not a conversion: a time the clock skips that night would throw.
                var candidate = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone.GetUtcOffset(local));
                if (nearest is null || (candidate - now).Duration() < (nearest.Value - now).Duration())
                {
                    nearest = candidate;
                }
            }
        }

        return nearest?.ToUniversalTime();
    }

    [GeneratedRegex(@"^Current (?<name>session|week \(all models\)):\s*(?<percent>\d{1,4})%\s*used(?<rest>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Limit();

    /// <summary>
    /// The dot between two parts, taken as any one sign that is no letter, digit or space, with room on both sides: the "5"
    /// of "day 5 of 7" is none. The parts are cut here and read one by one. One pattern for the whole line gave a line with
    /// more room after a dot a figure without its reset, and took minutes to refuse a long line it could not read (#465).
    /// </summary>
    [GeneratedRegex(@"\s+[^\w\s]\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Dot();
}
