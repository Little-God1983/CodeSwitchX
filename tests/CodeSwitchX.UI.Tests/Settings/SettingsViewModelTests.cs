using System.Text.Json.Nodes;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Data;
using CodeSwitchX.Ingest.Hooks;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Tests.Raven;
using CodeSwitchX.UI.Tests.Voice;
using CodeSwitchX.UI.Voice;
using CodeSwitchX.UI.Yard;
using CodeSwitchX.Voice;
using CodeSwitchX.Voice.Audio;
using CodeSwitchX.Voice.Speech;
using LittleGod.Speech;
using LittleGod.Speech.Listening;
using LittleGod.Speech.Sidecar;
using LittleGod.Speech.Speaking;
using LittleGod.Speech.Whisper;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Settings;

public partial class SettingsViewModelTests : IDisposable
{
    private readonly AppPaths _paths = new(Path.Combine(Path.GetTempPath(), "csx-settings-" + Guid.NewGuid().ToString("N")));
    private readonly ClaudeCodePaths _claude;
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly PersistenceWriterOptions _writerOptions = new();
    private readonly BrainSettings _brain = new();
    private readonly ChatSettings _chats = new();
    private readonly FakeEngineVoice _kokoro = new(SpeechEngine.Kokoro);
    private readonly FakeEngineVoice _qwen = new(SpeechEngine.Qwen);
    private readonly SpeechEngines _engines;
    private readonly SpeechSettings _speech;
    private readonly IWhisperModelStore _whisper = Substitute.For<IWhisperModelStore>();
    private readonly IWhisperTranscriber _dictation = Substitute.For<IWhisperTranscriber>();
    private readonly VoiceStatusViewModel _voice;
    private readonly AudioLevels _levels = new();
    private readonly FakeSounds _sounds = new();
    private readonly SoundLibrary _library;
    private readonly SoundPicks _picks;
    private readonly FakeSoundFiles _files = new();
    private readonly SettingsViewModel _vm;

    public SettingsViewModelTests()
    {
        _claude = new ClaudeCodePaths(Path.Combine(_paths.Root, "home"));
        _library = new SoundLibrary(_paths.SoundsDirectory);
        _picks = new SoundPicks(_library);
        _store.GetAsync<long?>(SettingKeys.FiveHourBudgetTokens, Arg.Any<CancellationToken>()).Returns(Task.FromResult<long?>(5_000_000));
        _store.GetAsync<string>(SettingKeys.RelayExecutable, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(null));
        _engines = new SpeechEngines([_kokoro, _qwen]);
        _speech = new SpeechSettings(_engines);
        var engines = _engines;
        _voice = new VoiceStatusViewModel(engines, _speech, _dictation, new ImmediateDispatcher());
        _vm = new SettingsViewModel(new ClaudeHookInstaller(_claude, NullLogger<ClaudeHookInstaller>.Instance), _store, _writerOptions, _brain, _chats,
            _speech, engines, _whisper, _voice, _paths, _claude, new FakeVoiceSamples(), new ImmediateDispatcher(), NullLogger<SettingsViewModel>.Instance,
            sounds: _sounds, levels: _levels, picks: _picks, library: _library, soundFiles: _files);
    }

    public void Dispose()
    {
        if (Directory.Exists(_paths.Root))
        {
            Directory.Delete(_paths.Root, recursive: true);
        }
    }

    /// <summary>
    /// The stored "store raw hook payloads" choice is read once, by the startup coordinator, into the writer before the first
    /// hook event; the view shows the writer's flag. A second read here could disagree with what the writer does.
    /// </summary>
    [Fact]
    public async Task Load_shows_the_writers_payload_choice_and_applies_the_other_persisted_values()
    {
        _writerOptions.StorePayloads = true;

        await _vm.LoadAsync(CancellationToken.None);

        _vm.StorePayloads.ShouldBeTrue();
        _writerOptions.StorePayloads.ShouldBeTrue();
        await _store.DidNotReceive().GetAsync<bool?>(SettingKeys.StorePayloads, Arg.Any<CancellationToken>());
        _vm.FiveHourBudgetTokens.ShouldBe(5_000_000);
        _vm.RelayExecutable.ShouldBe(Path.Combine(AppContext.BaseDirectory, "relay", "csx-hook.exe"));
        _vm.DataFolder.ShouldBe(_paths.Root);
        _vm.SettingsFile.ShouldBe(_claude.SettingsFile);
    }

    [Fact]
    public async Task Install_and_remove_hooks_update_the_status()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _vm.HookState.ShouldBe(HookInstallState.NotInstalled);

        await _vm.InstallHooksCommand.ExecuteAsync(null);
        _vm.HookState.ShouldBe(HookInstallState.Installed);
        _vm.HookStatusText.ShouldContain($"{ClaudeHookInstaller.Events.Length} of {ClaudeHookInstaller.Events.Length}");
        File.Exists(_claude.SettingsFile).ShouldBeTrue();

