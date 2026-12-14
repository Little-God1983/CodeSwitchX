using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Settings;

/// <summary>#478: the Yard page's folder for stable builds.</summary>
public class StableBuildsFolderViewModelTests
{
    private readonly Setting _setting = new();
    private readonly Picker _picker = new();
    private readonly StableBuildsFolderViewModel _vm;
    private int _changed;

    public StableBuildsFolderViewModelTests()
    {
        _vm = new StableBuildsFolderViewModel(_setting, _picker, NullLogger<StableBuildsFolderViewModel>.Instance);
        _vm.Changed += () => _changed++;
    }

    [Fact]
    public async Task Without_a_setting_it_shows_the_default_and_has_nothing_to_take_back()
    {
        await _vm.LoadAsync();

        _vm.Folder.ShouldBe(@"E:\StableVersion");
        _vm.UseDefaultCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task A_folder_picked_is_saved_and_shown()
    {
        _picker.Answer = Path.GetTempPath();

        await _vm.ChooseCommand.ExecuteAsync(null);

        _setting.Folder.ShouldBe(Path.GetTempPath());
        _vm.Folder.ShouldBe(Path.GetTempPath());
        _vm.Problem.ShouldBeNull();
        _changed.ShouldBe(1);
        _vm.UseDefaultCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task A_cancelled_pick_changes_nothing()
    {
        _setting.Folder = Path.GetTempPath();

        await _vm.ChooseCommand.ExecuteAsync(null);

        _setting.Folder.ShouldBe(Path.GetTempPath());
        _changed.ShouldBe(0);
    }

    [Fact]
    public async Task The_default_takes_the_setting_away()
    {
        _setting.Folder = Path.GetTempPath();
        await _vm.LoadAsync();

        await _vm.UseDefaultCommand.ExecuteAsync(null);

        _setting.Folder.ShouldBeNull();
        _vm.Folder.ShouldBe(@"E:\StableVersion");
        _vm.UseDefaultCommand.CanExecute(null).ShouldBeFalse();
        _changed.ShouldBe(1);
    }

    [Fact]
    public async Task A_folder_no_build_can_go_to_is_said()
    {
        // Set by hand: a folder picked here always has its drive.
        _setting.Folder = "StableVersion";

        await _vm.LoadAsync();

        _vm.Problem.ShouldBe("Stable builds go to StableVersion, which is not a full path. Choose a folder for this PC.");
    }

    [Fact]
    public async Task A_save_that_fails_says_so_and_shows_what_is_still_set()
    {
        _setting.Folder = Path.GetTempPath();
        _setting.Fails = true;
        _picker.Answer = @"C:\Elsewhere";

        await _vm.ChooseCommand.ExecuteAsync(null);

        _vm.Folder.ShouldBe(Path.GetTempPath());
        _vm.Problem.ShouldBe("The folder could not be saved. The log says why.");
        _changed.ShouldBe(0);
    }

    [Fact]
    public async Task A_read_that_ends_late_does_not_show_an_older_folder()
    {
        _setting.Folder = @"C:\Old";
        using var gate = new ManualResetEventSlim();
        _setting.Gate = gate;
        var slow = _vm.LoadAsync(); // the page opened; its read hangs with the old folder in hand
        await _setting.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _setting.Gate = null;
        _picker.Answer = Path.GetTempPath();
        await _vm.ChooseCommand.ExecuteAsync(null);

        gate.Set();
        await slow;

        _vm.Folder.ShouldBe(Path.GetTempPath());
    }

    private sealed class Setting : IStableRootSetting
    {
        public string? Folder { get; set; }
        public bool Fails { get; set; }

        /// <summary>When set, a read takes the folder and then waits for it.</summary>
        public ManualResetEventSlim? Gate { get; set; }
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? Read()
        {
            var (folder, gate) = (Folder, Gate);
            Reading.TrySetResult();
            gate?.Wait(TimeSpan.FromSeconds(10));
            return folder;
        }

        public void Write(string? folder)
        {
            if (Fails)
            {
                throw new UnauthorizedAccessException("the registry said no");
            }

            Folder = folder;
        }
    }

    private sealed class Picker : IFolderPicker
    {
        public string? Answer { get; set; }

        public string? Pick(string title) => Answer;
    }
}
