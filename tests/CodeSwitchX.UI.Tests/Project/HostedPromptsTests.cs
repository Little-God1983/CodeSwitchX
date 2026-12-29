using System.Text.Json;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Project;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>What the chats that run in CodeSwitchX ask, and how the answers go back to Claude Code (#530).</summary>
public sealed class HostedPromptsTests
{
    private const string Colour = """
        {"subtype":"can_use_tool","tool_name":"AskUserQuestion","tool_use_id":"toolu_1",
         "input":{"questions":[{"question":"Which colour?","header":"Colour","options":[{"label":"Red"},{"label":"Blue"}],"multiSelect":false}],"metadata":{"source":"x"}}}
        """;

    private const string Lamp = """
        {"subtype":"can_use_tool","tool_name":"Bash","tool_use_id":"toolu_2","input":{"command":"lamp --on", "description":"Switch it on"},
         "permission_suggestions":[{"type":"addRules", "rules":[{"toolName":"Bash","ruleContent":"lamp --on"}],"behavior":"allow","destination":"localSettings"}]}
        """;

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly FakeHostedChats _hosted = new();
    private readonly List<HookEvent> _told = [];
    private readonly List<string> _changed = [];
    private readonly HostedPrompts _prompts;

    public HostedPromptsTests()
    {
        _hosted.Put(new HostedChat("a", Guid.NewGuid(), @"C:\lamp", _time.GetUtcNow(), FakeHostedChats.Status("a", HostedState.Working)));
        _bus.Subscribe<HookEventReceived>(m => _told.Add(m.Event));
        _prompts = NewPrompts();
    }

    private HostedPrompts NewPrompts()
    {
        var prompts = new HostedPrompts(_hosted, _bus, _time);
        prompts.Changed += _changed.Add;
        return prompts;
    }

    private HostedPrompt Prompt(string request, string id = "ask-1") => new(id, "", request, _time.GetUtcNow());

    private ChatAsk Asked(string request)
    {
        _hosted.Ask("a", Prompt(request));
        return _prompts.Open("a").ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_question_is_answered_with_the_option_chosen()
    {
        await _prompts.AnswerAsync(Asked(Colour), ["Blue"]);

        _hosted.Asked.ShouldHaveSingleItem().ShouldBe("""answer a ask-1: {"behavior":"allow","updatedInput":{"questions":"""
            + """[{"question":"Which colour?","header":"Colour","options":[{"label":"Red"},{"label":"Blue"}],"multiSelect":false}],"metadata":{"source":"x"},"""
            + "\"answers\":{\"Which colour?\":\"Blue\"}}}");
    }

    [Fact]
    public async Task Each_question_gets_its_own_answer_and_an_older_one_is_replaced()
    {
        await _prompts.AnswerAsync(Asked("""{"tool_name":"AskUserQuestion","input":{"answers":{"One?":"old"},"questions":[{"question":"One?"},{"question":"Two?"}]}}"""), ["1", "Größer \"2\""]);

        using var answer = JsonDocument.Parse(_hosted.Asked.ShouldHaveSingleItem()["answer a ask-1: ".Length..]);
        answer.RootElement.GetProperty("updatedInput").GetProperty("answers").EnumerateObject().Select(a => (a.Name, a.Value.GetString()))
            .ShouldBe([("One?", "1"), ("Two?", "Größer \"2\"")]);
    }

    [Fact]
    public async Task Allowed_the_input_goes_back_unchanged()
    {
        await _prompts.PermitAsync(Asked(Lamp), allow: true, message: null, always: null);

        _hosted.Asked.ShouldHaveSingleItem().ShouldBe("""answer a ask-1: {"behavior":"allow","updatedInput":{"command":"lamp --on", "description":"Switch it on"}}""");
    }

    [Theory]
    [InlineData("use the switch", "The user denied this: use the switch")]
    [InlineData("  ", "The user denied this.")]
    [InlineData(null, "The user denied this.")]
    public async Task Denied_the_reason_goes_along(string? reason, string told)
    {
        await _prompts.PermitAsync(Asked(Lamp), allow: false, reason, always: null);

        _hosted.Asked.ShouldHaveSingleItem().ShouldBe($$"""answer a ask-1: {"behavior":"deny","message":"{{told}}"}""");
    }

    [Fact]
    public async Task Always_hands_back_the_suggestion_as_it_came()
    {
        var ask = Asked(Lamp);

        await _prompts.PermitAsync(ask, allow: true, message: null, ask.Suggestions.ShouldNotBeNull().ShouldHaveSingleItem());

        _hosted.Asked.ShouldHaveSingleItem().ShouldEndWith(""","updatedPermissions":[{"type":"addRules", "rules":[{"toolName":"Bash","ruleContent":"lamp --on"}],"behavior":"allow","destination":"localSettings"}]}""");
    }

    [Theory]
    [InlineData("ExitPlanMode", """{"plan":"1. Buy it"}""")]
    [InlineData("mcp__lamp__switch", """{"on":true}""")]
    [InlineData("AskUserQuestion", """{"questions":"none"}""")]
    public async Task A_plan_and_an_unknown_tool_can_be_answered(string tool, string input)
    {
        await _prompts.PermitAsync(Asked($$"""{"tool_name":"{{tool}}","input":{{input}}}"""), allow: true, message: null, always: null);

        _hosted.Asked.ShouldHaveSingleItem().ShouldBe($$"""answer a ask-1: {"behavior":"allow","updatedInput":{{input}}}""");
    }

    [Fact]
    public void Prompts_stand_in_the_order_they_came()
    {
        _hosted.Ask("a", Prompt(Lamp, "ask-2"), Prompt(Colour, "ask-1"));

        _prompts.Open("a").Select(a => a.Id).ShouldBe(["ask-2", "ask-1"]);
        _prompts.Open("b").ShouldBeEmpty();
        _changed.ShouldBe(["a"]);

        _hosted.Ask("a", Prompt(Lamp, "ask-2"), Prompt(Colour, "ask-1"));
        _changed.ShouldBe(["a"], "nothing came or went");
    }

    [Fact]
    public void The_chat_waits_as_a_prompt_opens()
    {
        Asked(Colour);
        _hosted.Ask("a", Prompt(Colour));

        var told = _told.ShouldHaveSingleItem();
        (told.SessionId, told.EventName, told.Signal, told.ToolUseId, told.Message).ShouldBe(("a", "PermissionRequest", SessionSignal.Notification, "toolu_1", "Which colour?"));

        _hosted.Ask("a", Prompt(Lamp, "ask-2"));
        _told.Last(t => t.Signal == SessionSignal.Notification).ToolUseId.ShouldBe("toolu_2");
    }

    [Fact]
    public void A_prompt_taken_back_takes_its_card_along()
    {
        Asked(Colour);

        _hosted.Ask("a");

        _prompts.Open("a").ShouldBeEmpty();
        _changed.ShouldBe(["a", "a"]);
        (_told[^1].EventName, _told[^1].Signal).ShouldBe(("PostToolUse", SessionSignal.ToolUse));
    }

    [Fact]
    public async Task An_answered_prompt_lets_the_chat_work_on_with_its_step_still_open()
    {
        var ask = Asked(Lamp);

        await _prompts.PermitAsync(ask, allow: true, message: null, always: null);
        _hosted.Ask("a");

        _told[^1].Signal.ShouldBe(SessionSignal.ToolUse, "a long command would show the chat waiting for the user until it is done");
        _told[^1].EventName.ShouldNotBe("PostToolUse", "the step runs only now");
    }

    [Fact]
    public void The_end_of_the_chat_says_itself_where_it_stands()
    {
        Asked(Colour);
        _hosted.Put(_hosted.Get("a")! with { Status = null });

        _prompts.Open("a").ShouldBeEmpty();
        _told.ShouldHaveSingleItem("a step of its own would show the chat at work for good");
    }

    [Fact]
    public async Task A_late_answer_does_nothing()
    {
        var ask = Asked(Colour);
        _hosted.Ask("a");

        await _prompts.AnswerAsync(ask, ["Red"]);
        await _prompts.PermitAsync(ask, allow: false, message: null, always: null);
        _hosted.Take("a");
        await _prompts.AnswerAsync(ask, ["Red"]);

        _hosted.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_answer_that_did_not_get_there_can_be_given_again()
    {
        var ask = Asked(Lamp);
        _hosted.On = _ => throw new YardActionException("The chat host did not answer.");
        await Should.ThrowAsync<YardActionException>(() => _prompts.PermitAsync(ask, allow: true, message: null, always: null));

        _hosted.On = null;
        await _prompts.PermitAsync(ask, allow: true, message: null, always: null);

        _hosted.Asked.Count.ShouldBe(2);
    }

    [Fact]
    public void After_a_restart_of_the_app_the_prompt_is_there()
    {
        _hosted.Ask("a", Prompt(Colour));

        NewPrompts().Open("a").ShouldHaveSingleItem().Questions.ShouldHaveSingleItem().Text.ShouldBe("Which colour?");
    }

    [Fact]
    public async Task A_prompt_from_before_a_restart_goes_once_it_is_answered()
    {
        _hosted.Ask("a", Prompt(Lamp));
        _told.Clear();
        var prompts = NewPrompts();
        _changed.Clear();

        await prompts.PermitAsync(prompts.Open("a").ShouldHaveSingleItem(), allow: true, message: null, always: null);
        _told.Clear();
        _hosted.Show(FakeHostedChats.Status("a", HostedState.Working));

        _changed.ShouldBe(["a", "a"], "once from each of the two this test has");
        _told.ShouldContain(e => e.EventName == "PostToolUse", "the Yard is told that the chat works on");
    }
}
