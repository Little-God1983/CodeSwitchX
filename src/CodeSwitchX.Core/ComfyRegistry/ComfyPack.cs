using System.Text.RegularExpressions;
using CodeSwitchX.Core.Paths;

namespace CodeSwitchX.Core.ComfyRegistry;

/// <summary>A repository that holds a ComfyUI pack for the Comfy registry (#481), as its <c>pyproject.toml</c> says.</summary>
/// <param name="RepoPath">The repository's top folder, where the file is.</param>
/// <param name="Name">The pack's name on the registry: <c>name</c> under <c>[project]</c>.</param>
/// <param name="Version">The version the checkout holds; null when the file names none plainly.</param>
public sealed partial record ComfyPack(string RepoPath, string Name, string? Version)
{
    private const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);

    /// <summary>
    /// The pack at the top folder <paramref name="top"/>; null when there is none. A file another program holds for a moment (an editor, a
    /// scanner) says nothing new: it gives what the last round found there.
    /// </summary>
    /// <param name="known">The packs the tile's lines had after the last round: what a held file keeps.</param>
    public static ComfyPack? Find(string top, IEnumerable<ComfyPack?>? known = null)
    {
        try
        {
            var file = Path.Combine(top, "pyproject.toml");
            return File.Exists(file) ? Parse(top, File.ReadAllText(file)) : null;
        }
        catch (IOException ex) when (ex.HResult is SharingViolation or LockViolation)
        {
            var key = PathNormalizer.Normalize(top);
            return known?.FirstOrDefault(p => p is not null && PathNormalizer.Normalize(p.RepoPath) == key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The few lines this needs of a <c>pyproject.toml</c>: a <c>[tool.comfy]</c> section, which only a pack for the registry has, and
    /// <c>name</c> and <c>version</c> as plain strings under <c>[project]</c>. Null without the section or a usable name.
    /// </summary>
    public static ComfyPack? Parse(string repoPath, string toml)
    {
        string? name = null, version = null;
        var section = string.Empty;
        var isPack = false;
        // Inside a multi-line string nothing is a section or a setting: the quotes that end it, or null.
        string? until = null;
        foreach (var line in toml.Split('\n'))
        {
            if (until is not null)
            {
                until = Count(line, until) % 2 == 1 ? null : until;
                continue;
            }

            var text = line.Trim();
            if (text.StartsWith('#'))
            {
                continue;
            }

            if (SectionLine().Match(text) is { Success: true } header)
            {
                section = header.Groups[1].Value;
                isPack |= section == "tool.comfy";
            }
            else if (TableInListLine().IsMatch(text))
            {
                // [[tool.uv.index]]: it ends [project] as well, and has a name of its own.
                section = string.Empty;
            }
            else if (SettingLine().Match(text) is { Success: true } setting)
            {
                if (section != "project")
                {
                    continue;
                }

                if (setting.Groups["key"].Value == "name")
                {
                    name = setting.Groups["value"].Value;
                }
                else
                {
                    version = setting.Groups["value"].Value;
                }
            }
            else
            {
                until = new[] { "\"\"\"", "'''" }.FirstOrDefault(quotes => Count(text, quotes) % 2 == 1);
            }
        }

        // The name goes into an address: only what a pack can be called is taken.
        return isPack && name is not null && PackName().IsMatch(name) ? new ComfyPack(repoPath, name, version is { Length: > 0 } ? version : null) : null;
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [GeneratedRegex(@"^\[\s*([^\[\]]+?)\s*\]\s*(#.*)?$")]
    private static partial Regex SectionLine();

    [GeneratedRegex(@"^\[\[\s*[A-Za-z0-9_.-]+\s*\]\]\s*(#.*)?$")]
    private static partial Regex TableInListLine();

    [GeneratedRegex("""^(?<key>name|version)\s*=\s*("(?<value>[^"\\]*)"|'(?<value>[^']*)')\s*(#.*)?$""")]
    private static partial Regex SettingLine();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\z")]
    private static partial Regex PackName();
}
