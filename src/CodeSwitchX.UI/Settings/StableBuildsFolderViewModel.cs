using CodeSwitchX.UI.Yard;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Settings;

/// <summary>The Yard page's "Stable builds folder" (#478): where the build scripts install on this PC.</summary>
public sealed partial class StableBuildsFolderViewModel : ObservableObject
{
    private readonly IStableRootSetting _setting;
    private readonly IFolderPicker _picker;
    private readonly ILogger<StableBuildsFolderViewModel> _logger;

    /// <summary>The last read that was started: an older one that ends later shows nothing. UI thread.</summary>
    private int _read;

    /// <summary>The folder builds go to: the one that is set, or the default.</summary>
    [ObservableProperty] private string _folder = StableBuildRoot.Default;

    /// <summary>A folder is set, so there is something to take back.</summary>
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(UseDefaultCommand))] private bool _isSet;

    /// <summary>Why no build can go there, or why the last change was not saved; null when all is well.</summary>
    [ObservableProperty] private string? _problem;

    public StableBuildsFolderViewModel(IStableRootSetting setting, IFolderPicker picker, ILogger<StableBuildsFolderViewModel> logger)
    {
        _setting = setting;
        _picker = picker;
        _logger = logger;
    }

    /// <summary>The folder was changed here: the Yard looks for the installed builds in the new one. Raised on the UI thread.</summary>
    public event Action? Changed;

    /// <summary>Shows what is set now. It handles its own failures.</summary>
    public async Task LoadAsync()
    {
        var read = ++_read;
        try
        {
            // Off the UI thread: a folder on a share that is gone answers late.
            var (set, problem) = await Task.Run(() =>
            {
                var folder = _setting.Read();
                return (folder, StableBuildRoot.Problem(folder ?? StableBuildRoot.Default));
            });
            if (read != _read)
            {
                return;
            }

            Folder = set ?? StableBuildRoot.Default;
            IsSet = set is not null;
            Problem = problem is null ? null : $"Stable builds go to {Folder}, {problem}. Choose a folder for this PC.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The stable builds folder could not be read");
        }
    }

    [RelayCommand]
    private async Task ChooseAsync()
    {
        if (_picker.Pick("Choose the folder for stable builds") is { } folder)
        {
            await SaveAsync(folder);
        }
    }

    [RelayCommand(CanExecute = nameof(IsSet))]
    private Task UseDefaultAsync() => SaveAsync(null);

    private async Task SaveAsync(string? folder)
    {
        try
        {
            await Task.Run(() => _setting.Write(folder));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The stable builds folder could not be saved");
            await LoadAsync();
            Problem = "The folder could not be saved. The log says why.";
            return;
        }

        await LoadAsync();
        Changed?.Invoke();
    }
}
