using CodeSwitchX.Core.ComfyRegistry;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// One ComfyUI pack's row under a tile's chats (#481), beside the stable builds' rows: the version the Comfy registry last accepted, which
/// is what users get, and a pill that says where the newest one stands.
/// </summary>
/// <param name="Name">The pack's name on the registry.</param>
/// <param name="Lead">The dimmed text before the number: "Registry", "Folder · Registry" on a tile with several packs, and that there is no accepted version where there is none.</param>
/// <param name="Version">The accepted version; null for none.</param>
/// <param name="Review">Where the newest version stands: the pill's colour.</param>
/// <param name="Pill">"accepted" when the newest version is the accepted one, else which version it is and where it stands: "1.17.0 pending".</param>
/// <param name="ToolTip">The last results, newest first, one a line.</param>
public sealed record ComfyRegistryRow(string Name, string Lead, string? Version, ComfyReview Review, string Pill, string ToolTip)
{
    /// <summary>How many results the hover text shows.</summary>
    private const int ShownResults = 4;

    /// <summary>The pack's page on the registry.</summary>
    public string Url => $"https://registry.comfy.org/nodes/{Uri.EscapeDataString(Name)}";

    /// <summary>The pill as a screen reader names it.</summary>
    public string OpenText => $"{Pill}. Open {Name} on the Comfy registry";

    /// <summary>The rows of a tile's lines: one per pack the registry knows, however many checkouts of it the tile shows, in the order of the lines.</summary>
    public static IReadOnlyList<ComfyRegistryRow> Of(IReadOnlyList<GitLine> lines)
    {
        var packs = lines.Where(l => l is { Pack: not null, Registry.Newest: not null }).GroupBy(l => l.Pack!.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return [.. packs.Select(p => RowOf([.. p], named: packs.Count > 1))];
    }

    private static ComfyRegistryRow RowOf(IReadOnlyList<GitLine> checkouts, bool named)
    {
        var registry = checkouts[0].Registry!;
        var newest = registry.Newest!;
        var accepted = registry.Accepted?.Version;
        return new ComfyRegistryRow(
            checkouts[0].Pack!.Name,
            (named ? StableBuildEntry.NameOf(checkouts[0]) + " · " : string.Empty) + (accepted is null ? "Registry: no accepted version" : "Registry"),
            accepted,
            newest.Review,
            newest.Review == ComfyReview.Accepted ? newest.Word : $"{newest.Version} {newest.Word}",
            string.Join('\n', [.. registry.Versions.Take(ShownResults).Select(ResultOf), .. NotUploaded(checkouts, registry)]));
    }

    private static string ResultOf(ComfyPackVersion version) => $"{version.Version} {version.Word}" + (version.Reason is { } reason ? $" ({reason})" : string.Empty);

    /// <summary>The line for a checkout whose own version is higher than any on the registry; none when either side names no plain number.</summary>
    private static IEnumerable<string> NotUploaded(IReadOnlyList<GitLine> checkouts, ComfyRegistryStatus registry)
    {
        var own = checkouts.Select(l => NumberOf(l.Pack!.Version)).Max();
        var uploaded = registry.Versions.Select(v => NumberOf(v.Version)).Max();
        return own is not null && uploaded is not null && own > uploaded ? [$"{own} is not on the registry yet"] : [];
    }

    private static Version? NumberOf(string? version) => System.Version.TryParse(version, out var number) ? number : null;
}
