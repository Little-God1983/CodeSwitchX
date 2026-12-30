using System.ComponentModel;
using CodeSwitchX.UI.Yard;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeSwitchX.UI.Raven;

/// <summary>One entry of the list on Raven's panel: a project, by its number, or the Yard, number 0. The talk is one for all of them (#534): the list opens a project and shows its marks.</summary>
public sealed partial class RavenChat : ObservableObject
{
    private RavenChat(Guid? workspaceId, int number, string name)
    {
        WorkspaceId = workspaceId;
        Number = number;
        _name = name;
    }

    public static RavenChat Yard() => new(null, 0, "Yard");

    public static RavenChat Of(Guid workspaceId, int number, string name) => new(workspaceId, number, name);

    /// <summary>The project's workspace; null for the Yard.</summary>
    public Guid? WorkspaceId { get; }

    /// <summary>The project's number, 0 for the Yard.</summary>
    public int Number { get; }

    /// <summary>What the list shows on the number's dot: "3", "0".</summary>
    public string Tag => Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private string _name;

    /// <summary>The project's tile, whose <see cref="WorkspaceTileViewModel.IsWorking"/> it mirrors (#182). Null for the Yard.</summary>
    [ObservableProperty]
    private WorkspaceTileViewModel? _tile;

    /// <summary>Raven's brain answers a question (#182): the Yard's only, as it answers for every project.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(Status))]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private bool _isAnswering;

    /// <summary>A Claude chat of its window works, as its tile says (#182).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(Status))]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private bool _hasWorkingChat;

    /// <summary>Work goes on in it (#182): Raven answers there, or a Claude chat of its window works. A green dot on its number.</summary>
    public bool IsWorking => IsAnswering || HasWorkingChat;

    partial void OnTileChanged(WorkspaceTileViewModel? oldValue, WorkspaceTileViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnTilePropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnTilePropertyChanged;
        }

        HasWorkingChat = newValue?.IsWorking == true;
    }

    private void OnTilePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceTileViewModel.IsWorking))
        {
            HasWorkingChat = Tile?.IsWorking == true; // the tile it has, whatever raised it
        }
    }

    /// <summary>"3 ContentAutomatorX", "0 Yard": as the list names it.</summary>
    public string Label => $"{Number} {Name}";

    /// <summary>The user has it on screen: the list marks it.</summary>
    [ObservableProperty]
    private bool _isOnScreen;

    /// <summary>A card of it still waits for an answer: its number wears an outline until the card is answered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private bool _isWaiting;

    /// <summary>It waits, and the panel was not open since the card came: the outline blinks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private bool _isWaitingUnseen;

    /// <summary>A chat of it failed, and the user has neither opened the project since nor heard of it: a red mark.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private bool _hasFailed;

    /// <summary>A project can be muted (#153), the Yard cannot: Raven's own mute quiets everything.</summary>
    public bool CanMute => WorkspaceId is not null;

    /// <summary>Muted (#153, #534): nothing of it is said that the user did not ask for. News, cards and reports of it are only written. The panel remembers it by the project.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    [NotifyPropertyChangedFor(nameof(Tip))]
    [NotifyPropertyChangedFor(nameof(MuteText))]
    private bool _isMuted;

    /// <summary>The row's speaker and its menu: "Mute project", "Unmute project".</summary>
    public string MuteText => IsMuted ? "Unmute project" : "Mute project";

    [RelayCommand(CanExecute = nameof(CanMute))]
    private void ToggleMute() => IsMuted = !IsMuted;

    /// <summary>The marks in words, for the tooltip and screen readers: "waits for you, not seen yet, failed, muted"; "" for none.</summary>
    public string Status => string.Join(", ", new[]
    {
        IsWaitingUnseen ? "waits for you, not seen yet" : IsWaiting ? "waits for you" : null,
        IsWorking ? "working" : null,
        HasFailed ? "failed" : null,
        IsMuted ? "muted" : null,
    }.Where(s => s is not null));

    /// <summary>The list's tooltip: "3 ContentAutomatorX: waits for you, working"; the label alone with no marks.</summary>
    public string Tip => Status.Length == 0 ? Label : $"{Label}: {Status}";
}
