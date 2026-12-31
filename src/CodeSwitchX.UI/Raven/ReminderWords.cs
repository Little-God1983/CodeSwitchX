namespace CodeSwitchX.UI.Raven;

/// <summary>
/// What Raven says as it comes back to what waits (#538): the app's words, a bit more insistent each time. Nothing is said of what comes of the waiting, as nobody knows.
/// </summary>
internal static class ReminderWords
{
    /// <summary>The most that are named; the rest are counted.</summary>
    internal const int MostNamed = 3;

    /// <param name="waiting">The longest waiting first; at least one.</param>
    /// <param name="step">How often they were reminded of, with this time (<see cref="Reminders.Step"/>); 0 for what waits as the user is back.</param>
    public static string Of(IReadOnlyList<WaitingThing> waiting, int step, DateTimeOffset now) => waiting is [var one] ? One(one, step, now) : Several(waiting, step, now);

    /// <summary>What Raven's brain is told of a reminder with the user's next words, each chat by its id.</summary>
    public static string Fact(IReadOnlyList<WaitingThing> named) => "a reminder of what waits for them: " + string.Join("; ", named.Select(n => $"{n.ProjectName}, \"{n.Work.Replace('"', '\'')}\" (chat id {n.SessionId}) " + n.For switch
    {
        WaitingFor.Failed => "failed",
        WaitingFor.Permission => "waits for a permission",
        _ => "waits for an answer",
    }));

    private static string One(WaitingThing one, int step, DateTimeOffset now)
    {
        var work = Named(one);
        var time = Long(now - one.Since);
        if (one.For == WaitingFor.Failed)
        {
            return step switch
            {
                0 => $"{Sentence(work)} failed {time} ago.",
                1 => $"By the way, {work} failed, and nothing has happened there since.",
                2 => $"{Sentence(work)} failed {time} ago, and nothing has happened there since.",
                _ => $"{Sentence(work)} failed {time} ago. It goes no further without you.",
            };
        }

        var what = one.For == WaitingFor.Permission ? "your okay" : "your answer";
        return step switch
        {
            0 => $"{Sentence(work)} waits for {what}, for {time} now.",
            1 => $"By the way, {work} still waits for {what}.",
            2 => $"{Sentence(work)} is still waiting for {what}, for {time} now.",
            _ => $"{Sentence(work)} has been waiting for {what} for {time}. It goes no further without you.",
        };
    }

    private static string Several(IReadOnlyList<WaitingThing> waiting, int step, DateTimeOffset now)
    {
        var count = Number(waiting.Count);
        var named = waiting.Take(MostNamed).Select(w => $"{Named(w)}, {(w.For == WaitingFor.Failed ? $"which failed {Long(now - w.Since)} ago" : $"for {Long(now - w.Since)}")}").ToList();
        if (waiting.Count > MostNamed)
        {
            named.Add($"{Number(waiting.Count - MostNamed)} more");
        }

        var list = $"{string.Join("; ", named[..^1])}; and {named[^1]}.";
        return step switch
        {
            0 => $"{Sentence(count)} things wait for you: {list}",
            1 => $"By the way, {count} things still wait for you: {list}",
            2 => $"{Sentence(count)} things are still waiting for you: {list}",
            _ => $"{Sentence(count)} things have been waiting for you, and go no further without you: {list}",
        };
    }

    /// <summary>"in Harbor, the lamp that flickers".</summary>
    private static string Named(WaitingThing thing)
    {
        var work = WorkNames.InSentence(thing.Work) is { Length: > 0 } known ? known : "some work";
        return thing.ProjectName.Length > 0 ? $"in {WorkNames.InSentence(thing.ProjectName)}, {work}" : work;
    }

    private static string Sentence(string words) => char.ToUpperInvariant(words[0]) + words[1..];

    private static string Number(int n) => n switch
    {
        1 => "one", 2 => "two", 3 => "three", 4 => "four", 5 => "five", 6 => "six", 7 => "seven", 8 => "eight", 9 => "nine", 10 => "ten",
        _ => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>To the minute, as an order is said back: "an hour and 15 minutes".</summary>
    internal static string Exactly(TimeSpan time)
    {
        var all = Math.Max(1, (int)Math.Round(time.TotalMinutes));
        List<string> parts = [];
        Add(all / (24 * 60), "a day", "days");
        Add(all / 60 % 24, "an hour", "hours");
        Add(all % 60, "a minute", "minutes");
        return parts is [.. var first, var last] && first.Count > 0 ? $"{string.Join(", ", first)} and {last}" : parts[0];

        void Add(int count, string one, string several)
        {
            if (count > 0)
            {
                parts.Add(count == 1 ? one : $"{count} {several}");
            }
        }
    }

    /// <summary>"a minute", "20 minutes", "an hour", "an hour and a half", "3 hours", "2 days": as one says it, not as a clock does.</summary>
    internal static string Long(TimeSpan time)
    {
        var minutes = (int)Math.Round(time.TotalMinutes);
        if (minutes < 55)
        {
            return minutes <= 1 ? "a minute" : minutes <= 10 ? $"{minutes} minutes" : $"{(int)Math.Round(minutes / 5.0) * 5} minutes";
        }

        var halves = (int)Math.Round(time.TotalHours * 2);
        return halves switch
        {
            <= 2 => "an hour",
            3 => "an hour and a half",
            < 48 => $"{Math.Round(halves / 2.0, MidpointRounding.ToZero)} hours",
            _ => (int)Math.Round(time.TotalDays) is 1 ? "a day" : $"{(int)Math.Round(time.TotalDays)} days",
        };
    }
}
