using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Shell;

/// <summary>#478: the stable builds folder between the Settings page and the Yard.</summary>
public sealed class StableBuildsFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "csx-folder-" + Guid.NewGuid().ToString("N"));
    private readonly IStableRootSetting _setting = Substitute.For<IStableRootSetting>();
    private readonly IFolderPicker _picker = Substitute.For<IFolderPicker>();
    private readonly StableBuildsFolderViewModel _folder;
    private readonly ShellTestHarness _h;

    public StableBuildsFolderTests()
    {
        _folder = new StableBuildsFolderViewModel(_setting, _picker, NullLogger<StableBuildsFolderViewModel>.Instance);
        _h = new ShellTestHarness(stableBuilds: _folder);
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        File.WriteAllText(Path.Combine(_root, ".git", "HEAD"), "ref: refs/heads/main\n");
        _h.App.RootPath = _root;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        condition().ShouldBeTrue();
    }

    [Fact]
    public async Task Opening_Settings_shows_the_folder_as_it_is_set_now()
    {
        // It may have been changed outside the app, in Windows' own settings.
        _setting.Read().Returns(_root);

        _h.Shell.OpenSettings();

        await Eventually(() => _folder.Folder == _root);
    }

    [Fact]
    public async Task Another_folder_has_the_Yard_look_for_the_installed_builds_at_once()
    {
        await _h.Shell.InitializeAsync(TestContext.Current.CancellationToken);
        await Eventually(() => _h.GitRuns > 0);
        await _h.Shell.Yard.RefreshGitAsync(TestContext.Current.CancellationToken); // the first rounds are over
        var before = _h.GitRuns;
        _picker.Pick(Arg.Any<string>()).Returns(_root);

        await _folder.ChooseCommand.ExecuteAsync(null);

        await Eventually(() => _h.GitRuns > before);
    }
}
