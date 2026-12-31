using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Shell;
using CodeSwitchX.UI.Voice;
using LittleGod.Speech.Listening;
using LittleGod.Speech.Speaking;
using LittleGod.Speech.Whisper;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;

namespace CodeSwitchX.UI.Tests.Settings;

/// <summary>Settings by voice (#126): read and changed as the Settings page and the panel do, and refused in words.</summary>
public sealed class AppSettingsTests
{
    private readonly ShellTestHarness _h = new();
    private readonly AppSettings _settings;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public AppSettingsTests()
    {
        _settings = new AppSettings(() => _h.Shell, new ImmediateDispatcher(), _h.Chats);
    }

    /// <summary>
    /// Starts the shell and waits for its microphone and speaker listings (#448). They run on the thread pool, and the test's
    /// dispatcher applies them right there, so a test that read or changed the lists meanwhile would race them.
    /// </summary>
    private async Task StartAsync()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.Raven.PendingRefresh;
        await _h.Shell.Raven.PendingOpenMic; // a stored open mic starts once the microphones are listed
        if (_h.Shell.Raven.Speakers is { } speakers)
        {
            await speakers.PendingRefresh;
        }
    }

    [Theory]
    [InlineData("voice", SettingsPage.Voice)]
    [InlineData("the listening settings", SettingsPage.Listening)]
    [InlineData("Brain & chats", SettingsPage.Brain)]
    [InlineData("privacy", SettingsPage.Privacy)]
    [InlineData("claude code", SettingsPage.ClaudeCode)]
    [InlineData("sounds", SettingsPage.Sounds)]
    public async Task Open_the_voice_settings_opens_settings_at_that_page(string said, SettingsPage page)
    {
        await StartAsync();

        var shown = await _settings.OpenAsync(said, Ct);

        _h.Shell.Mode.ShouldBe(ShellMode.Settings);
        _h.Shell.Settings.Page.ShouldBe(page);
        shown.ShouldBe(SettingsPageItem.All.Single(p => p.Page == page).Title);
    }

    [Theory]
    [InlineData("40")]
    [InlineData("40 %")]
    [InlineData("40%")]
    [InlineData("40 percent")]
    public async Task The_voice_volume_is_set_by_voice(string said)
    {
        await StartAsync();

        await _settings.SetAsync("voice volume", said, Ct);

        _h.Shell.Settings.RavenVoiceVolume.ShouldBe(40);
        _h.Levels.Voice.ShouldBe(AudioLevels.GainOf(40));
    }

    [Fact]
    public async Task The_sound_volume_is_read_and_set_by_voice()
    {
        await StartAsync();

        (await _settings.GetAsync("chime volume", Ct)).Value.ShouldBe("60 %");
        await _settings.SetAsync("sound volume", "0", Ct);

        _h.Shell.Settings.RavenSoundVolume.ShouldBe(0);
    }

    [Theory]
    [InlineData("off", 0)]
    [InlineData("mute", 0)]
    [InlineData("full", 100)]
    [InlineData("max", 100)]
    [InlineData("turn it off", 0)]
    [InlineData("zero", 0)]
    [InlineData("turn it up to 80", 80)]
    [InlineData("down to 30 %", 30)]
    [InlineData("from 40 to 60", 60)]
    [InlineData("down from 60 to 40", 40)]
    [InlineData("turn it down to zero", 0)]
    [InlineData("up to full", 100)]
    public async Task A_volume_said_in_words_is_set(string said, int volume)
    {
        await StartAsync();
        _h.Shell.Settings.RavenVoiceVolume = 50;

        await _settings.SetAsync("voice volume", said, Ct);

        _h.Shell.Settings.RavenVoiceVolume.ShouldBe(volume);
    }

    /// <summary>A step up or down is not a level: "20 % louder" must not set the voice to 20 %.</summary>
    [Theory]
    [InlineData("20 % louder")]
    [InlineData("down by 10")]
    [InlineData("10 percent quieter")]
    [InlineData("+10")]
    [InlineData("-10")]
    public async Task A_volume_said_as_a_change_is_refused_and_nothing_changes(string said)
    {
        await StartAsync();

        var error = await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("voice volume", said, Ct));

        error.Message.ShouldContain("level");
        _h.Shell.Settings.RavenVoiceVolume.ShouldBe(100);
    }

    [Theory]
    [InlineData("150")]
    [InlineData("loud")]
    [InlineData("40.5")]
    [InlineData("40,5")]
    public async Task A_volume_not_from_0_to_100_is_refused_and_nothing_changes(string said)
    {
        await StartAsync();

        var error = await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("voice volume", said, Ct));

        error.Message.ShouldContain("0 to 100");
        _h.Shell.Settings.RavenVoiceVolume.ShouldBe(100);
    }

    [Fact]
    public async Task A_page_settings_does_not_have_is_refused_with_the_pages()
    {
        await StartAsync();

        var error = await Should.ThrowAsync<YardActionException>(() => _settings.OpenAsync("colours", Ct));

        error.Message.ShouldContain("no page 'colours'");
        error.Message.ShouldContain("Listening");
        _h.Shell.Mode.ShouldNotBe(ShellMode.Settings);
    }

    [Fact]
    public async Task Is_open_mic_on_is_answered_and_turn_it_off_switches_the_panel_and_the_stored_setting()
    {
        _h.Settings.GetAsync<string?>(SettingKeys.RavenMicMode, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("OpenMic"));
        await StartAsync();

        (await _settings.GetAsync("open mic", Ct)).Value.ShouldBe("on");
        var set = await _settings.SetAsync("Open Mic", "off", Ct);

        set.Value.ShouldBe("off");
        _h.Shell.Raven.PreferredMicMode.ShouldBe(MicMode.PushToTalk);
        _h.Shell.Settings.RavenMicMode.ShouldBe(nameof(MicMode.PushToTalk));
        (await _settings.SetAsync("mic mode", "open mic", Ct)).Value.ShouldBe("on");
    }

    /// <summary>#306: Raven picks a slot's sound by the name the picker shows, or None.</summary>
    [Fact]
    public async Task Raven_sets_a_slot_s_sound_by_its_name()
    {
        await StartAsync();

        (await _settings.SetAsync("sound when a chat fails", "soft bell", Ct)).Value.ShouldBe("Soft bell");
        (await _settings.SetAsync("start sound", "none", Ct)).Value.ShouldBe("None");

        _h.Shell.Settings.RavenSoundFail.ShouldBe("bell-soft");
        _h.Shell.Settings.RavenSoundStart.ShouldBe(SettingsViewModel.NoSound);
        var error = await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("finish sound", "trumpet", Ct));
        error.Message.ShouldContain("Nothing was changed");
    }

    /// <summary>#307: a sound the user added is picked by its name too.</summary>
    [Fact]
    public async Task Raven_sets_a_slot_to_a_sound_of_the_user_s_by_name()
    {
        await StartAsync();
        var picked = TestSounds.Tone(Path.Combine(Path.GetTempPath(), "csx-picked-" + Guid.NewGuid().ToString("N")), "Doorbell.wav", 0.5);
        var id = _h.Library.Add(picked).Sound.Id;

        (await _settings.SetAsync("fail sound", "doorbell", Ct)).Value.ShouldBe("Doorbell");

        _h.Shell.Settings.RavenSoundFail.ShouldBe(id);
    }

    /// <summary>#306: the chime, its cooldown and the own news's wait for it are gone.</summary>
    [Theory]
    [InlineData("cooldown")]
    [InlineData("sound for other chats")]
    [InlineData("the chat I'm in also waits for the cooldown")]
    public async Task The_removed_settings_are_not_known_any_more(string name)
    {
        await StartAsync();

        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync(name, "on", Ct))).Message.ShouldContain("There is no setting");
    }

    // #217: the box reads 0 as "Off"
    [Fact]
    public async Task Open_mics_follow_up_is_set_from_what_is_said_off_too()
    {
        await StartAsync();

        (await _settings.SetAsync("follow-up without Raven's name", "30 seconds", Ct)).Value.ShouldBe("30 seconds");
        _h.Shell.Raven.FollowUpSeconds.ShouldBe(30);
        (await _settings.SetAsync("follow-up", "off", Ct)).Value.ShouldBe("0 seconds");
        _h.Shell.Raven.FollowUpSeconds.ShouldBe(0);
    }

    [Fact]
    public async Task Use_the_kokoro_voice_picks_the_engine_and_then_a_voice_of_it()
    {
        await StartAsync();
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("voice", "Zebra", Ct))).Message.ShouldContain("No voice engine");

        var engine = await _settings.SetAsync("voice engine", "kokoro", Ct);
        engine.Value.ShouldBe("Kokoro");
        engine.Note.ShouldNotBeNull();
        var voice = await _settings.GetAsync("voice", Ct);
        voice.Values.ShouldNotBeNull().ShouldNotBeEmpty();
        var other = voice.Values!.First(v => v != voice.Value);

        (await _settings.SetAsync("voice", other, Ct)).Value.ShouldBe(other);
        _h.Shell.Settings.RavenVoiceEngine.ShouldBe("Kokoro");
    }

    [Fact]
    public async Task Speak_news_off_sets_the_switch_of_the_voice_page()
    {
        await StartAsync();

        // Asking first is turned on at once; off takes a yes, for which there is no turn of Raven's here.
        await _settings.SetAsync("ask before sending", "on", Ct);
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("ask before sending", "off", Ct))).Message.ShouldBe("The user has gone on meanwhile. Nothing was changed.");
        _h.Shell.Settings.RavenAskBeforeSending.ShouldBeTrue();
        _h.Shell.Settings.RavenAskBeforeSending = false;
        (await _settings.SetAsync("ask before sending", "off", Ct)).ShouldSatisfyAllConditions(s => s.Value.ShouldBe("off"), s => s.Note.ShouldBeNull());
        (await _settings.SetAsync("ask before sending", "on", Ct)).Value.ShouldBe("on");
        _h.Shell.Settings.RavenAskBeforeSending.ShouldBeTrue();

        await _settings.SetAsync("speak chat news", "no", Ct);

        _h.Shell.Settings.RavenSpeakNews.ShouldBeFalse();
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("speak chat news", "maybe", Ct))).Message.ShouldContain("on or off");

        await _settings.SetAsync("nagging", "off", Ct);
        _h.Shell.Settings.RavenReminds.ShouldBeFalse();
        await _settings.SetAsync("offer to close", "off", Ct);
        _h.Shell.Settings.RavenOffersToClose.ShouldBeFalse();
        await _settings.SetAsync("reminders on the screen", "off", Ct);
        _h.Shell.Settings.RavenShowsSign.ShouldBeFalse();
    }

    /// <summary>#540: whoever has the address reads along, so Raven's brain does not get it, and what a chat wrote cannot have messages sent elsewhere.</summary>
    [Fact]
    public async Task The_phone_is_not_set_by_voice_and_its_address_is_not_told()
    {
        await StartAsync();
        (await _settings.GetAsync("phone", Ct)).Value.ShouldStartWith("off");

        _h.Shell.Settings.RavenPhoneAddress = "https://push.example/harbor-9f2c";

        (await _settings.GetAsync("phone", Ct)).Value.ShouldStartWith("on, only how much waits");
        (await _settings.ListAsync(Ct)).ShouldAllBe(s => !s.ToString().Contains("9f2c"));
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("phone", "https://elsewhere.example/x", Ct))).Message.ShouldContain("not changed by voice");
        _h.Shell.Settings.RavenPhoneAddress.ShouldBe("https://push.example/harbor-9f2c");
    }

    [Fact]
    public async Task The_whisper_model_and_the_models_are_set_by_their_names()
    {
        await StartAsync();

        (await _settings.SetAsync("speech to text model", "small english", Ct)).Note.ShouldNotBeNull();
        _h.Shell.Settings.RavenWhisperModel.ShouldBe(WhisperModel.SmallEnglish);
        await _settings.SetAsync("new chats' effort", "max", Ct);
        _h.Shell.Settings.RavenChatEffort.ShouldBe("max");
        await _settings.SetAsync("Raven's model", "haiku", Ct);
        _h.Shell.Settings.RavenBrainModel.ShouldContain("haiku");
    }

    [Theory]
    [InlineData("claude-opus-5-6", "claude-opus-5-6")]
    [InlineData("Opus 5.6", "claude-opus-5-6")] // no alias stands for it: the Brain page's model by its name
    [InlineData("Sonnet 5.6", "claude-sonnet-5-6")]
    public async Task A_model_of_the_Brain_page_is_set_by_its_name_or_id(string said, string id)
    {
        await StartAsync();
        _h.Shell.Settings.RavenBrainModel = "claude-haiku-5-5";

        await _settings.SetAsync("Raven's model", said, Ct);

        _h.Shell.Settings.RavenBrainModel.ShouldBe(id);
    }

    /// <summary>
    /// #487: the page offers one model of each family for Raven's own, and that is what its name means there. The alias of that name is for the
    /// chats Raven starts, and may be another version.
    /// </summary>
    [Theory]
    [InlineData("Sonnet", "claude-sonnet-5-6")]
    [InlineData("opus", "claude-opus-5-6")]
    [InlineData("Haiku.", "claude-haiku-5-5")]
    [InlineData("Fable", "claude-fable-5-1")] // none on the page: the alias, as ever
    public async Task A_family_s_name_alone_is_the_page_s_model_of_it_for_raven_s_own(string said, string id)
    {
        await StartAsync();
        _h.Shell.Settings.RavenModelAliases = "Fable = claude-fable-5-1\nOpus = claude-opus-5-5[1m]\nSonnet = claude-sonnet-5-5";
        _h.Shell.Settings.RavenBrainModel = "claude-something-1";

        await _settings.SetAsync("Raven's model", said, Ct);
        await _settings.SetAsync("new chats' model", "Sonnet", Ct);

        _h.Shell.Settings.RavenBrainModel.ShouldBe(id);
        _h.Chats.DefaultModelId.ShouldBe("claude-sonnet-5-5", "the chats' default goes by the alias table");
    }

    [Fact]
    public async Task An_alias_with_its_version_keeps_the_alias_s_id_for_raven_s_model()
    {
        await StartAsync();
        _h.Shell.Settings.RavenModelAliases = "Opus = claude-opus-5-5[1m]";

        await _settings.SetAsync("Raven's model", "Opus 5.5", Ct);

        _h.Shell.Settings.RavenBrainModel.ShouldBe("claude-opus-5-5[1m]", "the alias table comes before the Brain page's names");
    }

    [Fact]
    public async Task Raven_s_effort_is_set_by_voice_as_said()
    {
        await StartAsync();

        await _settings.SetAsync("your effort", "extra high", Ct);
        _h.Shell.Settings.RavenEffort.ShouldBe("xhigh");
        (await _settings.GetAsync("Raven's effort", Ct)).Value.ShouldBe("xhigh");
        await _settings.SetAsync("Raven's effort", "default", Ct);
        _h.Shell.Settings.RavenEffort.ShouldBe(SettingsViewModel.ClaudeDefault);
        await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("Raven's effort", "hard", Ct));
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("effort", "medium", Ct))).Message
            .ShouldContain("ask the user which", Case.Insensitive, "two settings are an effort now");
        await _settings.SetAsync("brain's effort", "medium", Ct);
        _h.Shell.Settings.RavenEffort.ShouldBe("medium");
        _h.Shell.Settings.RavenChatEffort.ShouldBe(SettingsViewModel.ClaudeDefault);
    }

    [Fact]
    public async Task The_github_browser_is_not_set_by_voice_and_opens_its_page()
    {
        await StartAsync();

        (await _settings.ListAsync(Ct)).Single(s => s.Name == "github browser").ByVoice.ShouldBeFalse();
        var error = await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("github browser", "Firefox", Ct));

        error.Message.ShouldContain("Settings is open at GitHub");
        (_h.Shell.Mode, _h.Shell.Settings.Page).ShouldBe((ShellMode.Settings, SettingsPage.GitHub));
    }

    [Fact]
    public async Task A_setting_not_changed_by_voice_is_explained_and_its_page_opened()
    {
        await StartAsync();

        var error = await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("hooks", "off", Ct));

        error.Message.ShouldContain("not changed by voice");
        error.Message.ShouldContain("Settings is open at Claude Code");
        (_h.Shell.Mode, _h.Shell.Settings.Page).ShouldBe((ShellMode.Settings, SettingsPage.ClaudeCode));
        (await _settings.ListAsync(Ct)).Single(s => s.Name == "data").ByVoice.ShouldBeFalse();
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("delete data", "yes", Ct))).Message.ShouldContain("never deletes");
    }

    [Fact]
    public async Task An_unknown_or_unclear_name_is_refused_in_words()
    {
        await StartAsync();

        (await Should.ThrowAsync<YardActionException>(() => _settings.GetAsync("wallpaper", Ct))).Message.ShouldContain("no setting 'wallpaper'");
        (await Should.ThrowAsync<YardActionException>(() => _settings.GetAsync("model", Ct))).Message.ShouldContain("ask the user which");
    }

    [Fact]
    public async Task Muted_is_the_panel_s_speaker_button()
    {
        await StartAsync();

        await _settings.SetAsync("mute", "on", Ct);

        _h.Shell.Raven.IsMuted.ShouldBeTrue();
        (await _settings.GetAsync("muted", Ct)).Value.ShouldBe("on");
    }

    [Theory]
    [InlineData("Claude")]
    [InlineData("5.5")]
    public async Task A_model_name_that_is_no_model_is_refused_not_stored(string said)
    {
        await StartAsync();
        var before = _h.Shell.Settings.RavenBrainModel;

        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("Raven's model", said, Ct))).Message.ShouldContain("Nothing was changed");

        _h.Shell.Settings.RavenBrainModel.ShouldBe(before);
    }

    [Theory]
    [InlineData("fable", "claude-fable-5-1")]
    [InlineData("Opus 5.5", "claude-opus-5-5")]
    [InlineData("claude-sonnet-5-5", "claude-sonnet-5-5")]
    public async Task A_model_is_an_alias_an_alias_with_its_version_or_a_full_id(string said, string id)
    {
        await StartAsync();

        await _settings.SetAsync("Raven's model", said, Ct);

        _h.Shell.Settings.RavenBrainModel.ShouldBe(id);
    }

    [Fact]
    public async Task New_chats_model_and_effort_take_what_set_defaults_takes()
    {
        await StartAsync();

        await _settings.SetAsync("new chats' model", "Opus 5.5", Ct);
        await _settings.SetAsync("new chats' effort", "extra high", Ct);

        _h.Chats.Defaults.ShouldBe(new ChatDefaults("claude-opus-5-5", "xhigh"), "an alias with its version is that model's id, as with set_defaults");
        await _settings.SetAsync("new chats' model", "sonnet", Ct);
        (await _settings.GetAsync("new chats' model", Ct)).Value.ShouldBe("Sonnet");
        await _settings.SetAsync("new chats' model", "default", Ct);
        _h.Chats.Defaults.Model.ShouldBeNull();
    }

    /// <summary>What set_defaults calls, on the same shell and chat settings.</summary>
    private RavenActions SetDefaultsTool()
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        return new RavenActions(Substitute.For<IVsCodeChats>(), new FakeHostedChats(), _h.Chats, bus, (_, _) => { }, () => _h.Shell, new ImmediateDispatcher(),
            (_, _) => Task.FromResult<Workspace?>(null), new TurnStops(bus, TimeProvider.System), TimeProvider.System, NullLogger<RavenActions>.Instance);
    }

    /// <summary>#141: set_defaults and set_setting read a model and an effort by one set of rules, and store the same.</summary>
    [Theory]
    [InlineData("Opus 5.5", "extra high", "claude-opus-5-5", "xhigh")]
    [InlineData("opus", "maximum", "Opus", "max")]
    [InlineData("default", "Claude Code's default", null, null)]
    public async Task Set_defaults_and_set_setting_store_the_same_for_the_same_words(string model, string effort, string? stored, string? level)
    {
        await StartAsync();
        var actions = SetDefaultsTool();
        var before = new ChatDefaults("Fable", "high");

        _h.Shell.Settings.SetChatDefaults(before); // as the page holds them
        await actions.SetDefaultsAsync(model, effort, Ct);
        var byDefaults = _h.Chats.Defaults;
        _h.Shell.Settings.SetChatDefaults(before); // as the page holds them
        await _settings.SetAsync("new chats' model", model, Ct);
        await _settings.SetAsync("new chats' effort", effort, Ct);

        byDefaults.ShouldBe(new ChatDefaults(stored, level));
        _h.Chats.Defaults.ShouldBe(byDefaults);
    }

    /// <summary>#141: what neither knows is refused by both in the same words.</summary>
    [Fact]
    public async Task Set_defaults_and_set_setting_refuse_a_model_in_the_same_words()
    {
        await StartAsync();
        var actions = SetDefaultsTool();

        var byDefaults = await Should.ThrowAsync<YardActionException>(() => actions.SetDefaultsAsync("GPT", null, Ct));
        var bySetting = await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("new chats' model", "GPT", Ct));

        bySetting.Message.ShouldBe(byDefaults.Message);
        (await Should.ThrowAsync<YardActionException>(() => actions.SetDefaultsAsync(null, "hard", Ct))).Message
            .ShouldBe((await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("new chats' effort", "hard", Ct))).Message);
    }

    /// <summary>#141: the speech-to-text models are the Listening rows' names, said with or without "Whisper" or "English".</summary>
    [Theory]
    [InlineData("Tiny", WhisperModel.TinyEnglish)]
    [InlineData("whisper base", WhisperModel.BaseEnglish)]
    [InlineData("base.en", WhisperModel.BaseEnglish)]
    [InlineData("small English", WhisperModel.SmallEnglish)]
    [InlineData("large", WhisperModel.LargeV3Turbo)]
    public async Task The_speech_to_text_model_goes_by_its_row_s_name(string said, WhisperModel model)
    {
        await StartAsync();

        var set = await _settings.SetAsync("whisper model", said, Ct);

        _h.Shell.Settings.RavenWhisperModel.ShouldBe(model);
        set.Value.ShouldBe(ModelLamp.RowNameOf(model));
        set.Values!.ShouldBe(SettingsViewModel.OfferedWhisperModels.Select(ModelLamp.RowNameOf)); // the four offered (#328)
    }

    /// <summary>#295: the most chats on a tile is set by voice to a count the page offers; the tiles follow at once.</summary>
    [Fact]
    public async Task The_most_chats_on_a_tile_is_set_by_voice()
    {
        await StartAsync();

        (await _settings.SetAsync("max chats", "8", Ct)).Value.ShouldBe("8 chats");
        _h.Shell.Yard.MaxChats.ShouldBe(8);
        (await _settings.SetAsync("chats per tile", "4 chats", Ct)).Value.ShouldBe("4 chats");
        _h.Shell.Yard.MaxChats.ShouldBe(4);
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("max chats", "12", Ct))).Message
            .ShouldBe("The most chats on a tile is one of 4, 5, 6, 7, 8, 9, 10, not '12'. Nothing was changed.");
        _h.Shell.Yard.MaxChats.ShouldBe(4);
    }

    /// <summary>#164: the Yard's two times are set by voice to ones the page offers, or off; the tiles follow at once.</summary>
    [Fact]
    public async Task The_Yard_s_times_are_set_by_voice()
    {
        await StartAsync();

        (await _settings.SetAsync("keep closed chats", "10 minutes", Ct)).Value.ShouldBe("10 minutes");
        _h.Shell.Yard.KeepClosed.ShouldBe(TimeSpan.FromMinutes(10));
        (await _settings.SetAsync("closed chats", "off", Ct)).Value.ShouldBe("off");
        _h.Shell.Yard.KeepClosed.ShouldBe(TimeSpan.Zero);
        await _settings.SetAsync("closed chats", "5", Ct);
        (await _settings.SetAsync("closed chats", "0 minutes", Ct)).Value.ShouldBe("off");

        (await _settings.SetAsync("hide idle chats", "1", Ct)).Value.ShouldBe("1 hour");
        _h.Shell.Yard.HideIdleAfter.ShouldBe(TimeSpan.FromHours(1));
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("hide idle chats", "3 hours", Ct))).Message
            .ShouldBe("Hide an idle chat is one of never, 1 hour, 4 hours, 12 hours, 24 hours, not '3 hours'. Nothing was changed.");
        (await _settings.SetAsync("idle chats", "never", Ct)).Value.ShouldBe("never");
        _h.Shell.Yard.HideIdleAfter.ShouldBeNull();

        // The unit said counts: a minute is no hour.
        await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("hide idle chats", "1 minute", Ct));
        (await _settings.SetAsync("hide idle chats", "60 minutes", Ct)).Value.ShouldBe("1 hour");
        await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("keep closed chats", "1 hour", Ct));
        await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("keep closed chats", "1.5", Ct));
        (await _settings.SetAsync("keep closed chats", "30 mins", Ct)).Value.ShouldBe("30 minutes");
    }

    /// <summary>#152: the pause is set by voice to one the page offers, and found by how it is said; another is refused.</summary>
    [Theory]
    [InlineData("pause between messages")]
    [InlineData("the pause")]
    [InlineData("gap")]
    public async Task The_pause_between_messages_is_set_by_voice(string said)
    {
        await StartAsync();

        (await _settings.SetAsync(said, "5 seconds", Ct)).Value.ShouldBe("5 seconds");
        _h.Shell.Raven.Traffic.Pause.ShouldBe(TimeSpan.FromSeconds(5));

        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync(said, "4", Ct))).Message.ShouldContain("Nothing was changed");
        _h.Shell.Settings.RavenPauseSeconds.ShouldBe(5);
    }

    [Theory]
    [InlineData("open mic mode", "open mic")]
    [InlineData("update speed", null)]
    public async Task A_name_is_matched_by_its_words_not_by_a_short_alias_inside_another(string said, string? found)
    {
        await StartAsync();

        if (found is null)
        {
            await Should.ThrowAsync<YardActionException>(() => _settings.GetAsync(said, Ct));
        }
        else
        {
            (await _settings.GetAsync(said, Ct)).Name.ShouldBe(found);
        }
    }

    [Theory]
    [InlineData("1.5 million", 1_500_000)]
    [InlineData("200k", 200_000)]
    [InlineData("2,000,000", 2_000_000)]
    [InlineData("800 thousand tokens", 800_000)]
    public async Task The_budget_is_read_with_its_decimals_and_scale(string said, long tokens)
    {
        await StartAsync();

        await _settings.SetAsync("5-hour budget", said, Ct);

        _h.Shell.Settings.FiveHourBudgetTokens.ShouldBe(tokens);
    }

    [Fact]
    public async Task A_voice_of_the_other_engine_switches_the_engine_as_the_voice_page_does()
    {
        await StartAsync();
        await _settings.SetAsync("voice engine", "Qwen3-TTS", Ct);
        var kokoro = CodeSwitchX.Voice.Speech.SpeechSettings.VoicesOf(CodeSwitchX.Voice.Speech.SpeechEngine.Kokoro)[1];

        await _settings.SetAsync("voice", kokoro.Name, Ct);

        (_h.Shell.Settings.RavenVoiceEngine, _h.Shell.Settings.RavenKokoroVoice).ShouldBe(("Kokoro", kokoro.Id));
    }

    [Fact]
    public async Task Open_mic_that_fell_back_is_said_to_be_off()
    {
        _h.Settings.GetAsync<string?>(SettingKeys.RavenMicMode, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("OpenMic"));
        await StartAsync();

        _h.Shell.Raven.MicMode = MicMode.PushToTalk; // a failure dropped it back; the user's choice stays open mic

        (await _settings.GetAsync("open mic", Ct)).Value.ShouldStartWith("off");
    }

    /// <summary>#305: the Sounds page sits right after Voice, under Raven.</summary>
    [Fact]
    public void The_sidebar_lists_Sounds_right_after_Voice_under_Raven()
    {
        var pages = SettingsPageItem.All.ToList();
        var sounds = pages[pages.FindIndex(p => p.Page == SettingsPage.Voice) + 1];

        (sounds.Page, sounds.Group).ShouldBe((SettingsPage.Sounds, "Raven"));
    }

    [Fact]
    public async Task Every_setting_has_a_page_the_sidebar_lists_and_a_description()
    {
        var list = await _settings.ListAsync(Ct);

        list.ShouldAllBe(s => SettingsPageItem.All.Any(p => p.Title == s.Page) && s.Description.Length > 0);
        list.Where(s => !s.ByVoice).ShouldAllBe(s => s.NotByVoice != null);
        list.Select(s => s.Name).ShouldBeUnique();
    }

    /// <summary>"Which voices do you have?": the list carries the voices and microphones there are now.</summary>
    [Fact]
    public async Task The_list_carries_the_voices_and_microphones_there_are_now()
    {
        await StartAsync();
        await _settings.SetAsync("voice engine", "Kokoro", Ct);
        _h.Shell.Raven.Microphones.Add(new MicrophoneDevice("m1", "Desk mic"));

        var list = await _settings.ListAsync(Ct);

        list.Single(s => s.Name == "voice").Values.ShouldBe(CodeSwitchX.Voice.Speech.SpeechSettings.VoicesOf(CodeSwitchX.Voice.Speech.SpeechEngine.Kokoro).Select(v => v.Name));
        list.Single(s => s.Name == "microphone").Values!.ShouldContain("Desk mic");
    }

    [Theory]
    [InlineData("the microphone settings", SettingsPage.Listening)]
    [InlineData("model", SettingsPage.Brain)]
    [InlineData("hooks", SettingsPage.ClaudeCode)]
    [InlineData("budget", SettingsPage.Usage)]
    [InlineData("idle", SettingsPage.Yard)]
    [InlineData("the yard settings", SettingsPage.Yard)]
    [InlineData("volume", SettingsPage.Sounds)]
    [InlineData("how loud", SettingsPage.Sounds)]
    [InlineData("the sound settings", SettingsPage.Sounds)]
    [InlineData("chats", SettingsPage.Brain)]
    [InlineData("the voice volume settings", SettingsPage.Sounds)]
    public void A_page_is_also_found_by_a_setting_on_it(string said, SettingsPage page) => AppSettings.PageNamed(said).ShouldBe(page);

    [Theory]
    [InlineData("settings")]
    [InlineData("the settings")]
    public async Task Open_settings_said_as_the_page_opens_settings(string page)
    {
        await StartAsync();

        await _settings.OpenAsync(page, Ct);

        _h.Shell.Mode.ShouldBe(ShellMode.Settings);
    }

    [Fact]
    public void A_page_name_two_pages_fit_asks_which()
    {
        var error = Should.Throw<YardActionException>(() => AppSettings.PageNamed("install"));

        error.Message.ShouldContain("ask the user which");
    }

    [Fact]
    public void A_count_too_large_for_any_number_is_none() => AppSettings.Number("999999999999999999999999 million").ShouldBeNull();

    [Fact]
    public async Task The_voice_model_note_is_only_given_when_qwen_speaks_and_it_changed()
    {
        await StartAsync();
        await _settings.SetAsync("voice engine", "Kokoro", Ct);

        (await _settings.SetAsync("voice model", "1.7B", Ct)).Note.ShouldBeNull("Kokoro does not speak with it");
        (await _settings.SetAsync("voice engine", "Kokoro", Ct)).Note.ShouldBeNull("nothing changed");
    }

    [Fact]
    public async Task Push_to_talk_is_a_name_of_its_own_the_other_way_round()
    {
        await StartAsync();

        (await _settings.GetAsync("push to talk", Ct)).Value.ShouldBe("on");
        await _settings.SetAsync("push to talk", "off", Ct);

        _h.Shell.Raven.PreferredMicMode.ShouldBe(MicMode.OpenMic);
    }

    [Fact]
    public async Task With_no_microphone_listed_the_refusal_says_so()
    {
        await StartAsync();
        _h.Shell.Raven.Microphones.Clear();

        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("microphone", "Blue Yeti", Ct))).Message.ShouldContain("No microphone");
    }

    // #172: the setting is the default; a mic tried on the panel is not it, and setting the default ends the trial.
    [Fact]
    public async Task The_microphone_setting_is_the_default_and_setting_it_ends_a_trial()
    {
        var headset = new MicrophoneDevice("id-headset", "Headset");
        var desk = new MicrophoneDevice("id-desk", "Desk mic");
        _h.Microphones.List().Returns([headset, desk]);
        _h.Microphones.Default().Returns(headset);
        await StartAsync();
        _h.Shell.Raven.SelectedMicrophone = desk;

        (await _settings.GetAsync("microphone", Ct)).Value.ShouldBe("Headset");
        await _settings.SetAsync("microphone", "Headset", Ct);

        _h.Shell.Raven.SelectedMicrophone.ShouldBe(headset, "the same default said again still ends the trial");
        _h.Shell.Raven.TrialMicrophone.ShouldBeNull();
    }

    [Fact]
    public async Task The_speaker_setting_is_the_default_and_setting_it_ends_a_trial()
    {
        var speakers = new SpeakerDevice("id-speakers", "Speakers");
        var headphones = new SpeakerDevice("id-headphones", "Headphones");
        _h.Speakers.List().Returns([speakers, headphones]);
        _h.Speakers.Default().Returns(speakers);
        await StartAsync();
        var choice = _h.Shell.Raven.Speakers!;
        choice.SelectedSpeaker = headphones;

        (await _settings.GetAsync("audio output", Ct)).Value.ShouldBe("Speakers");
        await _settings.SetAsync("speaker", "Speakers", Ct);

        choice.SelectedSpeaker.ShouldBe(speakers);
        choice.TrialSpeaker.ShouldBeNull();
        choice.PreferredSpeaker.ShouldBe(speakers);
    }

    [Fact]
    public async Task Opening_settings_brings_the_window_forward()
    {
        await StartAsync();
        var forward = 0;
        _h.Shell.ForwardRequested += () => forward++;

        await _settings.OpenAsync("voice", Ct);
        await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("hooks", "off", Ct));

        forward.ShouldBe(2);
    }

    [Theory]
    [InlineData("claude-sonnet-5")]
    [InlineData("claude-made-up-9")]
    public async Task An_id_no_alias_or_known_model_has_is_refused_for_raven_s_own_brain(string id)
    {
        await StartAsync();
        var before = _h.Shell.Settings.RavenBrainModel;

        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync("Raven's model", id, Ct))).Message.ShouldContain("Brain & chats");

        _h.Shell.Settings.RavenBrainModel.ShouldBe(before);
    }

    [Theory]
    [InlineData("1.500.000", 1_500_000L)]
    [InlineData("-200k", null)]
    [InlineData("99999999999999999999999999999 million", null)]
    public void Numbers_read_european_grouping_and_refuse_what_is_no_count(string said, long? number) => AppSettings.Number(said).ShouldBe(number);

    [Fact]
    public async Task The_budget_reads_back_the_same_whatever_the_culture()
    {
        await StartAsync();
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            await _settings.SetAsync("5-hour budget", "2000000", Ct);
            var said = (await _settings.GetAsync("5-hour budget", Ct)).Value;
            await _settings.SetAsync("5-hour budget", said, Ct);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }

        _h.Shell.Settings.FiveHourBudgetTokens.ShouldBe(2_000_000);
    }

    /// <summary>#516: where projects open is set by voice, however the two places are said.</summary>
    [Theory]
    [InlineData("open projects in", "in CodeSwitchX", ProjectPlace.CodeSwitchX)]
    [InlineData("project view", "code switch x", ProjectPlace.CodeSwitchX)]
    [InlineData("where projects open", "Visual Studio Code", ProjectPlace.VsCode)]
    [InlineData("open projects", "vs code", ProjectPlace.VsCode)]
    public async Task Raven_sets_where_projects_open(string name, string said, ProjectPlace place)
    {
        await StartAsync();
        _h.Shell.Settings.YardOpenProjectsIn = place == ProjectPlace.VsCode ? ProjectPlace.CodeSwitchX : ProjectPlace.VsCode;

        (await _settings.SetAsync(name, said, Ct)).Value.ShouldBe(place == ProjectPlace.VsCode ? "VS Code" : "CodeSwitchX");

        _h.Shell.Settings.YardOpenProjectsIn.ShouldBe(place);
        (await Should.ThrowAsync<YardActionException>(() => _settings.SetAsync(name, "Notepad", Ct))).Message.ShouldContain("Nothing was changed");
    }

    /// <summary>#520: "open everything in CodeSwitchX" leaves the projects with a place of their own, and Raven says which.</summary>
    [Fact]
    public async Task Setting_where_projects_open_names_those_that_keep_their_own_place()
    {
        await StartAsync();
        (await _settings.SetAsync("open projects in", "CodeSwitchX", Ct)).Note.ShouldBeNull();
        _h.Shell.Settings.SetPlaceOf(_h.App.Id, ProjectPlace.VsCode);

        (await _settings.SetAsync("open projects in", "CodeSwitchX", Ct)).Note.ShouldBe($"{_h.App.Name} keeps the place of its own: VS Code.");
        (await _settings.SetAsync("open projects in", "VS Code", Ct)).Note.ShouldBeNull("it opens there too");
    }
}
