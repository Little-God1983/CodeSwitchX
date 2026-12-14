using System.IO;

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
    /// What <paramref name="variable"/> says, read as the scripts read it (Get-StableRoot); null when it says nothing. Only the saved value,
    /// never this process's copy of it: that is as old as the process, and the script and the Yard would look in different folders.
    /// </summary>
    public static string? Read(string variable) =>
        Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>
    /// Why no build can go to <paramref name="root"/>, as a part of a sentence; null when one can. It asks about the drive only: the script
    /// makes the folder. A build ends with a folder link in the root, which a network share and an exFAT drive cannot hold; the script tries
    /// one before it builds. Not for the UI thread: a drive that is gone can answer late.
    /// </summary>
    public static string? Problem(string root)
    {
        if (!Path.IsPathFullyQualified(root) || Path.GetPathRoot(root) is not { Length: > 0 } top)
        {
            return "which is not a full path";
        }

        if (top[0] is '\\' or '/')
        {
            return OnNetwork;
        }

        var drive = new DriveInfo(top);
        try
        {
            return drive switch
            {
                { DriveType: DriveType.Network } => OnNetwork,
                { IsReady: false } => "which this PC cannot open",
                { DriveFormat: "NTFS" or "ReFS" } => null,
                { DriveFormat: var format } => $"on a drive formatted as {format}, and builds need NTFS",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "which this PC cannot open"; // gone between the two questions
        }
    }

    private const string OnNetwork = "on a network share, and builds need a drive of this PC";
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

    public void Write(string? folder) => Environment.SetEnvironmentVariable(StableBuildRoot.Variable, folder, EnvironmentVariableTarget.User);
}
