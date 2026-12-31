namespace CodeSwitchX.UI.Settings;

public static class SettingKeys
{
    public const string StorePayloads = "persistence.storePayloads";
    public const string FiveHourBudgetTokens = "telemetry.fiveHourBudgetTokens";
    public const string RelayExecutable = "hooks.relayExecutable";
    /// <summary>The browser each GitHub account opens its pages in (#335): login to browser id.</summary>
    public const string GitHubBrowsers = "github.browsers";
    public const string TileScale = "yard.tileScale";
    public const string FontScale = "yard.fontScale";
    /// <summary>Where a project opens (#516): the name of a <see cref="Project.ProjectPlace"/>.</summary>
    public const string YardOpenProjectsIn = "yard.openProjectsIn";
    /// <summary>The projects with a place of their own (#520): a workspace's id to the name of its <see cref="Project.ProjectPlace"/>.</summary>
    public const string YardProjectPlaces = "yard.projectPlaces";
    /// <summary>When and where the app was closed (#530): a <see cref="Shell.LastVisit"/>.</summary>
    public const string ProjectLast = "project.last";
    public const string YardMaxChats = "yard.maxChats";
    public const string YardKeepClosedMinutes = "yard.keepClosedMinutes";
    public const string YardHideIdleHours = "yard.hideIdleHours";
    /// <summary>The windows of each group of the Yard, in the order their tiles are shown in.</summary>
    public const string YardOrder = "yard.order";
    public const string RavenPanelOpen = "raven.panelOpen";
    public const string RavenMicrophone = "raven.microphone";
    public const string RavenSpeaker = "raven.speaker";
    public const string RavenBrainModel = "raven.brainModel";
    /// <summary>The model above was moved from the old default to the new one, which is done once (#487).</summary>
    public const string RavenModelsMoved = "raven.modelsMoved";
    public const string RavenEffort = "raven.effort";
    public const string RavenChatModel = "raven.chatModel";
    public const string RavenChatEffort = "raven.chatEffort";
    public const string RavenModelAliases = "raven.modelAliases";
    public const string RavenMuted = "raven.muted";
    public const string RavenSpeakNews = "raven.speakNews";
    public const string RavenReminds = "raven.remind";
    public const string RavenShowsSign = "raven.remindOnScreen";
    public const string RavenPhoneAddress = "raven.phoneAddress";
    public const string RavenPhoneNames = "raven.phoneNames";
    public const string RavenOffersToClose = "raven.offerToClose";
    public const string RavenAskBeforeSending = "raven.askBeforeSending";
    public const string RavenMicMode = "raven.micMode";
    public const string RavenBargeIn = "raven.bargeIn";
    public const string RavenFollowUpSeconds = "raven.followUpSeconds";
    public const string RavenPauseSeconds = "raven.pauseSeconds";
    public const string RavenMutedWindows = "raven.mutedWindows";
    public const string RavenSoundVolume = "raven.soundVolume";
    public const string RavenVoiceVolume = "raven.voiceVolume";
    /// <summary>Each slot's sound (#306): a shipped sound's id, or "none".</summary>
    public const string RavenSoundStart = "raven.sound.start";
    public const string RavenSoundFinish = "raven.sound.finish";
    public const string RavenSoundQuestion = "raven.sound.question";
    public const string RavenSoundPermission = "raven.sound.permission";
    public const string RavenSoundFail = "raven.sound.fail";
    public const string RavenSoundName = "raven.sound.name";
    /// <summary>Qwen3-TTS's voice: the key is older than the second engine.</summary>
    public const string RavenVoice = "raven.voice";
    public const string RavenKokoroVoice = "raven.kokoroVoice";
    public const string RavenVoiceModel = "raven.voiceModel";
    public const string RavenVoiceEngine = "raven.voiceEngine";
    public const string RavenVoiceSetupShown = "raven.voiceSetupShown";
    public const string RavenWhisperModel = "raven.whisperModel";
    /// <summary>The chats Raven keeps for GitHub issues (#507): their session ids, the one marked first is first.</summary>
    public const string RavenIssueChats = "raven.issueChats";
}
