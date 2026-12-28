namespace CodeSwitchX.UI.Project;

/// <summary>Where a project opens (#516), from a tile, a hotkey, Raven's numbers or by voice.</summary>
public enum ProjectPlace
{
    /// <summary>Its VS Code window, docked in the Cab.</summary>
    VsCode,

    /// <summary>The app's own project view, with its chats to read.</summary>
    CodeSwitchX,
}

/// <summary>A place as the Yard page offers it, and as Raven says it.</summary>
public sealed record ProjectPlaceChoice(ProjectPlace Value, string Label)
{
    public static IReadOnlyList<ProjectPlaceChoice> All { get; } = [new(ProjectPlace.VsCode, "VS Code"), new(ProjectPlace.CodeSwitchX, "CodeSwitchX")];

    public static string LabelOf(ProjectPlace place) => All.First(c => c.Value == place).Label;

    /// <summary>The place as the user, or a brain for them, says it: "in code switch x", "VS Code", "here"; null for anything else.</summary>
    public static ProjectPlace? Read(string? said) => new string([.. (said ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit)]) switch
    {
        "codeswitchx" or "incodeswitchx" or "codeswitch" or "incodeswitch" or "here" => ProjectPlace.CodeSwitchX,
        "vscode" or "invscode" or "visualstudiocode" or "invisualstudiocode" or "code" => ProjectPlace.VsCode,
        _ => null,
    };

    /// <summary>Whether that takes a project's own place back (#520): "as in Settings", "default".</summary>
    public static bool IsAsInSettings(string? said) => new string([.. (said ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit)])
        is "settings" or "insettings" or "asinsettings" or "asinthesettings" or "thesetting" or "assettingssay" or "default" or "thedefault";
}
