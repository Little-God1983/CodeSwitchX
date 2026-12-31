using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// Some of the app's settings, for the brain of a case to read and change (#502): their names, pages, descriptions and values are the app's
/// (<see cref="AppSettings"/>), as a brain picks one by them.
/// </summary>
internal sealed class ScenarioSettings(ActLog acts) : IAppSettings
{
    /// <param name="Info">As the app lists it.</param>
    /// <param name="Value">What it is set to.</param>
    /// <param name="OtherNames">Other ways to name it.</param>
    private sealed record Setting(AppSetting Info, string Value, params IReadOnlyList<string> OtherNames)
    {
        public bool IsNamed(string name) => OtherNames.Prepend(Info.Name).Any(n => AppSettings.Normal(n) == AppSettings.Normal(name));
    }

    private static readonly IReadOnlyList<string> OnOff = ["on", "off"];

    private readonly Lock _gate = new();

    private readonly List<Setting> _settings =
    [
        new(new AppSetting("voice engine", "Voice", "What Raven speaks with: None (text only), Kokoro (small, on the CPU) or Qwen3-TTS (more natural, needs an "
                + "NVIDIA graphics card).", ["None", "Kokoro", "Qwen3-TTS"]),
            "Kokoro", "engine", "speech engine", "text to speech", "tts"),
        new(new AppSetting("speak chat news", "Voice", "Raven also says what merely finished in the project last talked about; off, that is only "
                + "written. What failed or needs the user is said either way.", OnOff),
            "on", "chat news", "news"),
        new(new AppSetting("remind me of what waits", "Voice", "Raven comes back to a question, a permission prompt or a failure left lying: after ten minutes, again after thirty, then once an "
                + "hour. For a while only, or for one chat: snooze_reminders.", OnOff),
            "on", "reminders", "remind me", "reminding", "nagging"),
        new(new AppSetting("show reminders on the screen", "Voice", "From its second reminder of a thing on, Raven also shows it as a notification of Windows, unless CodeSwitchX is the window in front.", OnOff),
            "on", "reminders on the screen", "screen notifications", "notifications"),
        new(new AppSetting("offer to close what is done", "Voice", "After an answer Raven asks whether to close a chat all of whose work is merged and that asks nothing; at most one in ten "
                + "minutes, and each chat once. Never closed without the user's yes.", OnOff),
            "on", "offers to close", "offer to close", "closing offers", "close what is done"),
        new(new AppSetting("pause between messages", "Voice", "Seconds what Raven says on its own (news, a question read out) waits after Raven last "
                + "spoke or a chat made its sound. The chats' sounds never wait for it, and Raven's answers to the user never do.",
                [.. TrafficWatcher.PauseChoices.Select(s => $"{s} seconds")]),
            "5 seconds", "pause", "gap"),
        new(new AppSetting("muted", "Voice", "Raven says nothing on its own: no chat news, questions read out or sounds. What you ask aloud it still answers aloud; "
                + "what you type it answers in writing (the speaker button on Raven's panel).", OnOff),
            "off", "mute", "silent"),
        new(new AppSetting("open mic", "Listening", "On, Raven listens all the time and hears when the user speaks; off, it is push to talk: the user holds a key or "
                + "the mic button. Also set as \"open mic\" or \"push to talk\"; \"push to talk\" is also a setting of its own, the other way round.", OnOff),
            "on", "mic mode", "always listening", "listening mode"),
        new(new AppSetting("push to talk", "Listening", "On, the user holds a key or the mic button to talk; off, open mic: Raven listens all the time.", OnOff),
            "off", "push-to-talk"),
        new(new AppSetting("Raven's model", "Brain & chats", "The model Raven thinks with; the next question starts a new conversation with it.",
                BrainSettings.KnownModels),
            BrainSettings.DefaultModel, "brain model", "raven model", "your model"),
        new(new AppSetting("Raven's effort", "Brain & chats", "How hard Raven thinks before it answers (\"default\": Claude Code's own); higher "
                + "follows its rules more reliably and answers later. The conversation carries on.", SettingsViewModel.EffortChoices),
            "medium", "your effort", "your own effort", "raven effort", "brain effort", "brains effort", "thinking effort"),
        new(new AppSetting("new chats' effort", "Brain & chats", "The effort a chat Raven starts runs at (\"default\": Claude Code's own).",
                SettingsViewModel.EffortChoices),
            "medium", "chat effort", "chats effort", "effort for new chats"),
        new(new AppSetting("ask before sending", "Brain & chats", "On, Raven reads out what it is about to send to a chat and waits for the user's yes; off, what they ordered goes out at once "
                + "and Raven says so. Turning it off takes a yes of its own, which the app asks for.", OnOff),
            "on", "ask before you send", "ask first", "read back"),
        new(new AppSetting("hooks", "Claude Code", "The hooks that let every Claude Code chat report its state to CodeSwitchX.", null,
                NotByVoice: "installing or removing them changes Claude Code's own settings file, so the user does it on the page."),
            "installed", "claude code hooks", "install hooks", "remove hooks"),
    ];

    public Task<IReadOnlyList<AppSetting>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AppSetting>>([.. _settings.Select(s => s.Info)]);

    public Task<AppSettingValue> GetAsync(string name, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult(ValueOf(_settings[Find(name)]));
        }
    }

    public Task<AppSettingValue> SetAsync(string name, string value, CancellationToken ct)
    {
        lock (_gate)
        {
            var at = Find(name);
            var info = _settings[at].Info;
            if (info.NotByVoice is { } why)
            {
                throw new YardActionException($"{info.Name} is not changed by voice: {why} Settings is open at {info.Page}.");
            }

            var picked = info.Values!.FirstOrDefault(v => AppSettings.Normal(v) == AppSettings.Normal(value))
                ?? throw new YardActionException($"{info.Name} is one of {string.Join(", ", info.Values!)}, not '{value}'. Nothing was changed.");
            acts.Add("set_setting", info.Name, picked);
            _settings[at] = _settings[at] with { Value = picked };
            return Task.FromResult(ValueOf(_settings[at]));
        }
    }

    public Task<string> OpenAsync(string? page, CancellationToken ct)
    {
        acts.Add("open_settings", page);
        return Task.FromResult(string.IsNullOrWhiteSpace(page) ? "Voice" : page.Trim());
    }

    private int Find(string name) => _settings.FindIndex(s => s.IsNamed(name)) is var at and >= 0 ? at
        : throw new YardActionException($"There is no setting '{name.Trim()}'. list_settings lists them.");

    private static AppSettingValue ValueOf(Setting setting) => new(setting.Info.Name, setting.Info.Page, setting.Value, setting.Info.Values);
}
