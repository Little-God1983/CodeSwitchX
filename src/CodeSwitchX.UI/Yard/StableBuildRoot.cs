namespace CodeSwitchX.UI.Yard;

/// <summary>
/// The folder this PC's stable builds go to (#478). It is kept in a user environment variable, not with the app's settings: the build
/// scripts of every app read it, and they also run without CodeSwitchX, by a double click on build.cmd.
/// </summary>
public static class StableBuildRoot
{
    /// <summary>The variable the scripts name in <c>$script:InstallRootVariable</c>.</summary>
    public const string Variable = "STABLE_VERSION_ROOT";

    /// <summary>Where the scripts install without the variable (<c>$script:DefaultInstallRoot</c>).</summary>
    public const string Default = @"E:\StableVersion";

    /// <summary>
    /// What <paramref name="variable"/> says, read as the scripts read it (Get-StableRoot): the saved value first, as this process may have
    /// been started before it was saved, then the process's own. Null when neither says anything.
    /// </summary>
    public static string? Read(string variable) =>
        Said(Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User)) ?? Said(Environment.GetEnvironmentVariable(variable));

    /// <summary>
    /// Why no build can go to <paramref name="root"/>, as a part of a sentence; null when one can. It asks for the drive or share only: the
    /// script makes the folder. Not for the UI thread: a share that is gone answers after about 20 s.
    /// </summary>
    public static string? Problem(string root)
    {
        if (!System.IO.Path.IsPathFullyQualified(root))
        {
            return "which is not a full path";
        }

        return System.IO.Path.GetPathRoot(root) is { } top && System.IO.Directory.Exists(top) ? null : "which this PC cannot open";
    }

    private static string? Said(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Reads and saves this PC's stable builds folder (#478); the tests keep it in memory, so none of them changes the PC's own.</summary>
public interface IStableRootSetting
{
    /// <summary>The folder that is set; null for the default.</summary>
    string? Read();

    /// <summary>Saves the folder; null goes back to the default. Not for the UI thread: Windows tells every window about it and waits for them.</summary>
    void Write(string? folder);
}

/// <summary>The setting in the user's environment variables.</summary>
public sealed class StableRootSetting : IStableRootSetting
{
    public string? Read() => StableBuildRoot.Read(StableBuildRoot.Variable);

    public void Write(string? folder)
    {
        Environment.SetEnvironmentVariable(StableBuildRoot.Variable, folder, EnvironmentVariableTarget.User);
        // This process's copy too: a build started from here inherits it, and after a reset the script would still find the old folder in it.
        Environment.SetEnvironmentVariable(StableBuildRoot.Variable, folder);
    }
}
