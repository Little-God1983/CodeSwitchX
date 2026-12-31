using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Data;
using CodeSwitchX.Ingest.ClaudeSettings;
using CodeSwitchX.Ingest.Hooks;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Voice;
using CodeSwitchX.Voice.Audio;
using CodeSwitchX.Voice.Speech;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LittleGod.Speech;
using LittleGod.Speech.Listening;
using LittleGod.Speech.Sidecar;
using LittleGod.Speech.Speaking;
using LittleGod.Speech.Whisper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Path = System.IO.Path;

namespace CodeSwitchX.UI.Settings;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ClaudeHookInstaller _installer;
    private readonly ISettingsStore _settings;
    private readonly PersistenceWriterOptions _writerOptions;
    private readonly BrainSettings _brain;
    private readonly SpeechSettings _speech;
    private readonly SpeechEngines _engines;
    private readonly IWhisperModelStore _whisper;
    private readonly ChatSettings _chats;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IPhone? _phone;
    private readonly IChatSounds? _sounds;
    private readonly SoundPicks _picks;
    private readonly SoundLibrary _library;
    private readonly ISoundFilePicker? _soundFiles;
    private readonly AudioLevels _levels;
    private readonly IdleCompactionSetting _idleCompactionSetting;
    private bool _loading;

    /// <summary>Set while the page shows what settings.json says, so showing it is not taken for a change to save (#450).</summary>
    private bool _showingIdleCompaction;

    /// <summary>
    /// Idle compaction saves queued or running (review of #450). While any is, the page is not shown from the file, which
    /// may not hold them yet. Interlocked: the count drops after an await, on the UI thread in the app, on a pool thread in tests.
    /// </summary>
    private int _idleCompactionSaves;

    /// <summary>The idle compaction writes, each behind the one before, on the pool only. Under <see cref="_saveGate"/>.</summary>
    private Task _idleCompactionWrites = Task.CompletedTask;

    /// <summary>
    /// A save of the run under way failed (review of #450): its message stays, and a save behind it that succeeds does not
    /// put "saved" over it, or the control that jumps back to the file would have no reason on screen. Read and set only
    /// where a save tells its outcome, which happens one save after another.
    /// </summary>
    private bool _idleCompactionSaveFailed;

    private readonly Lock _saveGate = new();
    private readonly Dictionary<string, Func<CancellationToken, Task>> _pendingSaves = [];
    private Task _drain = Task.CompletedTask;
    private bool _draining;

    [ObservableProperty] private string _relayExecutable;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HooksInPlace), nameof(HookHeading))]
    private HookInstallState _hookState;
    [ObservableProperty] private string _hookStatusText = string.Empty;
    [ObservableProperty] private string? _lastMessage;
    [ObservableProperty] private bool _storePayloads;
    [ObservableProperty] private long? _fiveHourBudgetTokens;

    /// <summary>The Yard's tile size as stored; the Yard owns it (see <see cref="Yard.YardViewModel.TileScale"/>).</summary>
    [ObservableProperty] private double _tileScale = 1;

    /// <summary>The Yard's font size as stored; the Yard owns it (see <see cref="Yard.YardViewModel.FontScale"/>).</summary>
    [ObservableProperty] private double _fontScale = 1;

    /// <summary>Whether the Raven panel is open or folded to its rail, as stored; the panel owns it (see <see cref="Raven.RavenPanelViewModel.IsOpen"/>).</summary>
    [ObservableProperty] private bool _ravenPanelOpen = true;

    /// <summary>The microphone Raven records from, as stored; the panel owns the choice and falls back when it is gone.</summary>
    [ObservableProperty] private MicrophoneDevice? _ravenMicrophone;

    /// <summary>The output Raven speaks on, as stored: the default picked in Settings; null follows the Windows default.</summary>
    [ObservableProperty] private SpeakerDevice? _ravenSpeaker;

    /// <summary>The model Raven's brain answers with; a change takes effect with the next question, which starts a new conversation.</summary>
    [ObservableProperty] private string _ravenBrainModel = BrainSettings.DefaultModel;

    /// <summary>
    /// The effort all of Raven's brains think at, or <see cref="ClaudeDefault"/> (#201); a change takes effect with the
    /// next question, which carries the conversation on.
    /// </summary>
    [ObservableProperty] private string _ravenEffort = ClaudeDefault;

    /// <summary>What a chat Raven starts runs with unless said otherwise: an alias name or model id, or <see cref="ClaudeDefault"/>.</summary>
    [ObservableProperty] private string _ravenChatModel = ClaudeDefault;

    /// <summary>The effort level such a chat runs at, or <see cref="ClaudeDefault"/>.</summary>
    [ObservableProperty] private string _ravenChatEffort = ClaudeDefault;

    /// <summary>The alias table as typed: one <c>Name = model id</c> a line.</summary>
    [ObservableProperty] private string _ravenModelAliases = ChatModels.FormatAliases(ChatModels.DefaultAliases);

    /// <summary>Whether Raven keeps its replies to itself, as stored; the panel owns it (see <see cref="Raven.RavenPanelViewModel.IsMuted"/>).</summary>
    [ObservableProperty] private bool _ravenMuted;

    /// <summary>Whether Raven tells what the chats did; off, its digest cards are only written. On by default.</summary>
    [ObservableProperty] private bool _ravenSpeakNews = true;

    /// <summary>Raven comes back to what waits for the user (#538).</summary>
    [ObservableProperty] private bool _ravenReminds = true;

    /// <summary>A reminder that was not reacted to is shown as a notification of Windows too (#540).</summary>
    [ObservableProperty] private bool _ravenShowsSign = true;

    /// <summary>The address of the ntfy topic the user's phone listens to (#540), as they wrote it; empty for no phone. As good as a password: not logged, and not told to Raven.</summary>
    [ObservableProperty] private string _ravenPhoneAddress = "";

    /// <summary>The phone is told which work waits, and not only how many (#540). Off by default: it leaves the PC.</summary>
    [ObservableProperty] private bool _ravenPhoneNames;

    /// <summary>What came of the last test, or what is wrong with the address; null for nothing.</summary>
    [ObservableProperty] private string? _phoneNote;

    /// <summary>Raven offers to close a chat all of whose work is merged (#539).</summary>
    [ObservableProperty] private bool _ravenOffersToClose = true;

    /// <summary>Whether Raven reads out what it is about to send and waits for a yes (#535); off, what the user ordered goes out at once. On by default.</summary>
    [ObservableProperty] private bool _ravenAskBeforeSending = true;

    /// <summary>The mic mode as stored ("PushToTalk", "OpenMic"); the panel owns it (see <see cref="Raven.RavenPanelViewModel.MicMode"/>).</summary>
    [ObservableProperty] private string _ravenMicMode = nameof(Raven.MicMode.PushToTalk);

    [ObservableProperty] private bool _ravenBargeIn = true;

    /// <summary>How long, in seconds, after Raven spoke or answered an Open mic turn needs no "Raven" before it (#217): one of
    /// <see cref="FollowUpChoices"/>, 0 for none.</summary>
    [ObservableProperty] private int _ravenFollowUpSeconds = Raven.RavenPanelViewModel.DefaultFollowUpSeconds;

    /// <summary>How long, in seconds, whatever Raven says on its own waits after it last spoke or made a sound (#152): one of <see cref="PauseChoices"/>.</summary>
    [ObservableProperty] private int _ravenPauseSeconds = (int)Raven.TrafficWatcher.DefaultPause.TotalSeconds;

    /// <summary>The windows whose Raven chat is muted (#153), by workspace id; the panel owns it, Settings stores it.</summary>
    [ObservableProperty] private IReadOnlyList<Guid> _ravenMutedWindows = [];

    /// <summary>How loud the chats' sounds play, 0..100 % (#305); the Sounds page's slider.</summary>
    [ObservableProperty] private int _ravenSoundVolume = DefaultSoundVolume;

    /// <summary>How loud Raven's voice plays, 0..100 % (#305): answers, news, the samples. Full is as before there was a slider.</summary>
    [ObservableProperty] private int _ravenVoiceVolume = DefaultVoiceVolume;

    public const int DefaultSoundVolume = AudioLevels.DefaultSoundsPercent, DefaultVoiceVolume = AudioLevels.DefaultVoicePercent;

    /// <summary>A slot with no sound (#306), as stored and as its picker holds it: a picker cannot select an item whose value is null.</summary>
    public const string NoSound = "none";

    /// <summary>A sound a slot's picker offers: a sound of the pool, or None.</summary>
    public sealed record SoundChoice(string Id, string Name);

    /// <summary>
    /// What each slot's picker offers: None, then the pool (#307: the user's sounds after the shipped ones). Kept in step item by
    /// item, never rebuilt: a picker whose item went away would write an empty pick back into its slot.
    /// </summary>
    public ObservableCollection<SoundChoice> SoundChoices { get; } = [];

    /// <summary>A sound of the user's as the Sounds page lists it: its name and how long it plays ("1.2 s").</summary>
    public sealed record UserSoundRow(string Id, string Name, string Length);

    /// <summary>The sounds the user added (#307), in the order they were added.</summary>
    public ObservableCollection<UserSoundRow> UserSounds { get; } = [];

    /// <summary>What the last sound added left to say: the 3 s notice, or why the file was refused; null for nothing.</summary>
    [ObservableProperty] private string? _soundNotice;

    /// <summary>The sound a chat makes when it starts working (#306): a shipped sound's id, or <see cref="NoSound"/>.</summary>
    [ObservableProperty] private string _ravenSoundStart = ShippedSounds.DefaultFor(SoundSlot.StartsWorking);

    /// <summary>The sound a chat makes when its turn ends (#306).</summary>
    [ObservableProperty] private string _ravenSoundFinish = ShippedSounds.DefaultFor(SoundSlot.Finishes);

    /// <summary>The sound a chat makes when it asks a question, or waits for the user without a card (#306).</summary>
    [ObservableProperty] private string _ravenSoundQuestion = ShippedSounds.DefaultFor(SoundSlot.AsksQuestion);

    /// <summary>The sound a chat makes when it asks permission (#306).</summary>
    [ObservableProperty] private string _ravenSoundPermission = ShippedSounds.DefaultFor(SoundSlot.AsksPermission);

    /// <summary>The sound a chat makes when its turn fails (#306).</summary>
    [ObservableProperty] private string _ravenSoundFail = ShippedSounds.DefaultFor(SoundSlot.Fails);

    /// <summary>The sound Raven makes when Open mic hears its name (#306): at once, past the queue.</summary>
    [ObservableProperty] private string _ravenSoundName = ShippedSounds.DefaultFor(SoundSlot.HearsName);

    /// <summary>How long, in minutes, a chat stays on its tile after its tab was closed (#164): one of <see cref="KeepClosedChoices"/>, 0 for not at all.</summary>
    [ObservableProperty] private int _yardKeepClosedMinutes;

    /// <summary>How long, in hours, a chat may be idle before its tile hides it (#164): one of <see cref="HideIdleChoices"/>, 0 for never.</summary>
    [ObservableProperty] private int _yardHideIdleHours;

    /// <summary>The most chat rows a tile shows (#295): one of <see cref="MaxChatsChoices"/>; the rest are a "+N more" line.</summary>
    [ObservableProperty] private int _yardMaxChats = Yard.YardViewModel.DefaultMaxChats;

    /// <summary>Where a project opens (#516): VS Code until the user picks the app's own view.</summary>
    [ObservableProperty] private Project.ProjectPlace _yardOpenProjectsIn;

    /// <summary>The projects the user gave a place of their own (#520), by workspace; every other opens as <see cref="YardOpenProjectsIn"/> says.</summary>
    [ObservableProperty] private IReadOnlyDictionary<Guid, Project.ProjectPlace> _yardProjectPlaces = new Dictionary<Guid, Project.ProjectPlace>();

    /// <summary>Where this project opens: in its own place, else as set for all.</summary>
    public Project.ProjectPlace PlaceOf(Guid workspaceId) => YardProjectPlaces.TryGetValue(workspaceId, out var own) ? own : YardOpenProjectsIn;

    /// <summary>Gives the project a place of its own, or takes it back with null.</summary>
    public void SetPlaceOf(Guid workspaceId, Project.ProjectPlace? place)
    {
        if ((YardProjectPlaces.TryGetValue(workspaceId, out var own) ? own : (Project.ProjectPlace?)null) == place)
        {
            return;
        }

        var places = YardProjectPlaces.ToDictionary();
        places.Remove(workspaceId);
        if (place is { } given)
        {
            places[workspaceId] = given;
        }

        YardProjectPlaces = places;
    }

    /// <summary>The places a project can open in, as the Yard page offers them.</summary>
    public IReadOnlyList<Project.ProjectPlaceChoice> ProjectPlaceChoices => Project.ProjectPlaceChoice.All;

    /// <summary>The most chats a tile can show, as the Yard page offers them.</summary>
    public IReadOnlyList<SettingChoice> MaxChatsChoices { get; } =
        [.. Yard.YardViewModel.MaxChatsChoices.Select(n => new SettingChoice(n, MaxChatsText(n)))];

    /// <summary>The times a closed chat can be kept for, as the Yard page offers them.</summary>
    public IReadOnlyList<SettingChoice> KeepClosedChoices { get; } =
        [.. Yard.YardViewModel.KeepClosedMinutesChoices.Select(m => new SettingChoice(m, KeepClosedText(m)))];

    /// <summary>The idle times after which a chat is hidden, as the Yard page offers them.</summary>
    public IReadOnlyList<SettingChoice> HideIdleChoices { get; } =
        [.. Yard.YardViewModel.HideIdleHoursChoices.Select(h => new SettingChoice(h, HideIdleText(h)))];

    public static string KeepClosedText(int minutes) => minutes == 0 ? "Off" : minutes == 1 ? "1 minute" : $"{minutes} minutes";

    public static string MaxChatsText(int chats) => $"{chats} chats";

    public static string HideIdleText(int hours) => hours == 0 ? "Never" : hours == 1 ? "1 hour" : $"{hours} hours";

    /// <summary>
    /// Whether Claude Code compacts a chat that went idle before its cache runs out (#450): its own <c>idleCompaction</c>,
    /// read from and written to its settings.json only; CodeSwitchX stores nothing of it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdleCompactionSizeEnabled))]
    private bool _idleCompaction = true;

    /// <summary>
    /// The chat size, in tokens, from which Claude Code compacts an idle chat (#450): one of <see cref="IdleCompactionChoices"/>,
    /// or 0, no selection, while the file holds a size the page cannot be sure how Claude Code reads.
    /// </summary>
    [ObservableProperty] private int _idleCompactionMinTokens = IdleCompactionSetting.DefaultMinTokens;

    /// <summary>The sizes the Yard page offers (#450): <see cref="IdleCompactionSizes"/>, and the file's own size, in order, when it is none of them.</summary>
    [ObservableProperty] private IReadOnlyList<SettingChoice> _idleCompactionChoices = IdleCompactionChoicesWith(IdleCompactionSetting.DefaultMinTokens);

    /// <summary>Why settings.json could not be read (#450); null when it could. The card is disabled meanwhile.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdleCompactionReadable))]
    [NotifyPropertyChangedFor(nameof(IdleCompactionSizeEnabled))]
    private string? _idleCompactionProblem;

    /// <summary>The idle compaction sizes the Yard page offers (#450).</summary>
    public static readonly IReadOnlyList<int> IdleCompactionSizes = [100_000, 150_000, 200_000, 300_000, 400_000];

    /// <summary>"200,000 tokens": invariant culture, whatever the Windows locale (#450).</summary>
    public static string TokensText(int tokens) => string.Create(CultureInfo.InvariantCulture, $"{tokens:N0} tokens");

    public bool IdleCompactionReadable => IdleCompactionProblem is null;

    /// <summary>The size matters only while the switch is on (#450).</summary>
    public bool IdleCompactionSizeEnabled => IdleCompactionReadable && IdleCompaction;

    /// <summary>Done once every idle compaction change so far is written, or failed (#450); it never faults. For tests.</summary>
    internal Task IdleCompactionSaved { get; private set; } = Task.CompletedTask;

    /// <summary>The listed sizes, and <paramref name="minTokens"/> among them when it is none; null adds nothing.</summary>
    private static IReadOnlyList<SettingChoice> IdleCompactionChoicesWith(int? minTokens) =>
        [.. IdleCompactionSizes.Concat(minTokens is { } own ? [own] : []).Distinct().Order().Select(t => new SettingChoice(t, TokensText(t)))];

    /// <summary>
    /// The sidebar shows only the pages' icons, so a narrow window keeps room for the page (#162); the shell sets it from
    /// the window's width.
    /// </summary>
    [ObservableProperty] private bool _isSidebarFolded;

    /// <summary>The search put aside while the sidebar is folded, given back as it unfolds.</summary>
    private string _searchBeforeFold = "";

    /// <summary>
    /// Folded, the search box is gone: a search left in it would filter the pages with no way to see or clear it. It is put
    /// aside, and back as the sidebar unfolds, so a window that is narrow only for a moment does not lose it; but only
    /// while it still finds the page shown, so it never takes the user off a page they picked meanwhile.
    /// </summary>
    partial void OnIsSidebarFoldedChanged(bool value)
    {
        if (value)
        {
            _searchBeforeFold = Search;
            Search = "";
        }
        else
        {
            if (SelectedPage.Matches(_searchBeforeFold))
            {
                Search = _searchBeforeFold;
            }

            _searchBeforeFold = "";
        }
    }

    /// <summary>The pauses between messages the Voice page offers, in seconds.</summary>
    public IReadOnlyList<int> PauseChoices => Raven.TrafficWatcher.PauseChoices;

    public IReadOnlyList<int> FollowUpChoices => Raven.RavenPanelViewModel.FollowUpChoices;

    /// <summary>The engine Raven speaks with: a name of <see cref="SpeechEngine"/>, or <see cref="NoEngine"/> (Raven only writes).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQwen), nameof(IsKokoro))]
    private string _ravenVoiceEngine = NoEngine;

    /// <summary>Qwen3-TTS's preset voice: an id of Qwen3-TTS's voices (<see cref="SpeechSettings.VoicesOf"/>).</summary>
    [ObservableProperty] private string _ravenQwenVoice = SpeechSettings.DefaultQwenVoice;

    /// <summary>Kokoro's voice: an id of Kokoro's voices (<see cref="SpeechSettings.VoicesOf"/>).</summary>
    [ObservableProperty] private string _ravenKokoroVoice = SpeechSettings.DefaultKokoroVoice;

    /// <summary>The Qwen3-TTS model Raven speaks with; a change restarts the voice.</summary>
    [ObservableProperty] private SpeechModel _ravenVoiceModel = SpeechModel.Small;

    /// <summary>Whether Settings → Voice opened once by itself on the first run: then only the user opens it. The key keeps its older name.</summary>
    [ObservableProperty] private bool _ravenVoiceSetupShown;

    /// <summary>The Whisper model dictation uses; a change frees the one loaded and loads this one.</summary>
    [ObservableProperty] private WhisperModel _ravenWhisperModel = WhisperModel.LargeV3Turbo;

    /// <summary>
    /// The Whisper models the Listening page offers, and Raven's settings name. The package knows ten (#328); these four
    /// are the ones the app offered before it, and stay its choice.
    /// </summary>
    public static readonly IReadOnlyList<WhisperModel> OfferedWhisperModels =
        [WhisperModel.TinyEnglish, WhisperModel.BaseEnglish, WhisperModel.SmallEnglish, WhisperModel.LargeV3Turbo];

    /// <summary>The page shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Page), nameof(ListedPage))]
    private SettingsPageItem _selectedPage = SettingsPageItem.All[0];

    /// <summary>What the sidebar's search box holds: it lists the pages with a setting of that name.</summary>
    [ObservableProperty] private string _search = "";

    /// <summary>What <see cref="RavenVoiceEngine"/> holds when no engine is picked.</summary>
    public const string NoEngine = "None";

    /// <summary>What the model and effort boxes show for "leave it to Claude Code"; stored as blank.</summary>
    public const string ClaudeDefault = "default";

    public SettingsViewModel(ClaudeHookInstaller installer, ISettingsStore settings, PersistenceWriterOptions writerOptions, BrainSettings brain,
        ChatSettings chats, SpeechSettings speech, SpeechEngines engines, IWhisperModelStore whisper, VoiceStatusViewModel voice, AppPaths paths,
        ClaudeCodePaths claude, IVoiceSamples samples, IUiDispatcher ui, ILogger<SettingsViewModel> logger, ChatHotkeys? shortcuts = null,
        IChatSounds? sounds = null, AudioLevels? levels = null, SoundPicks? picks = null, SoundLibrary? library = null,
        ISoundFilePicker? soundFiles = null, GitHubPageViewModel? gitHub = null, IdleCompactionSetting? idleCompaction = null,
        StableBuildsFolderViewModel? stableBuilds = null, ChatHostViewModel? chatHost = null, IPhone? phone = null)
    {
        _phone = phone;
        ChatHost = chatHost;
        GitHub = gitHub;
        StableBuilds = stableBuilds;
        _sounds = sounds;
        _library = library ?? new SoundLibrary(null);
        _picks = picks ?? new SoundPicks(_library);
        _soundFiles = soundFiles;
        ShowSounds();
        _library.Changed += (_, _) => ShowSounds();
        _levels = levels ?? new AudioLevels();
        ShowLevels();
        Shortcuts = shortcuts ?? new ChatHotkeys(settings);
        _installer = installer;
        _settings = settings;
        _writerOptions = writerOptions;
        _brain = brain;
        _chats = chats;
        _speech = speech;
        _engines = engines;
        _whisper = whisper;
        _ui = ui;
        Voice = voice;
        _logger = logger;
        DataFolder = paths.Root;
        LogsFolder = paths.LogsDirectory;
        SettingsFile = claude.SettingsFile;
        _idleCompactionSetting = idleCompaction ?? new IdleCompactionSetting(claude, NullLogger<IdleCompactionSetting>.Instance);
        _relayExecutable = DefaultRelayExecutable;
        Pages = [.. SettingsPageItem.All];
        WhisperRows =
        [
            new(OfferedWhisperModels[0], "English only, the fastest", "78 MB", DownloadWhisperAsync),
            new(OfferedWhisperModels[1], "English only", "148 MB", DownloadWhisperAsync),
            new(OfferedWhisperModels[2], "English only, more accurate", "488 MB", DownloadWhisperAsync),
            new(OfferedWhisperModels[3], "Any language, the most accurate", "1.6 GB", DownloadWhisperAsync),
        ];
        Aliases = [];
        ShowAliases();
        VoicePage = new VoicePageViewModel(this, engines, voice, samples, logger);
        Voice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(VoiceStatusViewModel.Listening) or nameof(VoiceStatusViewModel.ListeningState))
            {
                ShowWhisperRows();
            }
        };
        _whisper.DownloadChanged += (_, _) => _ui.Post(ShowWhisperRows);
        ShowWhisperRows();
    }

    /// <summary>The Voice page: engine cards, voices and samples.</summary>
    public VoicePageViewModel VoicePage { get; }

    /// <summary>The GitHub page: each account's browser.</summary>
    public GitHubPageViewModel? GitHub { get; }

    /// <summary>The Yard page's folder for stable builds (#478).</summary>
    public StableBuildsFolderViewModel? StableBuilds { get; }

    public ChatHostViewModel? ChatHost { get; }

    /// <summary>The GitHub page reads the accounts each time it is opened, so a new login shows up by itself.</summary>
    partial void OnSelectedPageChanged(SettingsPageItem value)
    {
        if (value.Page == SettingsPage.GitHub)
        {
            ReadGitHubAccounts();
        }
    }

    private void ReadGitHubAccounts() => _ = GitHub?.RefreshAsync(CancellationToken.None);

    /// <summary>The pages the sidebar lists: those the search finds.</summary>
    public ObservableCollection<SettingsPageItem> Pages { get; }

    /// <summary>The page shown, for the view to pick its content by.</summary>
    public SettingsPage Page => SelectedPage.Page;

    /// <summary>
    /// The sidebar's selection. A page the search hides leaves the list with none, and the list clears its selection:
    /// the page shown stays (<see cref="SelectedPage"/>).
    /// </summary>
    public SettingsPageItem? ListedPage
    {
        get => Pages.Contains(SelectedPage) ? SelectedPage : null;
        set
        {
            if (value is not null)
            {
                SelectedPage = value;
            }
        }
    }

    /// <summary>Shows <paramref name="page"/>, with every page listed again.</summary>
    public void OpenPage(SettingsPage page)
    {
        Search = "";
        _searchBeforeFold = "";
        SelectedPage = SettingsPageItem.All.First(p => p.Page == page);
    }

    /// <summary>Settings closed: a sample still playing stops, and the welcome line has had its turn.</summary>
    public void Closed()
    {
        VoicePage.StopSample();
        VoicePage.ShowWelcome = false;
    }

    partial void OnSearchChanged(string value)
    {
        var found = SettingsPageItem.All.Where(p => p.Matches(value)).ToList();
        Pages.Clear();
        foreach (var page in found)
        {
            Pages.Add(page);
        }

        // The page shown stays while the search finds it, or finds nothing; else the first page found shows.
        if (found.Count > 0 && !found.Contains(SelectedPage))
        {
            SelectedPage = found[0];
        }

        OnPropertyChanged(nameof(ListedPage));
    }

    /// <summary>The speech-to-text models, each with its size, state and Download.</summary>
    public IReadOnlyList<SpeechToTextRow> WhisperRows { get; }

    private void ShowWhisperRows()
    {
        var downloads = _whisper.Downloads;
        foreach (var row in WhisperRows)
        {
            row.Show(downloads.FirstOrDefault(d => d.Model == row.Model), _whisper.IsPresentOf(row.Model),
                row.Model == RavenWhisperModel && Voice.ListeningState is not (null or WhisperState.NotDownloaded or WhisperState.Downloading)
                    ? Voice.Listening
                    : null);
        }
    }

    /// <summary>The model names table, a row a name; rows not filled in yet stay here and are left out of what is stored.</summary>
    public ObservableCollection<AliasRow> Aliases { get; }

    /// <summary>Set while the table writes <see cref="RavenModelAliases"/>: the table is not built again from it.</summary>
    private bool _writingAliases;

    /// <summary>No row of the table counts: the default names apply, and a line under the table says so.</summary>
    [ObservableProperty] private bool _aliasesFallBack;

    /// <summary>The line under a table with no name that counts.</summary>
    public static string AliasesFallBackText { get; } =
        $"No name in the table counts, so the default names apply: {string.Join(", ", ChatModels.DefaultAliases.Select(a => a.Name))}.";

    private void ShowAliases()
    {
        Aliases.Clear();
        foreach (var alias in ChatModels.ParseAliases(RavenModelAliases))
        {
            Aliases.Add(NewAliasRow(alias.Name, alias.Id));
        }

        ShowAliasProblems();
    }

    /// <summary>
    /// Each row the parser leaves out says why, and a table with none that counts says the default names apply: the
    /// table shows what Raven goes by, not only what was typed.
    /// </summary>
    private IReadOnlyList<ModelAlias> ShowAliasProblems()
    {
        var problems = ChatModels.RowProblems([.. Aliases.Select(a => new ModelAlias(a.Name, a.Id))]);
        var counted = new List<ModelAlias>();
        for (var i = 0; i < Aliases.Count; i++)
        {
            Aliases[i].Problem = problems[i];
            if (problems[i] is null && !string.IsNullOrWhiteSpace(Aliases[i].Name))
            {
                counted.Add(new ModelAlias(Aliases[i].Name.Trim(), Aliases[i].Id.Trim()));
            }
        }

        AliasesFallBack = counted.Count == 0;
        return counted;
    }

    private AliasRow NewAliasRow(string name, string id) => new(name, id, _ => WriteAliases(), row =>
    {
        Aliases.Remove(row);
        WriteAliases();
    });

    private void WriteAliases()
    {
        _writingAliases = true;
        try
        {
            RavenModelAliases = ChatModels.FormatAliases(ShowAliasProblems());
        }
        finally
        {
            _writingAliases = false;
        }
    }

    /// <summary>A blank row at the end of the table, to type a name and its model id into.</summary>
    [RelayCommand]
    private void AddAlias() => Aliases.Add(NewAliasRow("", ""));

    /// <summary>Installed, partly or with old entries: the card offers Reinstall and Remove; else Install.</summary>
    public bool HooksInPlace => HookState is HookInstallState.Installed or HookInstallState.Partial or HookInstallState.Outdated;

    public string HookHeading => HookState switch
    {
        HookInstallState.Installed => "Hooks installed",
        HookInstallState.Partial or HookInstallState.Outdated => "Hooks need an update",
        HookInstallState.Unreadable => "Hooks unknown",
        _ => "Hooks not installed",
    };

    public static string DefaultRelayExecutable => Path.Combine(AppContext.BaseDirectory, "relay", "csx-hook.exe");

    /// <summary>The hotkeys that switch Raven's chat, on the Shortcuts page.</summary>
    public ChatHotkeys Shortcuts { get; }

    public string DataFolder { get; }
    public string LogsFolder { get; }
    public string SettingsFile { get; }
    public event Action<long?>? BudgetChanged;
    public event Action? CloseRequested;

    public async Task LoadAsync(CancellationToken ct)
    {
        _loading = true;
        try
        {
            // The startup coordinator read the stored choice into the writer before the first hook event; the view shows
            // the writer's flag rather than reading the row again, which could disagree with what the writer does.
            TileScale = await LoadOrDefaultAsync<double?>(SettingKeys.TileScale, "the tile size", ct) ?? 1;
            // Before #295 the tile size zoomed the text too: until a font size is stored, the text keeps the size it had.
            FontScale = await LoadOrDefaultAsync<double?>(SettingKeys.FontScale, "the tiles' font size", ct) ?? TileScale;
            RavenPanelOpen = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenPanelOpen, "the Raven panel state", ct) ?? true;
            RavenMicrophone = await LoadOrDefaultAsync<MicrophoneDevice>(SettingKeys.RavenMicrophone, "the Raven microphone", ct);
            RavenSpeaker = await LoadOrDefaultAsync<SpeakerDevice>(SettingKeys.RavenSpeaker, "the Raven output", ct);
            RavenBrainModel = await LoadOrDefaultAsync<string>(SettingKeys.RavenBrainModel, "the Raven brain model", ct) is { Length: > 0 } model
                ? model
                : BrainSettings.DefaultModel;
            await MoveModelsOnceAsync(ct);
            RavenEffort = OrDefault(ChatModels.ResolveEffort(await LoadOrDefaultAsync<string>(SettingKeys.RavenEffort, "Raven's effort", ct)));
            RavenModelAliases = await LoadOrDefaultAsync<string>(SettingKeys.RavenModelAliases, "the model aliases", ct) is { Length: > 0 } aliases
                ? aliases
                : ChatModels.FormatAliases(ChatModels.DefaultAliases);
            RavenChatModel = OrDefault(await LoadOrDefaultAsync<string>(SettingKeys.RavenChatModel, "the chat model", ct));
            RavenChatEffort = OrDefault(await LoadOrDefaultAsync<string>(SettingKeys.RavenChatEffort, "the chat effort", ct));
            RavenMuted = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenMuted, "whether Raven is muted", ct) ?? false;
            RavenSpeakNews = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenSpeakNews, "whether Raven speaks chat news", ct) ?? true;
            RavenReminds = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenReminds, "whether Raven reminds of what waits", ct) ?? true;
            RavenShowsSign = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenShowsSign, "whether reminders are shown on the screen", ct) ?? true;
            RavenPhoneAddress = await LoadOrDefaultAsync<string>(SettingKeys.RavenPhoneAddress, "the phone's address", ct) ?? "";
            RavenPhoneNames = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenPhoneNames, "whether the phone is told what waits", ct) ?? false;
            RavenOffersToClose = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenOffersToClose, "whether Raven offers to close what is done", ct) ?? true;
            RavenAskBeforeSending = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenAskBeforeSending, "whether Raven asks before it sends", ct) ?? true;
            RavenMicMode = await LoadOrDefaultAsync<string?>(SettingKeys.RavenMicMode, "Raven's mic mode", ct) ?? nameof(Raven.MicMode.PushToTalk);
            RavenBargeIn = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenBargeIn, "whether talking over Raven stops it", ct) ?? true;
            RavenFollowUpSeconds = await LoadOrDefaultAsync<int?>(SettingKeys.RavenFollowUpSeconds, "Open mic's follow-up", ct) is { } followUp
                && FollowUpChoices.Contains(followUp) ? followUp : Raven.RavenPanelViewModel.DefaultFollowUpSeconds;
            RavenMutedWindows = await LoadOrDefaultAsync<List<Guid>>(SettingKeys.RavenMutedWindows, "the muted Raven chats", ct) ?? [];
            RavenPauseSeconds = await LoadOrDefaultAsync<int?>(SettingKeys.RavenPauseSeconds, "the pause between messages", ct) is { } pause
                && PauseChoices.Contains(pause) ? pause : (int)Raven.TrafficWatcher.DefaultPause.TotalSeconds;
            YardKeepClosedMinutes = await LoadOrDefaultAsync<int?>(SettingKeys.YardKeepClosedMinutes, "how long a closed chat is kept", ct) is { } keep
                && Yard.YardViewModel.KeepClosedMinutesChoices.Contains(keep) ? keep : 0;
            YardHideIdleHours = await LoadOrDefaultAsync<int?>(SettingKeys.YardHideIdleHours, "when an idle chat is hidden", ct) is { } hide
                && Yard.YardViewModel.HideIdleHoursChoices.Contains(hide) ? hide : 0;
            YardOpenProjectsIn = await LoadOrDefaultAsync<string?>(SettingKeys.YardOpenProjectsIn, "where projects open", ct) == nameof(Project.ProjectPlace.CodeSwitchX)
                ? Project.ProjectPlace.CodeSwitchX : Project.ProjectPlace.VsCode;
            YardProjectPlaces = PlacesOf(await LoadOrDefaultAsync<Dictionary<Guid, string>>(SettingKeys.YardProjectPlaces, "where single projects open", ct));
            YardMaxChats = await LoadOrDefaultAsync<int?>(SettingKeys.YardMaxChats, "the most chats on a tile", ct) is { } most
                && Yard.YardViewModel.MaxChatsChoices.Contains(most) ? most : Yard.YardViewModel.DefaultMaxChats;
            RavenSoundVolume = await LoadOrDefaultAsync<int?>(SettingKeys.RavenSoundVolume, "the sounds' volume", ct) is { } sounds and >= 0 and <= 100
                ? sounds : DefaultSoundVolume;
            RavenVoiceVolume = await LoadOrDefaultAsync<int?>(SettingKeys.RavenVoiceVolume, "the voice's volume", ct) is { } voiceVolume and >= 0 and <= 100
                ? voiceVolume : DefaultVoiceVolume;
            RavenSoundStart = await LoadSoundAsync(SettingKeys.RavenSoundStart, SoundSlot.StartsWorking, ct);
            RavenSoundFinish = await LoadSoundAsync(SettingKeys.RavenSoundFinish, SoundSlot.Finishes, ct);
            RavenSoundQuestion = await LoadSoundAsync(SettingKeys.RavenSoundQuestion, SoundSlot.AsksQuestion, ct);
            RavenSoundPermission = await LoadSoundAsync(SettingKeys.RavenSoundPermission, SoundSlot.AsksPermission, ct);
            RavenSoundFail = await LoadSoundAsync(SettingKeys.RavenSoundFail, SoundSlot.Fails, ct);
            RavenSoundName = await LoadSoundAsync(SettingKeys.RavenSoundName, SoundSlot.HearsName, ct);
            _speech.QwenVoice = await LoadOrDefaultAsync<string>(SettingKeys.RavenVoice, "Raven's voice", ct) ?? SpeechSettings.DefaultQwenVoice;
            RavenQwenVoice = _speech.QwenVoice; // the setter keeps a known voice, or the default
            _speech.KokoroVoice = await LoadOrDefaultAsync<string>(SettingKeys.RavenKokoroVoice, "Raven's Kokoro voice", ct) ?? SpeechSettings.DefaultKokoroVoice;
            RavenKokoroVoice = _speech.KokoroVoice;
            RavenVoiceModel = await LoadOrDefaultAsync<SpeechModel?>(SettingKeys.RavenVoiceModel, "Raven's voice model", ct) is { } speechModel
                && Enum.IsDefined(speechModel)
                ? speechModel
                : SpeechModel.Small;
            RavenVoiceSetupShown = await LoadOrDefaultAsync<bool?>(SettingKeys.RavenVoiceSetupShown, "whether the voice setup was shown", ct) ?? false;
            // Never picked: Qwen3-TTS for whoever has it installed already (it was the only engine), else none until the
            // first run picks. Not stored, so it is looked at again until a pick is.
            RavenVoiceEngine = await LoadOrDefaultAsync<string>(SettingKeys.RavenVoiceEngine, "Raven's voice engine", ct) is { Length: > 0 } engine
                ? (Enum.TryParse<SpeechEngine>(engine, out var known) ? known.ToString() : NoEngine)
                : await Task.Run(() => _engines.IsInstalled(SpeechSettings.KeyOf(SpeechEngine.Qwen)), ct) ? nameof(SpeechEngine.Qwen) : NoEngine;
            RavenWhisperModel = await LoadOrDefaultAsync<WhisperModel?>(SettingKeys.RavenWhisperModel, "the speech-to-text model", ct) is { } whisperModel
                && Enum.IsDefined(whisperModel)
                ? whisperModel
                : WhisperModel.LargeV3Turbo;
            StorePayloads = _writerOptions.StorePayloads;
            FiveHourBudgetTokens = await _settings.GetAsync<long?>(SettingKeys.FiveHourBudgetTokens, ct);
            RelayExecutable = await _settings.GetAsync<string>(SettingKeys.RelayExecutable, ct) ?? DefaultRelayExecutable;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading settings failed");
            LastMessage = ex.Message;
        }
        finally
        {
            _loading = false;
        }

        // Outside the reads above: one of them failing must not leave the defaults in place of the stored chords, which
        // the next change would then save over. It never throws.
        await Shortcuts.LoadAsync(ct);
        Refresh();
    }

    public void Refresh()
    {
        if (Page == SettingsPage.GitHub)
        {
            ReadGitHubAccounts(); // Settings shown again on the page it was left on
        }

        ShowSounds(); // a sound's file deleted outside the app since is gone from the page
        var status = _installer.GetStatus(RelayExecutable);
        HookState = status.State;
        HookStatusText = status.State switch
        {
            HookInstallState.Installed => $"Installed ({status.InstalledEvents.Count} of {ClaudeHookInstaller.Events.Length} events)",
            HookInstallState.Partial => $"Partial: missing {string.Join(", ", status.MissingEvents)}. Install again to add {(status.MissingEvents.Count == 1 ? "it" : "them")}.",
            HookInstallState.Outdated => "Installed, but the entries are out of date (an older path or form, or none yet for chats' questions). Install again to update them.",
            HookInstallState.Unreadable => $"Unknown: {status.Problem}",
            _ => "Not installed. Tile states fall back to transcript inference.",
        };
        ShowIdleCompaction();
        _ = StableBuilds?.LoadAsync(); // off the UI thread, and it handles its own failures
    }

    /// <summary>
    /// What settings.json says now (#450), read on the calling thread as the hook status is. Unreadable, the card is disabled
    /// and keeps what it showed; nothing is written until the user changes something. Not while a save is queued or running:
    /// the last of them shows the file once it is done (review of #450).
    /// </summary>
    private void ShowIdleCompaction()
    {
        if (Volatile.Read(ref _idleCompactionSaves) > 0)
        {
            return;
        }

        _showingIdleCompaction = true;
        try
        {
            var value = _idleCompactionSetting.Read();
            var choices = IdleCompactionChoicesWith(value.MinTokens);
            // The same sizes keep the list: a picker whose items are replaced under it drops its selection for a moment.
            if (!choices.Select(c => c.Value).SequenceEqual(IdleCompactionChoices.Select(c => c.Value)))
            {
                IdleCompactionChoices = choices;
            }

            IdleCompaction = value.Enabled;
            // A size the page cannot be sure of is no selection: 0 matches no choice (review of #450).
            IdleCompactionMinTokens = value.MinTokens ?? 0;
            IdleCompactionProblem = null;
        }
        catch (ClaudeSettingsException ex)
        {
            IdleCompactionProblem = ex.Message;
        }
        finally
        {
            _showingIdleCompaction = false;
        }
    }

    /// <summary>Off the UI thread: the installer retries the file replace for about half a second while another process holds settings.json.</summary>
    [RelayCommand]
    private async Task InstallHooksAsync()
    {
        var relay = RelayExecutable;
        try
        {
            var result = await Task.Run(() => _installer.Install(relay));
            LastMessage = result.Changed
                ? $"Hooks written to {SettingsFile}" + (result.BackupFile is null ? string.Empty : $" (backup: {Path.GetFileName(result.BackupFile)})")
                : "Hooks were already up to date.";
        }
        catch (HookInstallException ex)
        {
            LastMessage = ex.Message;
        }

        Refresh();
    }

    [RelayCommand]
    private async Task RemoveHooksAsync()
    {
        try
        {
            var result = await Task.Run(_installer.Uninstall);
            LastMessage = result.Changed ? "CodeSwitchX hooks removed." : "No CodeSwitchX hooks were present.";
        }
        catch (HookInstallException ex)
        {
            LastMessage = ex.Message;
        }

        Refresh();
    }

    [RelayCommand]
    private void OpenDataFolder() => OpenFolder(DataFolder);

    [RelayCommand]
    private void OpenLogsFolder() => OpenFolder(LogsFolder);

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    partial void OnStorePayloadsChanged(bool value)
    {
        _writerOptions.StorePayloads = value;
        Persist(SettingKeys.StorePayloads, value);
    }

    partial void OnFiveHourBudgetTokensChanged(long? value)
    {
        Persist(SettingKeys.FiveHourBudgetTokens, value);
        BudgetChanged?.Invoke(value);
    }

    /// <summary>A drag of the slider changes the value many times; the save queue keeps only the latest.</summary>
    partial void OnTileScaleChanged(double value) => Persist(SettingKeys.TileScale, value);

    partial void OnFontScaleChanged(double value) => Persist(SettingKeys.FontScale, value);

    /// <summary>
    /// In a try of its own: a stored value of the wrong shape (edited by hand) reads as missing, without a message in the
    /// Settings view and without losing the settings read after it.
    /// </summary>
    private async Task<T?> LoadOrDefaultAsync<T>(string key, string what, CancellationToken ct)
    {
        try
        {
            return await _settings.GetAsync<T>(key, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Reading {Setting} failed; its default applies", what);
            return default;
        }
    }

    /// <summary>
    /// The default of both of Raven's models until #487. An earlier change of the default stored it as if the user had picked it, so
    /// another default alone would not reach whoever has it stored.
    /// </summary>
    private const string OldDefaultModel = "claude-haiku-5-5";

    /// <summary>
    /// Moves a model just loaded that is the old default to the new one, once (#487): one the user sets afterwards stays, the old
    /// default too. Saved here and not on the queue, which takes nothing while the settings load: the models first and the mark last,
    /// so a move the app's end or a failed save cuts short is made again at the next start. Until then the new default is in use all
    /// the same. When the mark cannot be read nothing moves: the user may have set the small model since. Until the mark is stored, a model
    /// the user sets stores it (<see cref="EndMove"/>).
    /// </summary>
    private async Task MoveModelsOnceAsync(CancellationToken ct)
    {
        _moveOpen = true;
        try
        {
            if (await _settings.GetAsync<bool?>(SettingKeys.RavenModelsMoved, ct) == true)
            {
                _moveOpen = false;
                return;
            }

            if (RavenBrainModel == OldDefaultModel)
            {
                RavenBrainModel = BrainSettings.DefaultModel;
                await _settings.SetAsync(SettingKeys.RavenBrainModel, RavenBrainModel, ct);
                _logger.LogInformation("{Key} moved from {Old}, the default before, to {Model}", SettingKeys.RavenBrainModel, OldDefaultModel, RavenBrainModel);
            }

            await _settings.SetAsync(SettingKeys.RavenModelsMoved, true, ct);
            _moveOpen = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Moving Raven's model to the new default for good failed; it is tried again at the next start");
        }
    }

    /// <summary>This start did not store that the model was moved (<see cref="MoveModelsOnceAsync"/>): the next one would move them again.</summary>
    private bool _moveOpen;

    /// <summary>
    /// The user has set the model: moved again at the next start, a small one they picked would be taken from them. So a move this
    /// start left open is over: the model is stored as it is, and the mark after it.
    /// </summary>
    private void EndMove()
    {
        if (!_moveOpen)
        {
            return;
        }

        var model = RavenBrainModel;
        Persist(SettingKeys.RavenModelsMoved, async ct =>
        {
            await _settings.SetAsync(SettingKeys.RavenBrainModel, model, ct).ConfigureAwait(false);
            await _settings.SetAsync(SettingKeys.RavenModelsMoved, true, ct).ConfigureAwait(false);
        });
    }

    partial void OnRavenPanelOpenChanged(bool value) => Persist(SettingKeys.RavenPanelOpen, value);

    partial void OnRavenMicrophoneChanged(MicrophoneDevice? value) => Persist(SettingKeys.RavenMicrophone, value);

    partial void OnRavenSpeakerChanged(SpeakerDevice? value) => Persist(SettingKeys.RavenSpeaker, value);

    partial void OnRavenMutedChanged(bool value) => Persist(SettingKeys.RavenMuted, value);

    partial void OnRavenSpeakNewsChanged(bool value) => Persist(SettingKeys.RavenSpeakNews, value);

    partial void OnRavenRemindsChanged(bool value) => Persist(SettingKeys.RavenReminds, value);

    partial void OnRavenShowsSignChanged(bool value) => Persist(SettingKeys.RavenShowsSign, value);

    partial void OnRavenPhoneAddressChanged(string value)
    {
        PhoneNote = value.Trim().Length > 0 && NtfyPhone.AddressOf(value) is null ? "This is no address of an ntfy topic. It looks like https://ntfy.sh/your-topic. Nothing is sent." : null;
        Persist(SettingKeys.RavenPhoneAddress, value);
    }

    partial void OnRavenPhoneNamesChanged(bool value) => Persist(SettingKeys.RavenPhoneNames, value);

    private bool CanTestPhone() => _phone is not null;

    /// <summary>Sends a line to the phone now, and says what came of it. Without an address too: the box hands over what was typed only as it is left, which the click on the button does.</summary>
    [RelayCommand(CanExecute = nameof(CanTestPhone))]
    private async Task TestPhoneAsync()
    {
        if (_phone is not { } phone || NtfyPhone.AddressOf(RavenPhoneAddress) is not { } address)
        {
            if (RavenPhoneAddress.Trim().Length == 0)
            {
                PhoneNote = "Write the address of your ntfy topic first.";
            }

            return; // what is wrong with one that is none is said already
        }

        PhoneNote = "Sending…";
        var failed = await phone.SendAsync(address, "A test: this is how Raven reaches you.", CancellationToken.None);
        PhoneNote = failed is null ? "Sent. If nothing shows up on your phone, check that it listens to this very topic." : $"Not sent. {failed}";
    }

    partial void OnRavenOffersToCloseChanged(bool value) => Persist(SettingKeys.RavenOffersToClose, value);

    partial void OnRavenAskBeforeSendingChanged(bool value) => Persist(SettingKeys.RavenAskBeforeSending, value);

    partial void OnRavenMicModeChanged(string value) => Persist(SettingKeys.RavenMicMode, value);

    partial void OnRavenBargeInChanged(bool value) => Persist(SettingKeys.RavenBargeIn, value);

    partial void OnRavenFollowUpSecondsChanged(int value) => Persist(SettingKeys.RavenFollowUpSeconds, value);

    partial void OnRavenPauseSecondsChanged(int value) => Persist(SettingKeys.RavenPauseSeconds, value);

    partial void OnRavenSoundVolumeChanged(int value)
    {
        ShowLevels();
        Persist(SettingKeys.RavenSoundVolume, value);
    }

    partial void OnRavenVoiceVolumeChanged(int value)
    {
        ShowLevels();
        Persist(SettingKeys.RavenVoiceVolume, value);
    }

    /// <summary>The audio plays at the sliders' levels, from the first moment: what plays meanwhile is heard at once.</summary>
    private void ShowLevels()
    {
        _levels.Sounds = AudioLevels.GainOf(RavenSoundVolume);
        _levels.Voice = AudioLevels.GainOf(RavenVoiceVolume);
    }

    /// <summary>Letting go of the sounds' slider plays the finished sound, or the old chime with none, at the level just set.</summary>
    [RelayCommand]
    private void PlaySoundLevel() => Play(_picks.For(SoundSlot.Finishes) ?? "two-tones");

    /// <summary>A slot's play button: its sound as picked, nothing for None.</summary>
    [RelayCommand]
    private void PlaySlotSound(SoundSlot slot)
    {
        if (_picks.For(slot) is { } sound)
        {
            Play(sound);
        }
    }

    private CancellationTokenSource? _playing;

    /// <summary>Plays a sound of the page, stopping the one it played before: buttons pressed in a row are not heard over each other.</summary>
    private void Play(string sound)
    {
        _playing?.Cancel();
        _playing = new CancellationTokenSource();
        _ = _sounds?.PlayAsync(sound, _playing.Token);
    }

    /// <summary>"Add sound…": the file picked is copied into the pool; a long one is noted, one that is no sound refused (#307).</summary>
    [RelayCommand]
    private void AddSound()
    {
        if (_soundFiles?.Pick() is not { } file)
        {
            return;
        }

        try
        {
            SoundNotice = _library.Add(file).Notice;
        }
        catch (SoundImportException ex)
        {
            SoundNotice = $"This file can't be used as a sound: {ex.Message}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SoundNotice = $"This file can't be used as a sound: it could not be copied ({ex.Message.TrimEnd('.')}).";
        }
    }

    /// <summary>A sound of the user's, played from its row.</summary>
    [RelayCommand]
    private void PlayUserSound(string id) => Play(id);

    /// <summary>Removes a sound of the user's; the slots that used it go back to their defaults. One that cannot be removed says why.</summary>
    [RelayCommand]
    private void RemoveSound(string id)
    {
        try
        {
            _library.Remove(id); // its slots go back to their defaults as the pool changes (ShowSounds)
            SoundNotice = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SoundNotice = $"This sound could not be removed: {ex.Message.TrimEnd('.')}.";
        }
    }

    /// <summary>The pickers and the list follow the pool, item by item.</summary>
    private void ShowSounds()
    {
        var pool = _library.All;
        List<SoundChoice> wanted = [new(NoSound, "None"), .. pool.Select(s => new SoundChoice(s.Id, s.Name))];
        // A slot whose sound left the pool (its file deleted outside the app) goes back to its default first: taken out of the
        // pickers while picked, its picker would write an empty pick back into it.
        // One held for a moment, or damaged, keeps its pick (its slot plays the default meanwhile).
        string Kept(string pick, SoundSlot slot) =>
            pick == NoSound || wanted.Any(c => c.Id == pick) || _library.Keeps(pick) ? pick : ShippedSounds.DefaultFor(slot);
        var picks = (Kept(RavenSoundStart, SoundSlot.StartsWorking), Kept(RavenSoundFinish, SoundSlot.Finishes),
            Kept(RavenSoundQuestion, SoundSlot.AsksQuestion), Kept(RavenSoundPermission, SoundSlot.AsksPermission), Kept(RavenSoundFail, SoundSlot.Fails),
            Kept(RavenSoundName, SoundSlot.HearsName));
        SetPicks(picks);
        Follow(SoundChoices, wanted);
        Follow(UserSounds, [.. pool.Where(s => !s.Shipped).Select(s => new UserSoundRow(s.Id, s.Name,
            s.Length.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s"))]);
        SetPicks(picks); // a picker whose item went (a pick kept but not playable just now) let go of it: it is held all the same
    }

    private void SetPicks((string Start, string Finish, string Question, string Permission, string Fail, string Name) picks) =>
        (RavenSoundStart, RavenSoundFinish, RavenSoundQuestion, RavenSoundPermission, RavenSoundFail, RavenSoundName) = picks;

    /// <summary>Makes <paramref name="shown"/> hold <paramref name="wanted"/> in its order, moving the items it keeps rather than replacing them.</summary>
    internal static void Follow<T>(ObservableCollection<T> shown, IReadOnlyList<T> wanted)
    {
        for (var i = shown.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(shown[i]))
            {
                shown.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < shown.Count && Equals(shown[i], wanted[i]))
            {
                continue;
            }

            var at = -1;
            for (var j = i + 1; j < shown.Count && at < 0; j++)
            {
                at = Equals(shown[j], wanted[i]) ? j : -1;
            }

            if (at >= 0)
            {
                shown.Move(at, i);
            }
            else
            {
                shown.Insert(i, wanted[i]);
            }
        }

        while (shown.Count > wanted.Count)
        {
            shown.RemoveAt(shown.Count - 1);
        }
    }

    /// <summary>A slot's sound as stored (#306): <see cref="NoSound"/> for none; nothing stored, or a sound no longer in the pool, is the slot's default.</summary>
    private async Task<string> LoadSoundAsync(string key, SoundSlot slot, CancellationToken ct) =>
        await LoadOrDefaultAsync<string>(key, $"the sound of {slot}", ct) is { } stored && (stored == NoSound || _library.Keeps(stored))
            ? stored : ShippedSounds.DefaultFor(slot);

    /// <summary>The chats' sounds follow the slot's pick at once; it is stored too, once loaded.</summary>
    private void PickSound(SoundSlot slot, string key, string sound)
    {
        if (sound is null)
        {
            return; // a picker letting go of an item that went: the slot's pick is set back at once (ShowSounds)
        }

        _picks.Set(slot, sound == NoSound ? null : sound);
        Persist(key, sound);
    }

    partial void OnRavenSoundStartChanged(string value) => PickSound(SoundSlot.StartsWorking, SettingKeys.RavenSoundStart, value);

    partial void OnRavenSoundFinishChanged(string value) => PickSound(SoundSlot.Finishes, SettingKeys.RavenSoundFinish, value);

    partial void OnRavenSoundQuestionChanged(string value) => PickSound(SoundSlot.AsksQuestion, SettingKeys.RavenSoundQuestion, value);

    partial void OnRavenSoundPermissionChanged(string value) => PickSound(SoundSlot.AsksPermission, SettingKeys.RavenSoundPermission, value);

    partial void OnRavenSoundFailChanged(string value) => PickSound(SoundSlot.Fails, SettingKeys.RavenSoundFail, value);

    partial void OnRavenSoundNameChanged(string value) => PickSound(SoundSlot.HearsName, SettingKeys.RavenSoundName, value);

    /// <summary>Letting go of the voice's slider has the voice picked say its sample at the level just set.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayVoiceLevelAsync() => VoicePage.PlayVoiceLevelAsync();

    partial void OnYardKeepClosedMinutesChanged(int value) => Persist(SettingKeys.YardKeepClosedMinutes, value);

    partial void OnYardHideIdleHoursChanged(int value) => Persist(SettingKeys.YardHideIdleHours, value);

    partial void OnYardOpenProjectsInChanged(Project.ProjectPlace value) => Persist(SettingKeys.YardOpenProjectsIn, value.ToString());

    partial void OnYardProjectPlacesChanged(IReadOnlyDictionary<Guid, Project.ProjectPlace> value) =>
        Persist(SettingKeys.YardProjectPlaces, value.ToDictionary(p => p.Key, p => p.Value.ToString()));

    /// <summary>The stored places by name; one nobody knows, of a later build perhaps, is none.</summary>
    private static Dictionary<Guid, Project.ProjectPlace> PlacesOf(Dictionary<Guid, string>? stored)
    {
        Dictionary<Guid, Project.ProjectPlace> places = [];
        foreach (var (workspace, name) in stored ?? [])
        {
            if (Project.ProjectPlaceChoice.All.FirstOrDefault(c => c.Value.ToString() == name) is { } choice)
            {
                places[workspace] = choice.Value;
            }
        }

        return places;
    }

    partial void OnYardMaxChatsChanged(int value) => Persist(SettingKeys.YardMaxChats, value);

    partial void OnIdleCompactionChanged(bool value) => SaveIdleCompaction(value, null);

    /// <summary>
    /// A picker whose items change under it sets its value to 0 for a moment, and 0 is what the page shows for a size it cannot
    /// read: no size Claude Code takes, so not saved.
    /// </summary>
    partial void OnIdleCompactionMinTokensChanged(int value)
    {
        if (value >= IdleCompactionSetting.LowestMinTokens)
        {
            SaveIdleCompaction(null, value);
        }
    }

    /// <summary>
    /// Queues a write of the value the user changed, and only that one (#450, review): the other may have changed in the file
    /// since the page read it. Behind the writes before it, so two quick changes land in order. Showing the file is no change.
    /// </summary>
    private void SaveIdleCompaction(bool? enabled, int? minTokens)
    {
        if (_showingIdleCompaction || _loading)
        {
            return;
        }

        Interlocked.Increment(ref _idleCompactionSaves);
        Task<(bool Written, Exception? Failure)> write;
        lock (_saveGate)
        {
            write = WriteIdleCompactionAsync(_idleCompactionWrites, enabled, minTokens);
            _idleCompactionWrites = write;
        }

        IdleCompactionSaved = ShowIdleCompactionSavedAsync(IdleCompactionSaved, write);
    }

    /// <summary>
    /// The write itself, behind the one before it and off the UI thread from start to end, as the hook install is: the file
    /// replace is retried for about half a second while another process holds settings.json. It never needs the UI thread,
    /// which the app's exit blocks while it waits for this, and never faults, so the write behind it always runs.
    /// </summary>
    private async Task<(bool Written, Exception? Failure)> WriteIdleCompactionAsync(Task before, bool? enabled, int? minTokens)
    {
        await before.ConfigureAwait(false);
        try
        {
            return (await Task.Run(() => _idleCompactionSetting.Write(enabled, minTokens)).ConfigureAwait(false), null);
        }
        catch (Exception ex)
        {
            return (false, ex);
        }
    }

    /// <summary>
    /// What a write came to, told on the UI thread, in the order the changes were made. A failure says why. The last save of
    /// a run shows the file, after success as after failure, so the controls never claim what it does not hold, and a failed
    /// save does not reset them under one still queued (review of #450). It never faults.
    /// </summary>
    private async Task ShowIdleCompactionSavedAsync(Task before, Task<(bool Written, Exception? Failure)> write)
    {
        try
        {
            await before;
            var (written, failure) = await write;
            if (failure is ClaudeSettingsException)
            {
                _idleCompactionSaveFailed = true;
                LastMessage = failure.Message;
            }
            else if (failure is not null)
            {
                _idleCompactionSaveFailed = true;
                _logger.LogError(failure, "Saving idle compaction failed");
                LastMessage = "Idle compaction could not be saved. The log says why.";
            }
            else if (written && !_idleCompactionSaveFailed)
            {
                LastMessage = $"Idle compaction saved to {SettingsFile}.";
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref _idleCompactionSaves) == 0)
            {
                _idleCompactionSaveFailed = false;
                ShowIdleCompaction();
            }
        }
    }

    partial void OnRavenMutedWindowsChanged(IReadOnlyList<Guid> value) => Persist(SettingKeys.RavenMutedWindows, value);

    partial void OnRavenQwenVoiceChanged(string value)
    {
        _speech.QwenVoice = value;
        Persist(SettingKeys.RavenVoice, _speech.QwenVoice);
    }

    partial void OnRavenKokoroVoiceChanged(string value)
    {
        _speech.KokoroVoice = value;
        Persist(SettingKeys.RavenKokoroVoice, _speech.KokoroVoice);
    }

    partial void OnRavenVoiceModelChanged(SpeechModel value)
    {
        _speech.Model = value;
        Persist(SettingKeys.RavenVoiceModel, value);
    }

    partial void OnRavenVoiceEngineChanged(string value)
    {
        _speech.Engine = Engine;
        Persist(SettingKeys.RavenVoiceEngine, value);
    }

    partial void OnRavenVoiceSetupShownChanged(bool value) => Persist(SettingKeys.RavenVoiceSetupShown, value);

    partial void OnRavenWhisperModelChanged(WhisperModel value)
    {
        _whisper.Model = value;
        Persist(SettingKeys.RavenWhisperModel, value);
        ShowWhisperRows();
    }

    /// <summary>Where Raven's models stand, for the dots beside the engine and the speech-to-text model.</summary>
    public VoiceStatusViewModel Voice { get; }

    /// <summary>The engine picked, or none.</summary>
    public SpeechEngine? Engine => Enum.TryParse<SpeechEngine>(RavenVoiceEngine, out var engine) ? engine : null;

    /// <summary>The model choice is Qwen3-TTS's only.</summary>
    public bool IsQwen => Engine == SpeechEngine.Qwen;

    public bool IsKokoro => Engine == SpeechEngine.Kokoro;

    /// <summary>The voice stored for <paramref name="engine"/>.</summary>
    public string VoiceOf(SpeechEngine engine) => engine == SpeechEngine.Kokoro ? RavenKokoroVoice : RavenQwenVoice;

    /// <summary>An engine and a voice picked on the Voice page: stored, and Raven speaks with them from now on.</summary>
    public void PickVoice(SpeechEngine engine, string voice)
    {
        if (engine == SpeechEngine.Kokoro)
        {
            RavenKokoroVoice = voice;
        }
        else
        {
            RavenQwenVoice = voice;
        }

        RavenVoiceEngine = engine.ToString();
    }

    /// <summary>Settings → Voice opens by itself once, with a welcome line: when the Raven panel is first used and no engine is picked.</summary>
    public bool NeedsVoiceSetup => !RavenVoiceSetupShown && Engine is null;

    /// <summary>Downloads a speech-to-text model from its row; the row shows how far it is.</summary>
    private async Task DownloadWhisperAsync(WhisperModel model)
    {
        try
        {
            await _whisper.DownloadAsync(model, null, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The speech model {Model} could not be downloaded", model);
            LastMessage = $"{ModelLamp.NameOf(model)} could not be downloaded: {ex.Message}";
        }
        finally
        {
            ShowWhisperRows();
        }
    }

    /// <summary>The Qwen3-TTS models its card offers.</summary>
    public static IReadOnlyList<VoiceModelChoice> VoiceModelChoices { get; } =
    [
        new(SpeechModel.Small, "0.6B · faster"),
        new(SpeechModel.Large, "1.7B · richer"),
    ];

    /// <summary>Stored as typed, and not tidied in the box while it is typed in; the brain trims it, and runs the default model for a blank one.</summary>
    partial void OnRavenBrainModelChanged(string value)
    {
        _brain.Model = value;
        Persist(SettingKeys.RavenBrainModel, value);
        EndMove();
    }

    /// <summary>Stored as the level the brain runs at: blank for Claude Code's default, and for anything that is no level.</summary>
    partial void OnRavenEffortChanged(string value)
    {
        _brain.Effort = value;
        if (OrDefault(_brain.Effort) is var shown && shown != value)
        {
            RavenEffort = shown; // "extra high" shows as its level, which the picker has; this runs again and stores it
            return;
        }

        Persist(SettingKeys.RavenEffort, _brain.Effort ?? "");
    }

    /// <summary>The models the Settings view offers to pick from; any other id can be typed.</summary>
    public static IReadOnlyList<string> KnownBrainModels => BrainSettings.KnownModels;

    /// <summary>The effort levels the Settings view offers, Claude Code's own default first.</summary>
    public static IReadOnlyList<string> EffortChoices { get; } = [ClaudeDefault, .. ChatModels.EffortLevels];

    /// <summary>The model names the Settings view offers for chats: Claude Code's default, then the aliases.</summary>
    public IReadOnlyList<string> ChatModelChoices => [ClaudeDefault, .. _chats.Aliases.Select(a => a.Name)];

    /// <summary>Raven changed the defaults by voice ("from now on Opus"): shown here, stored, and used from the next chat on. UI thread.</summary>
    public void SetChatDefaults(ChatDefaults defaults)
    {
        RavenChatModel = OrDefault(defaults.Model);
        RavenChatEffort = OrDefault(defaults.Effort);
    }

    partial void OnRavenChatModelChanged(string value)
    {
        _chats.Defaults = _chats.Defaults with { Model = Blank(value) };
        Persist(SettingKeys.RavenChatModel, Blank(value) ?? "");
    }

    partial void OnRavenChatEffortChanged(string value)
    {
        _chats.Defaults = _chats.Defaults with { Effort = Blank(value) };
        Persist(SettingKeys.RavenChatEffort, Blank(value) ?? "");
    }

    /// <summary>Stored as typed; a table with no line of the right shape counts as the default one.</summary>
    partial void OnRavenModelAliasesChanged(string value)
    {
        _chats.Aliases = ChatModels.ParseAliases(value);
        OnPropertyChanged(nameof(ChatModelChoices));
        Persist(SettingKeys.RavenModelAliases, value);
        if (!_writingAliases)
        {
            ShowAliases();
        }
    }

    /// <summary>As <see cref="ChatSettings.Blank"/>, and the choice that stands for Claude Code's default is none too.</summary>
    private static string? Blank(string? value) =>
        ChatSettings.Blank(value) is { } given && !given.Equals(ClaudeDefault, StringComparison.OrdinalIgnoreCase) ? given : null;

    private static string OrDefault(string? value) => Blank(value) ?? ClaudeDefault;

    partial void OnRelayExecutableChanged(string value)
    {
        Persist(SettingKeys.RelayExecutable, value);
        Refresh();
    }

    /// <summary>How long one save may take. A write waiting out SQLite's busy timeout must not hold every later save back.</summary>
    internal TimeSpan SaveTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Waits for the saves queued so far. The app's exit calls this before the host stops, so a value changed right
    /// before the exit is in the database at the next start, the way the view and the writer already had it. The idle
    /// compaction writes too, so a switch flipped right before the exit is in Claude Code's settings.json (review of #450):
    /// the writes, not <see cref="IdleCompactionSaved"/>, whose last step needs the UI thread the exit is blocking.
    /// </summary>
    public async Task FlushSavesAsync(CancellationToken ct)
    {
        Task drain;
        Task idleCompaction;
        lock (_saveGate)
        {
            drain = _drain;
            idleCompaction = _idleCompactionWrites;
        }

        await drain.WaitAsync(ct).ConfigureAwait(false);
        await idleCompaction.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves run one after the other on one queue, and the queue holds the latest value per key: a change while the
    /// key's save runs is saved after it, and changes behind that collapse into the latest, so the value stored last is
    /// the one the view shows.
    /// </summary>
    private void Persist<T>(string key, T value) => Persist(key, ct => _settings.SetAsync(key, value, ct));

    /// <param name="save">What saves the key's value, and whatever has to be stored with it.</param>
    private void Persist(string key, Func<CancellationToken, Task> save)
    {
        if (_loading)
        {
            return;
        }

        lock (_saveGate)
        {
            _pendingSaves[key] = save;
            if (!_draining)
            {
                _draining = true;
                _drain = Task.Run(DrainSavesAsync);
            }
        }
    }

    private async Task DrainSavesAsync()
    {
        while (true)
        {
            string key;
            Func<CancellationToken, Task> save;
            lock (_saveGate)
            {
                if (_pendingSaves.Count == 0)
                {
                    _draining = false;
                    return;
                }

                (key, save) = _pendingSaves.First();
                _pendingSaves.Remove(key);
            }

            try
            {
                using var timeout = new CancellationTokenSource(SaveTimeout);
                // WaitAsync as well: a store call that ignores the token is given up too, not waited for.
                await save(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Saving setting {Key} failed", key);
            }
        }
    }

    private static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
        }
    }
}

/// <summary>A voice model as the Settings view offers it.</summary>
public sealed record VoiceModelChoice(SpeechModel Model, string Label);
