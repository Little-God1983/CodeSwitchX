using CodeSwitchX.Chats;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Project;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The answer as it is written, before the transcript has it (#530): it is never there twice.</summary>
public sealed class ChatLiveTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("csx-live-").FullName;
    private readonly FakeTimeProvider _time = new();
    private readonly OneAtATimeDispatcher _ui = new();
    private readonly string _path;
    private readonly ChatViewModel _chat;

    public ChatLiveTests()
    {
        _path = Path.Combine(_folder, "s1.jsonl");
        _chat = new ChatViewModel("s1", new ConversationFile(_path), _ => false, _ui, _time, NullLogger<ChatViewModel>.Instance);
    }

    public void Dispose()
    {
        _chat.Dispose();
        _ui.Failure?.Throw();
        Directory.Delete(_folder, recursive: true);
    }

    private string[] Texts => [.. _chat.Items.Select(i => i.Text)];

    private void Write(params string[] lines) => File.AppendAllLines(_path, lines);

    private Task LoadAsync(params string[] lines)
    {
        Write(lines);
        return _chat.LoadAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_answer_grows_and_is_never_there_twice()
    {
        await LoadAsync(Lines.Prompt("Fix it"));

        _chat.ShowLive("It", lastAnswerId: null);
        _chat.ShowLive("It is", lastAnswerId: null);
        Texts.ShouldBe(["Fix it", "It is"]);
        var live = _chat.Items[1];

        Write(Lines.Answer("It is on.", "a-1"));
        _chat.ShowLive("", lastAnswerId: "a-1");
        await _chat.LookNowAsync();

        Texts.ShouldBe(["Fix it", "It is on."]);
        _chat.Items[1].ShouldBeSameAs(live, "it stays the one on screen: nothing flickers");
        live.Id.ShouldBe("a-1#0");
    }

    [Fact]
    public async Task The_transcript_may_be_first()
    {
        await LoadAsync(Lines.Prompt("Fix it"));
        _chat.ShowLive("It is", lastAnswerId: null);

        Write(Lines.Answer("It is on.", "a-1"));
        await _chat.LookNowAsync();
        Texts.ShouldBe(["Fix it", "It is on."]);

        _chat.ShowLive("It is on", lastAnswerId: null); // what was still on its way
        Texts.ShouldBe(["Fix it", "It is on."]);
        _chat.ShowLive("", lastAnswerId: "a-1");
        Texts.ShouldBe(["Fix it", "It is on."]);
    }

    [Fact]
    public async Task The_next_answer_may_begin_as_the_last_one_did()
    {
        await LoadAsync(Lines.Prompt("Fix it"), Lines.Answer("Now the lamp.", "a-1"));

        _chat.ShowLive("Now", lastAnswerId: "a-1");

        Texts.ShouldBe(["Fix it", "Now the lamp.", "Now"]);
    }

    [Fact]
    public async Task What_the_transcript_has_meanwhile_stands_before_it()
    {
        await LoadAsync(Lines.Prompt("Fix it"));
        _chat.ShowLive("It is", lastAnswerId: "a-0");

        Write(Lines.Bash("t1", "dotnet build"));
        await _chat.LookNowAsync();

        _chat.Items.Select(i => i.Item.GetType().Name).ShouldBe([nameof(PromptItem), nameof(StepItem), nameof(AnswerItem)]);
    }

    [Fact]
    public async Task A_written_answer_nobody_finds_goes_after_two_seconds()
    {
        // Stopped in the middle: what was written of it stands in no transcript, or under another id.
        await LoadAsync(Lines.Prompt("Fix it"));
        _chat.ShowLive("It is", lastAnswerId: null);

        _chat.ShowLive("", lastAnswerId: null);
        Texts.ShouldBe(["Fix it", "It is"]);
        _time.Advance(ChatViewModel.LiveStays);

        await Patience.Shared.UntilAsync(() => _chat.Items.Count == 1);
    }

    [Fact]
    public async Task An_answer_begun_meanwhile_is_not_taken_away_with_the_one_before()
    {
        await LoadAsync(Lines.Prompt("Fix it"));
        _chat.ShowLive("It is", lastAnswerId: null);
        _chat.ShowLive("", lastAnswerId: "a-1");
        _chat.ShowLive("Next", lastAnswerId: "a-1");
        _time.Advance(ChatViewModel.LiveStays);
        await _chat.LookNowAsync();

        Texts.ShouldBe(["Fix it", "Next"]);
        Write(Lines.Answer("It is on.", "a-1"));
        await _chat.LookNowAsync();
        Texts.ShouldBe(["Fix it", "It is on.", "Next"]);
    }

    [Fact]
    public async Task A_conversation_written_anew_keeps_it()
    {
        await LoadAsync(Lines.Prompt("Fix it"), Lines.Prompt("Fix that too, please", "u2"));
        _chat.ShowLive("It is", lastAnswerId: null);

        File.WriteAllLines(_path, [Lines.Prompt("Anew", "u9")]);
        await _chat.LookNowAsync();

        Texts.ShouldBe(["Anew", "It is"]);
    }
}
