using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Project;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The card a chat's prompt is answered on (#530).</summary>
public sealed class ChatPromptViewModelTests
{
    private const string Colour = """{"tool_name":"AskUserQuestion","input":{"questions":[{"question":"Which colour?","options":[{"label":"Red"},{"label":"Blue"}],"multiSelect":MULTI}]}}""";

    private readonly FakeHostedChats _hosted = new();
    private readonly HostedPrompts _prompts;
    private int _asked;

    public ChatPromptViewModelTests()
    {
        _hosted.Put(new HostedChat("a", Guid.NewGuid(), @"C:\lamp", default, FakeHostedChats.Status("a")));
        _prompts = new HostedPrompts(_hosted, new EventBus(NullLogger<EventBus>.Instance), new FakeTimeProvider());
    }

    private ChatPromptViewModel Ask(string request)
    {
        _hosted.Ask("a", new HostedPrompt($"ask-{++_asked}", "", request, default));
        return new ChatPromptViewModel(_prompts.Open("a").ShouldHaveSingleItem(), _prompts, new ImmediateDispatcher());
    }

    private ChatPromptViewModel Question(bool several = false) => Ask(Colour.Replace("MULTI", several ? "true" : "false", StringComparison.Ordinal));

    private ChatPromptViewModel Permission(string tool = "Bash", string input = """{"command":"lamp --on"}""") => Ask($$$"""{"tool_name":"{{{tool}}}","input":{{{input}}}}""");

    private string Answer => _hosted.Asked.ShouldHaveSingleItem();

    [Fact]
    public void One_question_with_one_answer_is_answered_by_the_click()
    {
        var prompt = Question();

        prompt.ChooseCommand.Execute(prompt.Card.Questions[0].Options[1]);

        Answer.ShouldEndWith("""{"Which colour?":"Blue"}}}""");
        prompt.Card.IsOpen.ShouldBeFalse("a second click would answer twice");
    }

    [Fact]
    public void A_question_is_answered_with_several_options()
    {
        var prompt = Question(several: true);
        var question = prompt.Card.Questions[0];
        prompt.SendCommand.CanExecute(null).ShouldBeFalse();

        prompt.ChooseCommand.Execute(question.Options[1]);
        prompt.ChooseCommand.Execute(question.Options[0]);
        _hosted.Asked.ShouldBeEmpty();
        prompt.SendCommand.Execute(null);

        Answer.ShouldEndWith("""{"Which colour?":"Red, Blue"}}}""");
    }

    [Fact]
    public void A_question_is_answered_in_own_words()
    {
        var prompt = Question();
        prompt.Card.Questions[0].OwnWords = "  ";
        prompt.SendCommand.CanExecute(null).ShouldBeFalse();

        prompt.Card.Questions[0].OwnWords = " Green, like the door ";
        prompt.SendCommand.CanExecute(null).ShouldBeTrue();
        prompt.SendCommand.Execute(null);

        Answer.ShouldEndWith("""{"Which colour?":"Green, like the door"}}}""");
    }

    [Fact]
    public void What_was_done_last_is_the_answer()
    {
        var question = Question(several: true).Card.Questions[0];
        question.Choose(question.Options[0]);

        question.OwnWords = "Green";
        question.Options[0].IsChosen.ShouldBeFalse("what is lit is what is sent");
        question.Answer.ShouldBe("Green");

        question.Choose(question.Options[1]);
        question.OwnWords.ShouldBeEmpty();
        question.Answer.ShouldBe("Blue");
    }

    [Fact]
    public void A_permission_is_allowed_or_denied_with_a_reason()
    {
        Permission().AllowCommand.Execute(null);
        Answer.ShouldContain("\"behavior\":\"allow\"");
        _hosted.Asked.Clear();

        var prompt = Permission();
        prompt.Reason = "too bright";
        prompt.DenyCommand.Execute(null);
        Answer.ShouldContain("The user denied this: too bright");
    }

    [Fact]
    public void Allowed_for_good_the_rule_goes_along()
    {
        var prompt = Ask("""
            {"tool_name":"Bash","input":{"command":"lamp"},"permission_suggestions":[{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"lamp"}],"behavior":"allow","destination":"localSettings"}]}
            """);

        prompt.AlwaysAllowCommand.Execute(prompt.Card.Suggestions.ShouldHaveSingleItem());

        Answer.ShouldContain("updatedPermissions");
    }

    [Fact]
    public void A_plan_is_read_as_Markdown_and_no_other_input_is()
    {
        var plan = Permission("ExitPlanMode", """{"plan":"# Lamp"}""");
        (plan.Plan, plan.Card.WantsLine).ShouldBe(("# Lamp", "Wants to go on with this plan"));

        Permission().Plan.ShouldBeNull();
        Permission("ExitPlanMode", """{"other":"x"}""").Plan.ShouldBeNull("it is no plan");
    }

    [Fact]
    public void An_answer_that_did_not_get_there_leaves_the_card_open_and_says_why()
    {
        var prompt = Question();
        _hosted.On = _ => throw new YardActionException("The chat host did not answer.");

        prompt.ChooseCommand.Execute(prompt.Card.Questions[0].Options[0]);

        prompt.Problem.ShouldBe("The chat host did not answer.");
        prompt.Card.IsOpen.ShouldBeTrue();

        _hosted.On = null;
        prompt.ChooseCommand.Execute(prompt.Card.Questions[0].Options[0]);
        prompt.Problem.ShouldBeNull();
        prompt.Card.IsOpen.ShouldBeFalse();
    }
}
