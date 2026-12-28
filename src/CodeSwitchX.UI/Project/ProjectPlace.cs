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
}
