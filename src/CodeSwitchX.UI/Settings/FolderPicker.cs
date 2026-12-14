using Microsoft.Win32;

namespace CodeSwitchX.UI.Settings;

/// <summary>Asks the user for a folder (#478); the tests answer it themselves.</summary>
public interface IFolderPicker
{
    /// <summary>The folder picked, or null when the user cancelled. UI thread.</summary>
    string? Pick(string title);
}

/// <summary>The Windows folder dialog.</summary>
public sealed class FolderPicker : IFolderPicker
{
    public string? Pick(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
