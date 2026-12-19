using System.Globalization;
using System.Text.Json;

namespace CodeSwitchX.Core.ComfyRegistry;

/// <summary>Where one version of a pack stands with the registry's review (#481).</summary>
public enum ComfyReview
{
    /// <summary>Passed: the version users get, until a newer one passes.</summary>
    Accepted,

    /// <summary>Uploaded, and not looked at to the end yet.</summary>
    Pending,

    /// <summary>Flagged: the registry holds it back.</summary>
    Rejected,

    /// <summary>A status this app has no word for; it shows as the registry names it.</summary>
    Other,
}

/// <summary>One version of a pack on the registry.</summary>
/// <param name="Word">The status in one word: accepted, pending, rejected, or the registry's own ("banned").</param>
/// <param name="Reason">Why, on one short line, for a version that is neither accepted nor pending; null when the registry gives none a person can read.</param>
public sealed record ComfyPackVersion(string Version, ComfyReview Review, string Word, string? Reason = null);

/// <summary>What the registry holds of a pack: its versions, the last uploaded first. Empty for a pack the registry does not know.</summary>
public sealed class ComfyRegistryStatus(IReadOnlyList<ComfyPackVersion> versions)
{
    private const string Prefix = "NodeVersionStatus";
    private const int LongestReason = 120;

    public IReadOnlyList<ComfyPackVersion> Versions { get; } = versions;

    public ComfyPackVersion? Newest => Versions.Count > 0 ? Versions[0] : null;

    /// <summary>
    /// The version users get: the last uploaded one that passed. The registry's own <c>latest_version</c> is not it: it named a rejected one.
    /// </summary>
    public ComfyPackVersion? Accepted => Versions.FirstOrDefault(v => v.Review == ComfyReview.Accepted);

    public bool SameAs(ComfyRegistryStatus other) => Versions.SequenceEqual(other.Versions);

    /// <summary>The registry's answer to <c>/nodes/{name}/versions</c>; null when it is not a list of versions. Deleted versions are left out.</summary>
    public static ComfyRegistryStatus? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var found = new List<(DateTimeOffset Uploaded, ComfyPackVersion Version)>();
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (Text(entry, "version") is not { Length: > 0 } version || Text(entry, "status") is not { Length: > 0 } status || status == Prefix + "Deleted")
                {
                    continue;
                }

                var uploaded = DateTimeOffset.TryParse(Text(entry, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.MinValue;
                found.Add((uploaded, VersionOf(version, status, Text(entry, "status_reason"))));
            }

            return new ComfyRegistryStatus([.. found.OrderByDescending(f => f.Uploaded).Select(f => f.Version)]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ComfyPackVersion VersionOf(string version, string status, string? reason) => status switch
    {
        Prefix + "Active" => new(version, ComfyReview.Accepted, "accepted"),
        Prefix + "Pending" => new(version, ComfyReview.Pending, "pending"),
        Prefix + "Flagged" => new(version, ComfyReview.Rejected, "rejected", ReasonOf(reason)),
        _ => new(version, ComfyReview.Other, (status.StartsWith(Prefix, StringComparison.Ordinal) && status.Length > Prefix.Length ? status[Prefix.Length..] : status).ToLowerInvariant(), ReasonOf(reason)),
    };

    /// <summary>
    /// The reason as a person can read it: plain text, or the <c>message</c> of the JSON object the registry puts into the string. A message
    /// that is itself a scanner's JSON report says nothing on one line, so it is left out.
    /// </summary>
    private static string? ReasonOf(string? reason)
    {
        var text = reason?.Trim();
        if (text is ['{', ..])
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                text = Text(document.RootElement, "message")?.Trim();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return text is null or "" or ['{' or '[', ..] ? null : TextCut.Cut(TextCut.OneLine(text), LongestReason);
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