        await _vm.RemoveHooksCommand.ExecuteAsync(null);
        _vm.HookState.ShouldBe(HookInstallState.NotInstalled);
    }

    [Fact]
    public async Task Toggling_store_payloads_persists_and_updates_the_writer()
    {
        _writerOptions.StorePayloads = true;
        await _vm.LoadAsync(CancellationToken.None);

        _vm.StorePayloads = false;
        await FlushAsync();

        _writerOptions.StorePayloads.ShouldBeFalse();
        await _store.Received().SetAsync(SettingKeys.StorePayloads, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_tile_size_is_loaded_and_saved()
    {
        _store.GetAsync<double?>(SettingKeys.TileScale, Arg.Any<CancellationToken>()).Returns(Task.FromResult<double?>(1.25));
        await _vm.LoadAsync(CancellationToken.None);
        _vm.TileScale.ShouldBe(1.25);

        _vm.TileScale = 0.9;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.TileScale, 0.9, Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(SettingKeys.TileScale, 1.25, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_stored_tile_size_that_is_not_a_number_loads_as_normal_size_without_a_message_or_losing_the_other_settings()
    {
        _store.GetAsync<double?>(SettingKeys.TileScale, Arg.Any<CancellationToken>()).Returns(Task.FromException<double?>(new System.Text.Json.JsonException("not a number")));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.TileScale.ShouldBe(1);
        _vm.LastMessage.ShouldBeNull();
        _vm.FiveHourBudgetTokens.ShouldBe(5_000_000);
    }

    [Fact]
    public async Task A_failure_reading_the_other_settings_keeps_the_stored_tile_size()
    {
        _store.GetAsync<double?>(SettingKeys.TileScale, Arg.Any<CancellationToken>()).Returns(Task.FromResult<double?>(1.25));
        _store.GetAsync<long?>(SettingKeys.FiveHourBudgetTokens, Arg.Any<CancellationToken>()).Returns(Task.FromException<long?>(new InvalidOperationException("locked")));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.TileScale.ShouldBe(1.25);
    }

    [Fact]
    public async Task The_raven_panel_state_is_loaded_and_saved()
    {
        _store.GetAsync<bool?>(SettingKeys.RavenPanelOpen, Arg.Any<CancellationToken>()).Returns(Task.FromResult<bool?>(false));
        await _vm.LoadAsync(CancellationToken.None);
        _vm.RavenPanelOpen.ShouldBeFalse();

        _vm.RavenPanelOpen = true;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.RavenPanelOpen, true, Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenPanelOpen, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_missing_raven_panel_setting_means_open()
    {
        _store.GetAsync<bool?>(SettingKeys.RavenPanelOpen, Arg.Any<CancellationToken>()).Returns(Task.FromResult<bool?>(null));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenPanelOpen.ShouldBeTrue();
    }

    [Fact]
    public async Task The_raven_microphone_is_loaded_and_saved()
    {
        var headset = new MicrophoneDevice("{id}", "Headset");
        var desk = new MicrophoneDevice("{desk}", "Desk mic");
        _store.GetAsync<MicrophoneDevice>(SettingKeys.RavenMicrophone, Arg.Any<CancellationToken>()).Returns(Task.FromResult<MicrophoneDevice?>(headset));
        await _vm.LoadAsync(CancellationToken.None);
        _vm.RavenMicrophone.ShouldBe(headset);

        _vm.RavenMicrophone = desk;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.RavenMicrophone, desk, Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenMicrophone, headset, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unreadable_raven_settings_fall_back_to_an_open_panel_and_no_microphone_without_losing_the_other_settings()
    {
        _store.GetAsync<bool?>(SettingKeys.RavenPanelOpen, Arg.Any<CancellationToken>()).Returns(Task.FromException<bool?>(new System.Text.Json.JsonException("not a bool")));
        _store.GetAsync<MicrophoneDevice>(SettingKeys.RavenMicrophone, Arg.Any<CancellationToken>()).Returns(Task.FromException<MicrophoneDevice?>(new System.Text.Json.JsonException("not a device")));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenPanelOpen.ShouldBeTrue();
        _vm.RavenMicrophone.ShouldBeNull();
        _vm.LastMessage.ShouldBeNull();
        _vm.FiveHourBudgetTokens.ShouldBe(5_000_000);
    }

    [Fact]
    public async Task Ravens_model_is_loaded_into_the_brain_and_saved()
    {
        _store.GetAsync<string>(SettingKeys.RavenBrainModel, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("claude-sonnet-5-5"));
        await _vm.LoadAsync(CancellationToken.None);
        _vm.RavenBrainModel.ShouldBe("claude-sonnet-5-5");
        _brain.Model.ShouldBe("claude-sonnet-5-5");

        _vm.RavenBrainModel = "claude-opus-5-5";
        await FlushAsync();

        _brain.Model.ShouldBe("claude-opus-5-5");
        await _store.Received().SetAsync(SettingKeys.RavenBrainModel, "claude-opus-5-5", Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenBrainModel, "claude-sonnet-5-5", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Chat_zero_s_model_is_loaded_into_the_brain_and_saved_apart_from_the_windows()
    {
        _store.GetAsync<string>(SettingKeys.RavenOverviewModel, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("claude-sonnet-5-5"));
        await _vm.LoadAsync(CancellationToken.None);
        _vm.RavenOverviewModel.ShouldBe("claude-sonnet-5-5");
        _brain.OverviewModel.ShouldBe("claude-sonnet-5-5");
        _brain.Model.ShouldBe(BrainSettings.DefaultModel);

        _vm.RavenOverviewModel = "claude-opus-5-5";
        await FlushAsync();

        _brain.OverviewModel.ShouldBe("claude-opus-5-5");
        await _store.Received().SetAsync(SettingKeys.RavenOverviewModel, "claude-opus-5-5", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_catch_up_is_on_by_default_and_saved()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _vm.RavenCatchUp.ShouldBeTrue("the catch-up is on by default (#143)");

        _vm.RavenCatchUp = false;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.RavenCatchUp, false, Arg.Any<CancellationToken>());
    }

    /// <summary>#306: each slot plays its own shipped sound until the user picks another, and the chats' sounds follow it.</summary>
    [Fact]
    public async Task Each_slot_loads_its_default_when_nothing_is_stored()
    {
        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenSoundStart, _vm.RavenSoundFinish, _vm.RavenSoundQuestion, _vm.RavenSoundPermission, _vm.RavenSoundFail, _vm.RavenSoundName)
            .ShouldBe(("wood-knock", "marimba-rise", "kalimba-up", "bell-pair", "marimba-fall", "pluck-high"));
        _picks.For(SoundSlot.Finishes).ShouldBe("marimba-rise");
    }

    /// <summary>#306 review focus: a sound the pool no longer has (renamed, hand-edited) plays the slot's default, not nothing.</summary>
    [Theory]
    [InlineData("no-such-sound")]
    [InlineData("")]
    public async Task A_stored_sound_that_no_longer_exists_loads_the_slot_s_default(string stored)
    {
        _store.GetAsync<string>(SettingKeys.RavenSoundFinish, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(stored));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenSoundFinish.ShouldBe("marimba-rise");
        _picks.For(SoundSlot.Finishes).ShouldBe("marimba-rise");
    }

    [Fact]
    public async Task A_stored_none_loads_as_none()
    {
        _store.GetAsync<string>(SettingKeys.RavenSoundStart, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("none"));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenSoundStart.ShouldBe(SettingsViewModel.NoSound);
        _picks.For(SoundSlot.StartsWorking).ShouldBeNull();
    }

    [Fact]
    public async Task Picking_a_sound_persists_it_and_tells_the_picks()
    {
        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenSoundFail = "bell-soft";
        _vm.RavenSoundStart = SettingsViewModel.NoSound;
        await FlushAsync();

        _picks.For(SoundSlot.Fails).ShouldBe("bell-soft");
        _picks.For(SoundSlot.StartsWorking).ShouldBeNull();
        await _store.Received().SetAsync(SettingKeys.RavenSoundFail, "bell-soft", Arg.Any<CancellationToken>());
        await _store.Received().SetAsync(SettingKeys.RavenSoundStart, "none", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_play_button_plays_the_slot_s_pick_and_none_plays_nothing()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _vm.RavenSoundStart = SettingsViewModel.NoSound;

        _vm.PlaySlotSoundCommand.Execute(SoundSlot.Fails);
        _vm.PlaySlotSoundCommand.Execute(SoundSlot.StartsWorking);

        _sounds.Ids.ShouldBe(["marimba-fall"]);
    }

    private string Picked(string name, double seconds = 1) => TestSounds.Tone(Path.Combine(_paths.Root, "picked"), name, seconds);

    /// <summary>#307: a sound the user adds is listed, and every slot's picker offers it.</summary>
    [Fact]
    public async Task Adding_a_sound_lists_it_and_offers_it_to_every_slot()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _files.Next = Picked("Ding.wav");

        _vm.AddSoundCommand.Execute(null);

        var row = _vm.UserSounds.ShouldHaveSingleItem();
        (row.Name, row.Length).ShouldBe(("Ding", "1.0 s"));
        _vm.SoundChoices.Last().ShouldBe(new SettingsViewModel.SoundChoice(row.Id, "Ding"));
        _vm.SoundNotice.ShouldBeNull();
    }

    [Fact]
    public async Task A_long_sound_is_added_with_the_notice()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _files.Next = Picked("Long.wav", 12);

        _vm.AddSoundCommand.Execute(null);

        _vm.SoundNotice.ShouldBe("This sound is 12 s long. Only the first 3 s will be used.");
        _vm.UserSounds.ShouldHaveSingleItem().Length.ShouldBe("3.0 s");
    }

    [Fact]
    public async Task An_unreadable_file_shows_why_and_adds_nothing()
    {
        await _vm.LoadAsync(CancellationToken.None);
        var bad = Path.Combine(Directory.CreateDirectory(_paths.Root).FullName, "bad.mp3");
        File.WriteAllText(bad, "no sound");
        _files.Next = bad;

        _vm.AddSoundCommand.Execute(null);

        _vm.SoundNotice.ShouldNotBeNull().ShouldStartWith("This file can't be used as a sound: ");
        _vm.UserSounds.ShouldBeEmpty();
    }

    [Fact]
    public async Task Cancelling_the_picker_adds_nothing()
    {
        await _vm.LoadAsync(CancellationToken.None);

        _vm.AddSoundCommand.Execute(null);

        _vm.UserSounds.ShouldBeEmpty();
        _vm.SoundNotice.ShouldBeNull();
    }

    /// <summary>#307 review focus 5: removing the sound three slots use sets those back to their defaults, the others keep theirs.</summary>
    [Fact]
    public async Task Removing_a_sound_in_use_sets_its_slots_back_to_their_defaults()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _files.Next = Picked("Ding.wav");
        _vm.AddSoundCommand.Execute(null);
        var id = _vm.UserSounds.Single().Id;
        (_vm.RavenSoundStart, _vm.RavenSoundFinish, _vm.RavenSoundFail) = (id, id, id);
        _vm.RavenSoundQuestion = "bell-soft";

        _vm.RemoveSoundCommand.Execute(id);
        await FlushAsync();

        (_vm.RavenSoundStart, _vm.RavenSoundFinish, _vm.RavenSoundFail, _vm.RavenSoundQuestion)
            .ShouldBe(("wood-knock", "marimba-rise", "marimba-fall", "bell-soft"));
        _vm.UserSounds.ShouldBeEmpty();
        _vm.SoundChoices.ShouldNotContain(c => c.Id == id);
        _picks.For(SoundSlot.Finishes).ShouldBe("marimba-rise");
        await _store.Received().SetAsync(SettingKeys.RavenSoundFinish, "marimba-rise", Arg.Any<CancellationToken>());
    }

    /// <summary>Review round 1 of #307: a picked sound whose file was deleted outside the app puts its slot back to the default, not to silence.</summary>
    [Fact]
    public async Task A_picked_sound_whose_file_went_missing_puts_its_slot_back_to_the_default()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _files.Next = Picked("Ding.wav");
        _vm.AddSoundCommand.Execute(null);
        var id = _vm.UserSounds.Single().Id;
        _vm.RavenSoundFail = id;
        File.Delete(Path.Combine(_paths.SoundsDirectory, id + ".wav")); // in Explorer

        _files.Next = Picked("Dong.wav");
        _vm.AddSoundCommand.Execute(null); // the pool changes: the missing one leaves the pickers

        _vm.RavenSoundFail.ShouldBe("marimba-fall");
        _vm.SoundChoices.ShouldNotContain(c => c.Id == id);
    }

    /// <summary>Review round 2 of #307: a sound that cannot be removed keeps its slots and says why.</summary>
    [Fact]
    public async Task A_sound_that_cannot_be_removed_keeps_its_slots_and_says_why()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _files.Next = Picked("Ding.wav");
        _vm.AddSoundCommand.Execute(null);
        var id = _vm.UserSounds.Single().Id;
        _vm.RavenSoundFail = id;
        var index = Path.Combine(_paths.SoundsDirectory, "index.json");
        File.SetAttributes(index, FileAttributes.ReadOnly);
        try
        {
            _vm.RemoveSoundCommand.Execute(id);
        }
        finally
        {
            File.SetAttributes(index, FileAttributes.Normal);
        }

        _vm.RavenSoundFail.ShouldBe(id);
        _vm.UserSounds.ShouldHaveSingleItem();
        _vm.SoundNotice.ShouldNotBeNull().ShouldStartWith("This sound could not be removed: ");
    }

    /// <summary>Review round 3 of #307: opening Settings shows a sound whose file was deleted outside the app as gone.</summary>
    [Fact]
    public async Task Opening_settings_shows_a_sound_deleted_outside_as_gone()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _files.Next = Picked("Ding.wav");
        _vm.AddSoundCommand.Execute(null);
        var id = _vm.UserSounds.Single().Id;
        File.Delete(Path.Combine(_paths.SoundsDirectory, id + ".wav"));

        _vm.Refresh();

        _vm.UserSounds.ShouldBeEmpty();
        _vm.SoundChoices.ShouldNotContain(c => c.Id == id);
    }

    /// <summary>Review round 3 of #307: the lists follow the pool when its order changes too, with no item twice.</summary>
    [Theory]
    [InlineData("AB", "BA")]
    [InlineData("ABC", "CA")]
    [InlineData("A", "BAC")]
    public void The_lists_follow_the_pool_in_its_order(string shown, string wanted)
    {
        var list = new System.Collections.ObjectModel.ObservableCollection<char>(shown);

        SettingsViewModel.Follow(list, [.. wanted]);

        new string([.. list]).ShouldBe(wanted);
    }

    [Fact]
    public async Task A_stored_pick_of_a_user_sound_loads()
    {
        var id = _library.Add(Picked("Ding.wav")).Sound.Id;
        _store.GetAsync<string>(SettingKeys.RavenSoundFail, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(id));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenSoundFail.ShouldBe(id);
        _vm.UserSounds.ShouldHaveSingleItem().Id.ShouldBe(id);
    }

    [Fact]
    public async Task A_user_sound_plays_from_its_row()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _files.Next = Picked("Ding.wav");
        _vm.AddSoundCommand.Execute(null);
        var id = _vm.UserSounds.Single().Id;

        _vm.PlayUserSoundCommand.Execute(id);

        _sounds.Ids.ShouldBe([id]);
    }

    [Fact]
    public void The_pickers_offer_none_then_the_pool()
    {
        _vm.SoundChoices.First().ShouldBe(new SettingsViewModel.SoundChoice(SettingsViewModel.NoSound, "None"));
        _vm.SoundChoices.Skip(1).Select(c => c.Id).ShouldBe(ShippedSounds.All.Select(s => s.Id));
    }

    /// <summary>#143: the catch-up is on unless the user stored it off; a stored "off" stays off.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task The_catch_up_is_on_unless_stored_off(bool? stored, bool loaded)
    {
        _store.GetAsync<bool?>(SettingKeys.RavenCatchUp, Arg.Any<CancellationToken>()).Returns(Task.FromResult(stored));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenCatchUp.ShouldBe(loaded);
    }

    /// <summary>#152: the pause between messages is 3 s until changed, saved, and a stored one the page does not offer is 3 s.</summary>
    [Theory]
    [InlineData(null, 3)]
    [InlineData(10, 10)]
    [InlineData(4, 3)]
    public async Task The_pause_between_messages_defaults_to_3_s_and_is_saved(int? stored, int loaded)
    {
        _store.GetAsync<int?>(SettingKeys.RavenPauseSeconds, Arg.Any<CancellationToken>()).Returns(Task.FromResult(stored));

        await _vm.LoadAsync(CancellationToken.None);
        _vm.RavenPauseSeconds.ShouldBe(loaded);
        _vm.RavenPauseSeconds = 5;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.RavenPauseSeconds, 5, Arg.Any<CancellationToken>());
    }

    /// <summary>#305: the sounds play at 60 % and Raven's voice at full until changed, and the audio follows from the start.</summary>
    [Fact]
    public async Task Volumes_default_to_60_and_100_and_reach_the_audio_levels()
    {
        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenSoundVolume, _vm.RavenVoiceVolume).ShouldBe((60, 100));
        (_levels.Sounds, _levels.Voice).ShouldBe((AudioLevels.GainOf(60), 1f));
    }

    [Fact]
    public async Task A_volume_set_is_stored_and_heard_at_once()
    {
        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenVoiceVolume = 50;
        _vm.RavenSoundVolume = 20;
        await FlushAsync();

        (_levels.Voice, _levels.Sounds).ShouldBe((0.25f, AudioLevels.GainOf(20)));
        await _store.Received().SetAsync(SettingKeys.RavenVoiceVolume, 50, Arg.Any<CancellationToken>());
        await _store.Received().SetAsync(SettingKeys.RavenSoundVolume, 20, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(250)]
    [InlineData(-5)]
    public async Task A_stored_volume_out_of_range_loads_as_the_default(int stored)
    {
        _store.GetAsync<int?>(SettingKeys.RavenSoundVolume, Arg.Any<CancellationToken>()).Returns(Task.FromResult<int?>(stored));
        _store.GetAsync<int?>(SettingKeys.RavenVoiceVolume, Arg.Any<CancellationToken>()).Returns(Task.FromResult<int?>(stored));

        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenSoundVolume, _vm.RavenVoiceVolume).ShouldBe((60, 100));
    }

    [Fact]
    public async Task A_stored_volume_that_cannot_be_read_loads_as_the_default()
    {
        _store.GetAsync<int?>(SettingKeys.RavenVoiceVolume, Arg.Any<CancellationToken>()).Returns(Task.FromException<int?>(new FormatException("not a number")));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenVoiceVolume.ShouldBe(100);
    }

    [Fact]
    public void Playing_the_sound_level_plays_the_chime_once()
    {
        _vm.PlaySoundLevelCommand.Execute(null);

        _sounds.Plays.ShouldBe(1);
    }

    /// <summary>#164: a closed chat is not kept and an idle one never hidden until the user says so; a stored time the page does not offer is neither.</summary>
    [Theory]
    [InlineData(null, 0, null, 0)]
    [InlineData(10, 10, 12, 12)]
    [InlineData(7, 0, 5, 0)]
    public async Task The_Yard_s_times_default_to_off_and_never_and_are_saved(int? storedKeep, int keep, int? storedHide, int hide)
    {
        _store.GetAsync<int?>(SettingKeys.YardKeepClosedMinutes, Arg.Any<CancellationToken>()).Returns(Task.FromResult(storedKeep));
        _store.GetAsync<int?>(SettingKeys.YardHideIdleHours, Arg.Any<CancellationToken>()).Returns(Task.FromResult(storedHide));

        await _vm.LoadAsync(CancellationToken.None);
        (_vm.YardKeepClosedMinutes, _vm.YardHideIdleHours).ShouldBe((keep, hide));
        _vm.YardKeepClosedMinutes = 5;
        _vm.YardHideIdleHours = 24;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.YardKeepClosedMinutes, 5, Arg.Any<CancellationToken>());
        await _store.Received().SetAsync(SettingKeys.YardHideIdleHours, 24, Arg.Any<CancellationToken>());
    }

    /// <summary>#295: a tile shows 6 chats until the user says otherwise; a stored count the page does not offer is the default too.</summary>
    [Theory]
    [InlineData(null, YardViewModel.DefaultMaxChats)]
    [InlineData(9, 9)]
    [InlineData(3, YardViewModel.DefaultMaxChats)]
    public async Task The_most_chats_on_a_tile_defaults_to_six_and_is_saved(int? stored, int most)
    {
        _store.GetAsync<int?>(SettingKeys.YardMaxChats, Arg.Any<CancellationToken>()).Returns(Task.FromResult(stored));

        await _vm.LoadAsync(CancellationToken.None);
        _vm.YardMaxChats.ShouldBe(most);
        _vm.YardMaxChats = 10;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.YardMaxChats, 10, Arg.Any<CancellationToken>());
    }

    /// <summary>#295: before it, the tile size zoomed the text too; the text keeps that size until the user changes it.</summary>
    [Fact]
    public async Task A_font_size_never_stored_starts_at_the_tile_size()
    {
        _store.GetAsync<double?>(SettingKeys.TileScale, Arg.Any<CancellationToken>()).Returns(Task.FromResult<double?>(1.5));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.FontScale.ShouldBe(1.5);
    }

    [Fact]
    public async Task The_font_size_is_loaded_and_saved()
    {
        _store.GetAsync<double?>(SettingKeys.FontScale, Arg.Any<CancellationToken>()).Returns(Task.FromResult<double?>(1.25));
        await _vm.LoadAsync(CancellationToken.None);
        _vm.FontScale.ShouldBe(1.25);

        _vm.FontScale = 0.9;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.FontScale, 0.9, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Firefox")]
    [InlineData("PR")]
    [InlineData("pull requests")]
    public void A_search_for_a_browser_or_pull_requests_finds_the_GitHub_page(string search)
    {
        _vm.Search = search;

        _vm.Pages.ShouldContain(p => p.Page == SettingsPage.GitHub);
    }

    [Fact]
    public async Task Opening_the_page_reads_the_accounts_again()
    {
        var gh = Substitute.For<CodeSwitchX.Core.GitHub.IGhCli>();
        gh.AccountsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(CodeSwitchX.Core.GitHub.GhAccounts.Of([])));
        var catalog = new CodeSwitchX.Hosting.Browsers.BrowserCatalog(Substitute.For<CodeSwitchX.Hosting.Browsers.IBrowserSource>());
        var browsers = new CodeSwitchX.UI.GitHub.GitHubBrowsers(catalog, _store, _ => true, NullLogger<CodeSwitchX.UI.GitHub.GitHubBrowsers>.Instance);
        var page = new GitHubPageViewModel(gh, browsers, catalog);
        var engines = _engines;
        var vm = new SettingsViewModel(new ClaudeHookInstaller(_claude, NullLogger<ClaudeHookInstaller>.Instance), _store, _writerOptions, _brain, _chats,
            _speech, engines, _whisper, _voice, _paths, _claude, new FakeVoiceSamples(), new ImmediateDispatcher(), NullLogger<SettingsViewModel>.Instance,
            sounds: _sounds, levels: _levels, picks: _picks, library: _library, soundFiles: _files, gitHub: page);
        vm.GitHub.ShouldBeSameAs(page);

        // The accounts are read off the UI thread, so each read is waited for.
        Task Read()
        {
            var done = new TaskCompletionSource();
            page.PropertyChanged += (_, _) => done.TrySetResult();
            return done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        var read = Read();
        vm.OpenPage(SettingsPage.GitHub);
        await read;
        await gh.Received(1).AccountsAsync(Arg.Any<CancellationToken>());
        gh.AccountsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(CodeSwitchX.Core.GitHub.GhAccounts.Of(["fresh"])));
        vm.OpenPage(SettingsPage.Yard);
        read = Read();
        vm.OpenPage(SettingsPage.GitHub);
        await read;

        await gh.Received(2).AccountsAsync(Arg.Any<CancellationToken>());
        page.Accounts.Select(a => a.Login).ShouldBe(["fresh"]);

        gh.AccountsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(CodeSwitchX.Core.GitHub.GhAccounts.Of(["again"])));
        read = Read();
        vm.Refresh(); // Settings shown again on the page it was left on
        await read;
        await gh.Received(3).AccountsAsync(Arg.Any<CancellationToken>());
        page.Accounts.Select(a => a.Login).ShouldBe(["again"]);
    }

    /// <summary>#162: folded, the search box is gone, and a search left in it would filter the pages with no way to clear it.</summary>
    [Fact]
    public void A_search_is_cleared_when_the_sidebar_folds()
    {
        _vm.Search = "budget";
        _vm.Pages.ShouldHaveSingleItem().Page.ShouldBe(SettingsPage.Usage);

        _vm.IsSidebarFolded = true;

        _vm.Search.ShouldBe("");
        _vm.Pages.Count.ShouldBe(SettingsPageItem.All.Count);

        _vm.IsSidebarFolded = false;
        _vm.Search.ShouldBe("budget", "narrow only for a moment, the search is given back");
    }

    /// <summary>A page picked while folded stays: the search given back would have taken the user off it.</summary>
    [Fact]
    public void A_search_that_does_not_find_the_page_picked_while_folded_is_not_given_back()
    {
        _vm.Search = "budget";
        _vm.IsSidebarFolded = true;
        _vm.ListedPage = _vm.Pages.First(p => p.Page == SettingsPage.Shortcuts);

        _vm.IsSidebarFolded = false;

        (_vm.Search, _vm.Page).ShouldBe(("", SettingsPage.Shortcuts));
    }

    [Fact]
    public void A_page_opened_while_folded_drops_the_search_put_aside()
    {
        _vm.Search = "hotkey";
        _vm.IsSidebarFolded = true;

        _vm.OpenPage(SettingsPage.Shortcuts);
        _vm.IsSidebarFolded = false;

        _vm.Search.ShouldBe("");
    }

    [Fact]
    public void The_Yard_s_times_are_offered_in_words()
    {
        _vm.KeepClosedChoices.Select(c => c.Label).ShouldBe(["Off", "1 minute", "5 minutes", "10 minutes", "30 minutes"]);
        _vm.HideIdleChoices.Select(c => c.Label).ShouldBe(["Never", "1 hour", "4 hours", "12 hours", "24 hours"]);
    }

    [Fact]
    public async Task No_stored_model_for_chat_zero_means_the_default()
    {
        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenOverviewModel.ShouldBe(BrainSettings.DefaultOverviewModel);
        _brain.OverviewModel.ShouldBe("claude-sonnet-5-6");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task No_stored_model_means_the_default(string? stored)
    {
        _store.GetAsync<string>(SettingKeys.RavenBrainModel, Arg.Any<CancellationToken>()).Returns(Task.FromResult(stored));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenBrainModel.ShouldBe(BrainSettings.DefaultModel);
        _brain.Model.ShouldBe("claude-sonnet-5-6");
    }

    private void Stored(string key, string? model) => _store.GetAsync<string>(key, Arg.Any<CancellationToken>()).Returns(Task.FromResult(model));

    private void Moved(bool? moved) => _store.GetAsync<bool?>(SettingKeys.RavenModelsMoved, Arg.Any<CancellationToken>()).Returns(Task.FromResult(moved));

    /// <summary>
    /// #487: the old default, stored by an earlier change of it, would keep the new one from whoever has it. Both are written before the load
    /// is over, whatever closes the app then, and the mark that says so last.
    /// </summary>
    [Fact]
    public async Task The_old_default_stored_becomes_the_new_one_and_that_is_saved_with_the_load()
    {
        Stored(SettingKeys.RavenBrainModel, "claude-haiku-5-5");
        Stored(SettingKeys.RavenOverviewModel, "claude-haiku-5-5");

        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenBrainModel, _vm.RavenOverviewModel).ShouldBe(("claude-sonnet-5-6", "claude-sonnet-5-6"));
        (_brain.Model, _brain.OverviewModel).ShouldBe(("claude-sonnet-5-6", "claude-sonnet-5-6"));
        Received.InOrder(() =>
        {
            _store.SetAsync(SettingKeys.RavenBrainModel, "claude-sonnet-5-6", Arg.Any<CancellationToken>());
            _store.SetAsync(SettingKeys.RavenOverviewModel, "claude-sonnet-5-6", Arg.Any<CancellationToken>());
            _store.SetAsync(SettingKeys.RavenModelsMoved, true, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Moved_once_the_small_model_stays_where_the_user_sets_it()
    {
        Stored(SettingKeys.RavenBrainModel, "claude-haiku-5-5");
        Stored(SettingKeys.RavenOverviewModel, "claude-haiku-5-5");
        Moved(true);

        await _vm.LoadAsync(CancellationToken.None);
        await FlushAsync();

        (_vm.RavenBrainModel, _vm.RavenOverviewModel).ShouldBe(("claude-haiku-5-5", "claude-haiku-5-5"));
        (_brain.Model, _brain.OverviewModel).ShouldBe(("claude-haiku-5-5", "claude-haiku-5-5"));
        await _store.DidNotReceive().SetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenModelsMoved, Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Whatever was found, the move is over: a small model set tomorrow is the user's own.</summary>
    [Theory]
    [InlineData("claude-opus-5-6", "claude-opus-5-6")]
    [InlineData(null, "claude-sonnet-5-6")]
    public async Task Another_model_stored_or_none_stays_and_the_move_is_over(string? stored, string runs)
    {
        Stored(SettingKeys.RavenBrainModel, stored);

        await _vm.LoadAsync(CancellationToken.None);
        await FlushAsync();

        _vm.RavenBrainModel.ShouldBe(runs);
        await _store.Received(1).SetAsync(SettingKeys.RavenModelsMoved, true, Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Each_model_moves_by_itself()
    {
        Stored(SettingKeys.RavenBrainModel, "claude-opus-5-6");
        Stored(SettingKeys.RavenOverviewModel, "claude-haiku-5-5");

        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenBrainModel, _vm.RavenOverviewModel).ShouldBe(("claude-opus-5-6", "claude-sonnet-5-6"));
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenBrainModel, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A move that is not all written is no move: it is made again at the next start, and this run has the new default all the same.</summary>
    [Fact]
    public async Task A_move_that_cannot_be_saved_is_not_marked_as_made()
    {
        Stored(SettingKeys.RavenBrainModel, "claude-haiku-5-5");
        Stored(SettingKeys.RavenOverviewModel, "claude-haiku-5-5");
        _store.SetAsync(SettingKeys.RavenOverviewModel, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("database is locked")));

        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenBrainModel, _vm.RavenOverviewModel).ShouldBe(("claude-sonnet-5-6", "claude-sonnet-5-6"));
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenModelsMoved, Arg.Any<bool>(), Arg.Any<CancellationToken>());
        _vm.LastMessage.ShouldBeNull();
        _vm.FiveHourBudgetTokens.ShouldBe(5_000_000, "the settings after it are read all the same");
    }

    /// <summary>Whether it was made before is not known: a small model the user set since must not be taken from them.</summary>
    [Fact]
    public async Task A_mark_that_cannot_be_read_moves_nothing()
    {
        Stored(SettingKeys.RavenBrainModel, "claude-haiku-5-5");
        _store.GetAsync<bool?>(SettingKeys.RavenModelsMoved, Arg.Any<CancellationToken>()).Returns(Task.FromException<bool?>(new IOException("database is locked")));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenBrainModel.ShouldBe("claude-haiku-5-5");
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenModelsMoved, Arg.Any<bool>(), Arg.Any<CancellationToken>());
        _vm.FiveHourBudgetTokens.ShouldBe(5_000_000);
    }

    /// <summary>
    /// The start moved the models and could not store that it did, so the next one would move them again. What the user sets meanwhile is their
    /// own, the old default too, and with it the move is over.
    /// </summary>
    [Theory]
    [InlineData(SettingKeys.RavenBrainModel)]
    [InlineData(SettingKeys.RavenOverviewModel)]
    public async Task A_model_the_user_sets_ends_a_move_whose_mark_could_not_be_saved(string set)
    {
        Stored(SettingKeys.RavenBrainModel, "claude-haiku-5-5");
        Stored(SettingKeys.RavenOverviewModel, "claude-haiku-5-5");
        var locked = true;
        _store.SetAsync(SettingKeys.RavenModelsMoved, true, Arg.Any<CancellationToken>())
            .Returns(_ => locked ? Task.FromException(new IOException("database is locked")) : Task.CompletedTask);
        await _vm.LoadAsync(CancellationToken.None);
        locked = false;
        _store.ClearReceivedCalls();

        if (set == SettingKeys.RavenBrainModel)
        {
            _vm.RavenBrainModel = "claude-haiku-5-5";
        }
        else
        {
            _vm.RavenOverviewModel = "claude-haiku-5-5";
        }

        await FlushAsync();
        var saved = _store.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(ISettingsStore.SetAsync))
            .Select(c => (Key: (string)c.GetArguments()[0]!, Value: c.GetArguments()[1])).ToList();
        saved.Where(s => s.Key == set).ShouldAllBe(s => Equals(s.Value, "claude-haiku-5-5"));
        saved.ShouldContain((set, "claude-haiku-5-5"));
        saved[^1].ShouldBe((SettingKeys.RavenModelsMoved, true), "after the models");
    }

    /// <summary>
    /// What could not be saved may be the other model's move: marked as made without it, that one would be the old default for good. So the mark
    /// is stored after both, and not when either still cannot be, whichever of the two the user sets.
    /// </summary>
    /// <param name="unsaved">The model whose move could not be saved at the start; the user sets the other one.</param>
    [Theory]
    [InlineData(SettingKeys.RavenOverviewModel, false)]
    [InlineData(SettingKeys.RavenOverviewModel, true)]
    [InlineData(SettingKeys.RavenBrainModel, false)]
    [InlineData(SettingKeys.RavenBrainModel, true)]
    public async Task The_move_is_marked_only_with_both_models_stored(string unsaved, bool stillLocked)
    {
        Stored(SettingKeys.RavenBrainModel, "claude-haiku-5-5");
        Stored(SettingKeys.RavenOverviewModel, "claude-haiku-5-5");
        var locked = true;
        _store.SetAsync(unsaved, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => locked ? Task.FromException(new IOException("database is locked")) : Task.CompletedTask);
        await _vm.LoadAsync(CancellationToken.None);
        locked = stillLocked;
        _store.ClearReceivedCalls();

        string set;
        if (unsaved == SettingKeys.RavenOverviewModel)
        {
            set = SettingKeys.RavenBrainModel;
            _vm.RavenBrainModel = "claude-opus-5-6";
        }
        else
        {
            set = SettingKeys.RavenOverviewModel;
            _vm.RavenOverviewModel = "claude-opus-5-6";
        }

        await FlushAsync();

        await _store.Received().SetAsync(set, "claude-opus-5-6", Arg.Any<CancellationToken>());
        await _store.Received().SetAsync(unsaved, "claude-sonnet-5-6", Arg.Any<CancellationToken>());
        await _store.Received(stillLocked ? 0 : 1).SetAsync(SettingKeys.RavenModelsMoved, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_move_marked_with_the_load_is_not_marked_again_with_every_change()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _store.ClearReceivedCalls();

        _vm.RavenBrainModel = "claude-opus-5-6";
        await FlushAsync();

        await _store.Received(1).SetAsync(SettingKeys.RavenBrainModel, "claude-opus-5-6", Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenOverviewModel, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenModelsMoved, Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_blank_model_typed_in_runs_the_default_without_the_box_being_rewritten()
    {
        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenBrainModel = "  ";

        _vm.RavenBrainModel.ShouldBe("  ");
        _brain.Model.ShouldBe(BrainSettings.DefaultModel);
    }

    /// <summary>Bounded: a queued save that never finishes must fail this test, not hang the run.</summary>
    private async Task FlushAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _vm.FlushSavesAsync(timeout.Token);
    }

    [Fact]
    public async Task The_flush_at_exit_waits_for_a_save_still_running()
    {
        await _vm.LoadAsync(CancellationToken.None);
        var stored = new List<long?>();
        _store.SetAsync(SettingKeys.FiveHourBudgetTokens, Arg.Any<long?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await Task.Delay(200); // one SQLite write
            lock (stored)
            {
                stored.Add(call.ArgAt<long?>(1));
            }
        });

        _vm.FiveHourBudgetTokens = 7;
        await FlushAsync();

        stored.ShouldBe([7L], "the value changed right before the exit must be in the database when the host stops");
    }

    [Fact]
    public async Task Saves_of_one_key_that_pile_up_behind_a_slow_one_collapse_to_the_latest_value()
    {
        await _vm.LoadAsync(CancellationToken.None);
        var stored = new List<long?>();
        var firstSaveRunning = new TaskCompletionSource();
        _store.SetAsync(SettingKeys.FiveHourBudgetTokens, Arg.Any<long?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var value = call.ArgAt<long?>(1);
            if (value == 1)
            {
                firstSaveRunning.SetResult();
                await Task.Delay(200); // the first save is the slow one
            }

            lock (stored)
            {
                stored.Add(value);
            }
        });

        _vm.FiveHourBudgetTokens = 1;
        await firstSaveRunning.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        _vm.FiveHourBudgetTokens = 2;
        _vm.FiveHourBudgetTokens = 3;
        await FlushAsync();

        stored.ShouldBe([1L, 3L], "only the latest value of a key matters once the save before it is running");
    }

    [Fact]
    public async Task A_save_that_hangs_is_given_up_after_the_save_timeout_and_does_not_hold_the_next_key_back()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _vm.SaveTimeout = TimeSpan.FromMilliseconds(200);
        _store.SetAsync(SettingKeys.FiveHourBudgetTokens, Arg.Any<long?>(), Arg.Any<CancellationToken>())
            .Returns(new TaskCompletionSource().Task); // a write waiting out SQLite's busy timeout, and one that ignores the token

        _vm.FiveHourBudgetTokens = 1;
        _vm.StorePayloads = true;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.StorePayloads, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_hooks_returns_to_the_ui_thread_before_a_locked_settings_json_is_given_up()
    {
        // The installer retries the replace for about half a second while another process holds the file; the click must not freeze the window for it.
        await _vm.LoadAsync(CancellationToken.None);
        Directory.CreateDirectory(_claude.ClaudeDirectory);
        File.WriteAllText(_claude.SettingsFile, "{}");
        using var holder = new FileStream(_claude.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read); // readable, not replaceable
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var install = _vm.InstallHooksCommand.ExecuteAsync(null);

        sw.ElapsedMilliseconds.ShouldBeLessThan(200, "the retries run off the calling thread");
        await install.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _vm.LastMessage.ShouldNotBeNull(_vm.HookStatusText).ShouldContain("Cannot write");
    }

    [Fact]
    public async Task A_partial_install_names_the_missing_events_and_says_to_install_again()
    {
        await _vm.LoadAsync(CancellationToken.None);
        await _vm.InstallHooksCommand.ExecuteAsync(null);
        var settings = JsonNode.Parse(File.ReadAllText(_claude.SettingsFile))!.AsObject();
        settings["hooks"]!.AsObject().Remove("StopFailure");
        File.WriteAllText(_claude.SettingsFile, settings.ToJsonString());

        _vm.Refresh();

        _vm.HookState.ShouldBe(HookInstallState.Partial);
        _vm.HookStatusText.ShouldContain("StopFailure");
        _vm.HookStatusText.ShouldContain("Install again", Case.Sensitive, "the text must say what to do");
    }

    [Fact]
    public async Task An_outdated_install_says_the_entries_are_out_of_date_and_to_install_again()
    {
        // Since L6 an entry at the same path in the old shell form is Outdated too, so "a different csx-hook.exe" was not always true.
        await _vm.LoadAsync(CancellationToken.None);
        await _vm.InstallHooksCommand.ExecuteAsync(null);
        var settings = JsonNode.Parse(File.ReadAllText(_claude.SettingsFile))!.AsObject();
        settings["hooks"]!["Stop"]![0]!["hooks"]![0] = new JsonObject { ["type"] = "command", ["command"] = $"\"{_vm.RelayExecutable}\" Stop", ["timeout"] = 5 };
        File.WriteAllText(_claude.SettingsFile, settings.ToJsonString());

        _vm.Refresh();

        _vm.HookState.ShouldBe(HookInstallState.Outdated);
        _vm.HookStatusText.ShouldContain("out of date");
        _vm.HookStatusText.ShouldContain("Install again", Case.Sensitive, "the text must say what to do");
    }

    [Fact]
    public async Task A_settings_json_that_cannot_be_read_says_why_from_the_start_instead_of_not_installed()
    {
        Directory.CreateDirectory(_claude.ClaudeDirectory);
        File.WriteAllText(_claude.SettingsFile, "{ broken");

        await _vm.LoadAsync(CancellationToken.None);

        _vm.HookState.ShouldBe(HookInstallState.Unreadable);
        _vm.HookStatusText.ShouldContain("not valid JSON");
    }

    [Fact]
    public async Task Malformed_settings_json_surfaces_as_a_message_not_a_crash()
    {
        Directory.CreateDirectory(_claude.ClaudeDirectory);
        File.WriteAllText(_claude.SettingsFile, "{ broken");
        await _vm.LoadAsync(CancellationToken.None);

        await _vm.InstallHooksCommand.ExecuteAsync(null);

        _vm.LastMessage.ShouldNotBeNull().ShouldContain("not valid JSON");
        File.ReadAllText(_claude.SettingsFile).ShouldBe("{ broken");
    }

    [Fact]
    public async Task Saves_of_one_setting_land_in_the_order_the_value_changed()
    {
        await _vm.LoadAsync(CancellationToken.None);
        var stored = new List<long?>();
        var firstSaveRunning = new TaskCompletionSource();
        _store.SetAsync(SettingKeys.FiveHourBudgetTokens, Arg.Any<long?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var value = call.ArgAt<long?>(1);
            if (value == 1)
            {
                firstSaveRunning.SetResult();
                await Task.Delay(100); // the first save is the slow one (one SQLite write)
            }

            lock (stored)
            {
                stored.Add(value);
            }
        });

        _vm.FiveHourBudgetTokens = 1;
        await firstSaveRunning.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        _vm.FiveHourBudgetTokens = 2;
        await FlushAsync();

        stored.ShouldBe([1L, 2L], "the value stored last must be the one the view shows");
    }

    [Fact]
    public async Task The_chat_defaults_and_model_names_are_loaded_into_the_chats_Raven_starts()
    {
        _store.GetAsync<string>(SettingKeys.RavenModelAliases, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("Fable = claude-fable-5-2"));
        _store.GetAsync<string>(SettingKeys.RavenChatModel, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("Fable"));
        _store.GetAsync<string>(SettingKeys.RavenChatEffort, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("high"));

        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenChatModel, _vm.RavenChatEffort).ShouldBe(("Fable", "high"));
        _chats.Defaults.ShouldBe(new ChatDefaults("Fable", "high"));
        _chats.DefaultModelId.ShouldBe("claude-fable-5-2");
        _vm.ChatModelChoices.ShouldBe([SettingsViewModel.ClaudeDefault, "Fable"]);
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenChatModel, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Nothing_stored_leaves_model_and_effort_to_Claude_Code()
    {
        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenChatModel, _vm.RavenChatEffort).ShouldBe((SettingsViewModel.ClaudeDefault, SettingsViewModel.ClaudeDefault));
        _chats.Defaults.ShouldBe(new ChatDefaults(null, null));
        _chats.Aliases.ShouldBe(ChatModels.DefaultAliases);
    }

    [Fact]
    public async Task Raven_s_effort_is_loaded_into_the_brain_and_a_change_is_stored()
    {
        _store.GetAsync<string>(SettingKeys.RavenEffort, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("medium"));

        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenEffort.ShouldBe("medium");
        _brain.Effort.ShouldBe("medium");

        _vm.RavenEffort = SettingsViewModel.ClaudeDefault;
        await FlushAsync();

        _brain.Effort.ShouldBeNull("default leaves it to Claude Code");
        await _store.Received().SetAsync(SettingKeys.RavenEffort, "", Arg.Any<CancellationToken>());

        _vm.RavenEffort = "extra high";
        await FlushAsync();

        _brain.Effort.ShouldBe("xhigh");
        _vm.RavenEffort.ShouldBe("xhigh", "the picker shows the level");
        await _store.Received().SetAsync(SettingKeys.RavenEffort, "xhigh", Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenEffort, "extra high", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Defaults_Raven_sets_by_voice_are_shown_used_and_saved()
    {
        await _vm.LoadAsync(CancellationToken.None);

        _vm.SetChatDefaults(new ChatDefaults("Opus", "max"));
        await FlushAsync();

        (_vm.RavenChatModel, _vm.RavenChatEffort).ShouldBe(("Opus", "max"));
        _chats.DefaultModelId.ShouldBe("claude-opus-5-5");
        await _store.Received().SetAsync(SettingKeys.RavenChatModel, "Opus", Arg.Any<CancellationToken>());
        await _store.Received().SetAsync(SettingKeys.RavenChatEffort, "max", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Default_picked_again_is_stored_blank()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _vm.RavenChatEffort = "high";

        _vm.RavenChatEffort = SettingsViewModel.ClaudeDefault;
        await FlushAsync();

        _chats.Defaults.Effort.ShouldBeNull();
        await _store.Received().SetAsync(SettingKeys.RavenChatEffort, "", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_edited_name_table_applies_at_once_and_is_saved_as_typed()
    {
        await _vm.LoadAsync(CancellationToken.None);

        _vm.RavenModelAliases = "Fable = claude-fable-6-0\nNova = claude-nova-1";
        await FlushAsync();

        _chats.Aliases.Select(a => a.Name).ShouldBe(["Fable", "Nova"]);
        _vm.ChatModelChoices.ShouldBe([SettingsViewModel.ClaudeDefault, "Fable", "Nova"]);
        await _store.Received().SetAsync(SettingKeys.RavenModelAliases, "Fable = claude-fable-6-0\nNova = claude-nova-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Whoever_has_Qwen3_TTS_installed_keeps_it_and_sees_no_voice_setup()
    {
        _qwen.IsInstalled = true;

        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenVoiceEngine, _speech.Engine, _vm.NeedsVoiceSetup).ShouldBe(("Qwen", SpeechEngine.Qwen, false));
        await FlushAsync();
        await _store.DidNotReceive().SetAsync(SettingKeys.RavenVoiceEngine, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task On_a_fresh_install_no_engine_is_picked_until_the_voice_setup()
    {
        await _vm.LoadAsync(CancellationToken.None);

        (_vm.RavenVoiceEngine, _speech.Engine, _vm.IsKokoro, _vm.IsQwen, _vm.NeedsVoiceSetup).ShouldBe((SettingsViewModel.NoEngine, (SpeechEngine?)null, false, false, true));

        _vm.RavenVoiceSetupShown = true;
        _vm.NeedsVoiceSetup.ShouldBeFalse("it opens by itself once");
    }

    [Fact]
    public async Task The_voice_list_follows_the_engine_and_each_engine_keeps_its_own_voice()
    {
        _store.GetAsync<string>(SettingKeys.RavenVoiceEngine, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("Kokoro"));
        _store.GetAsync<string>(SettingKeys.RavenVoice, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("aiden"));
        await _vm.LoadAsync(CancellationToken.None);
        (_vm.IsKokoro, _vm.IsQwen, _vm.RavenKokoroVoice).ShouldBe((true, false, "af_heart"));

        _vm.RavenKokoroVoice = "bf_emma";
        _vm.RavenVoiceEngine = "Qwen";

        (_vm.IsKokoro, _vm.IsQwen, _vm.RavenQwenVoice).ShouldBe((false, true, "aiden"));
        (_speech.Engine, _speech.KokoroVoice, _speech.QwenVoice).ShouldBe((SpeechEngine.Qwen, "bf_emma", "aiden"));
        await FlushAsync();
        await _store.Received().SetAsync(SettingKeys.RavenKokoroVoice, "bf_emma", Arg.Any<CancellationToken>());
        await _store.Received().SetAsync(SettingKeys.RavenVoiceEngine, "Qwen", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_voice_setup_s_pick_is_shown_and_stored()
    {
        await _vm.LoadAsync(CancellationToken.None);

        _vm.PickVoice(SpeechEngine.Kokoro, "am_michael");

        (_vm.RavenVoiceEngine, _vm.RavenKokoroVoice, _speech.Engine, _speech.KokoroVoice).ShouldBe(("Kokoro", "am_michael", SpeechEngine.Kokoro, "am_michael"));
        await FlushAsync();
        await _store.Received().SetAsync(SettingKeys.RavenKokoroVoice, "am_michael", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_speech_to_text_model_is_loaded_into_the_store_and_saved()
    {
        _store.GetAsync<WhisperModel?>(SettingKeys.RavenWhisperModel, Arg.Any<CancellationToken>()).Returns(Task.FromResult<WhisperModel?>(WhisperModel.SmallEnglish));
        await _vm.LoadAsync(CancellationToken.None);
        _whisper.Model.ShouldBe(WhisperModel.SmallEnglish);

        _vm.RavenWhisperModel = WhisperModel.TinyEnglish;
        await FlushAsync();

        _whisper.Model.ShouldBe(WhisperModel.TinyEnglish);
        await _store.Received().SetAsync(SettingKeys.RavenWhisperModel, WhisperModel.TinyEnglish, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Each_speech_to_text_model_shows_its_own_state_and_downloads_from_its_row()
    {
        _whisper.IsPresentOf(WhisperModel.LargeV3Turbo).Returns(true);
        _whisper.Downloads.Returns([]);
        await _vm.LoadAsync(CancellationToken.None);
        _dictation.StatusChanged += Raise.Event<EventHandler<WhisperStatus>>(_dictation, new WhisperStatus(WhisperState.Ready, WhisperModel.LargeV3Turbo));
        var tiny = _vm.WhisperRows.Single(r => r.Model == WhisperModel.TinyEnglish);
        var turbo = _vm.WhisperRows.Single(r => r.Model == WhisperModel.LargeV3Turbo);

        _vm.WhisperRows.Select(r => r.Name).ShouldBe(["Tiny", "Base", "Small", "Large v3 Turbo"]);
        (turbo.Lamp.Dot, turbo.Lamp.Text, turbo.CanDownload).ShouldBe((ModelDot.Green, "ready", false), "the model in use shows the dictation's state");
        (tiny.Lamp.Dot, tiny.CanDownload).ShouldBe((ModelDot.Red, true));

        await tiny.DownloadCommand.ExecuteAsync(null);
        await _whisper.Received().DownloadAsync(WhisperModel.TinyEnglish, null, Arg.Any<CancellationToken>());
        _vm.RavenWhisperModel.ShouldBe(WhisperModel.LargeV3Turbo, "a download picks nothing");

        _whisper.Downloads.Returns([new ModelDownload(WhisperModel.TinyEnglish, new ByteProgress(39_000_000, 78_000_000))]);
        _whisper.DownloadChanged += Raise.Event();
        (tiny.Lamp.Dot, tiny.CanDownload, tiny.Progress).ShouldBe((ModelDot.Yellow, false, 0.5));

        _whisper.Downloads.Returns([]);
        _whisper.IsPresentOf(WhisperModel.TinyEnglish).Returns(true);
        _whisper.DownloadChanged += Raise.Event();
        (tiny.Lamp.Text, tiny.CanDownload, tiny.Progress).ShouldBe(("on this PC", false, (double?)null));
    }

    [Fact]
    public async Task A_failed_download_says_so()
    {
        _whisper.Downloads.Returns([]);
        _whisper.DownloadAsync(WhisperModel.BaseEnglish, null, Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("no network")));
        await _vm.LoadAsync(CancellationToken.None);

        await _vm.WhisperRows.Single(r => r.Model == WhisperModel.BaseEnglish).DownloadCommand.ExecuteAsync(null);

        _vm.LastMessage.ShouldBe("Whisper Base could not be downloaded: no network");
    }

    [Fact]
    public async Task The_search_lists_the_pages_with_a_setting_of_that_name()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _vm.SelectedPage.Page.ShouldBe(SettingsPage.Voice);

        _vm.Search = "whisper";
        _vm.Pages.Select(p => p.Page).ShouldBe([SettingsPage.Listening]);
        _vm.Page.ShouldBe(SettingsPage.Listening, "the page shown is one found");

        _vm.Search = "marimba";
        _vm.Pages.Select(p => p.Page).ShouldBe([SettingsPage.Sounds]);

        _vm.Search = "pause";
        _vm.Pages.Select(p => p.Page).ShouldBe([SettingsPage.Voice]);

        _vm.Search = "model";
        _vm.Pages.Select(p => p.Page).ShouldBe([SettingsPage.Brain]);

        _vm.Search = "nothing like it";
        (_vm.Pages.Count, _vm.Page, _vm.ListedPage).ShouldBe((0, SettingsPage.Brain, (SettingsPageItem?)null), "the page shown stays");

        _vm.OpenPage(SettingsPage.Privacy);
        (_vm.Search, _vm.Pages.Count, _vm.Page).ShouldBe(("", SettingsPageItem.All.Count, SettingsPage.Privacy));
        _vm.ListedPage!.Page.ShouldBe(SettingsPage.Privacy);
    }

    [Fact]
    public async Task The_model_names_table_edits_the_stored_names()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _vm.Aliases.Select(a => a.Name).ShouldBe(["Fable", "Opus", "Sonnet", "Haiku"]);

        _vm.Aliases.Single(a => a.Name == "Haiku").RemoveCommand.Execute(null);
        _vm.AddAliasCommand.Execute(null);
        _vm.Aliases.Count.ShouldBe(4, "the new row stays while it is blank");
        _chats.Aliases.Select(a => a.Name).ShouldBe(["Fable", "Opus", "Sonnet"], "a blank row is not stored");

        _vm.Aliases[^1].Name = "Mythos";
        _vm.Aliases[^1].Id = "claude-mythos-1";
        await FlushAsync();

        _chats.Aliases.ShouldContain(new ModelAlias("Mythos", "claude-mythos-1"));
        _vm.ChatModelChoices.ShouldContain("Mythos");
        await _store.Received().SetAsync(SettingKeys.RavenModelAliases,
            ChatModels.FormatAliases([new("Fable", "claude-fable-5-1"), new("Opus", "claude-opus-5-5"), new("Sonnet", "claude-sonnet-5-5"), new("Mythos", "claude-mythos-1")]),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_row_not_used_says_why_and_a_table_with_none_says_the_default_names_apply()
    {
        await _vm.LoadAsync(CancellationToken.None);
        _vm.AliasesFallBack.ShouldBeFalse();

        _vm.Aliases.Single(a => a.Name == "Sonnet").Name = "opus";

        _vm.Aliases.Single(a => a.Name == "opus").Problem.ShouldBe("Not used: opus is in the table already, and the first one counts.");
        _chats.Aliases.Select(a => a.Name).ShouldBe(["Fable", "Opus", "Haiku"]);

        foreach (var row in _vm.Aliases.ToList())
        {
            row.RemoveCommand.Execute(null);
        }

        (_vm.Aliases.Count, _vm.AliasesFallBack).ShouldBe((0, true), "the default names apply, and the table says so");
        _chats.Aliases.ShouldBe(ChatModels.DefaultAliases);
        SettingsViewModel.AliasesFallBackText.ShouldBe("No name in the table counts, so the default names apply: Fable, Opus, Sonnet, Haiku.");
    }

    [Fact]
    public async Task The_hooks_card_offers_install_or_reinstall_and_remove()
    {
        await _vm.LoadAsync(CancellationToken.None);
        (_vm.HookHeading, _vm.HooksInPlace).ShouldBe(("Hooks not installed", false));

        await _vm.InstallHooksCommand.ExecuteAsync(null);

        (_vm.HookHeading, _vm.HooksInPlace).ShouldBe(("Hooks installed", true));
    }

    /// <summary>#516: projects open in VS Code until the user says otherwise; a stored place nobody knows is VS Code too.</summary>
    [Theory]
    [InlineData(null, ProjectPlace.VsCode)]
    [InlineData("CodeSwitchX", ProjectPlace.CodeSwitchX)]
    [InlineData("Emacs", ProjectPlace.VsCode)]
    [InlineData("7", ProjectPlace.VsCode)]
    public async Task Projects_open_in_VS_Code_until_told_otherwise_and_the_choice_is_saved(string? stored, ProjectPlace place)
    {
        _store.GetAsync<string?>(SettingKeys.YardOpenProjectsIn, Arg.Any<CancellationToken>()).Returns(Task.FromResult(stored));

        await _vm.LoadAsync(CancellationToken.None);
        _vm.YardOpenProjectsIn.ShouldBe(place);
        _vm.YardOpenProjectsIn = place == ProjectPlace.VsCode ? ProjectPlace.CodeSwitchX : ProjectPlace.VsCode;
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.YardOpenProjectsIn, _vm.YardOpenProjectsIn.ToString(), Arg.Any<CancellationToken>());
    }

    /// <summary>#520: the projects with a place of their own are saved by name, all of them with each change.</summary>
    [Fact]
    public async Task The_projects_with_a_place_of_their_own_are_saved()
    {
        var (shop, docs) = (Guid.NewGuid(), Guid.NewGuid());
        await _vm.LoadAsync(CancellationToken.None);

        _vm.SetPlaceOf(shop, ProjectPlace.CodeSwitchX);
        _vm.SetPlaceOf(docs, ProjectPlace.VsCode);
        await FlushAsync();

        await _store.Received().SetAsync(SettingKeys.YardProjectPlaces, Arg.Is<Dictionary<Guid, string>>(p => p.Count == 2 && p[shop] == "CodeSwitchX" && p[docs] == "VsCode"),
            Arg.Any<CancellationToken>());
        (_vm.PlaceOf(shop), _vm.PlaceOf(docs), _vm.PlaceOf(Guid.NewGuid())).ShouldBe((ProjectPlace.CodeSwitchX, ProjectPlace.VsCode, ProjectPlace.VsCode));
    }
}
