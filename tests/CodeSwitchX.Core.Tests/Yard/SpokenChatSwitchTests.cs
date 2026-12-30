using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Tests.Yard;

public class SpokenChatSwitchTests
{
    [Theory]
    [InlineData("chat three", 3)]
    [InlineData("Chat 3.", 3)]
    [InlineData("chat number three", 3)]
    [InlineData("go to chat three", 3)]
    [InlineData("switch to chat 3", 3)]
    [InlineData("Chat drei", 3)]
    [InlineData("zu Chat drei", 3)]
    [InlineData("Wechsel zu Chat Nummer elf", 11)]
    [InlineData("chat zero", 0)]
    [InlineData("Chat null", 0)]
    [InlineData("chat twenty", 20)]
    [InlineData("Raven, chat seven!", 7)]
    [InlineData("project three", 3)]
    [InlineData("Projekt Nummer elf", 11)]
    [InlineData("open project 12", 12)]
    [InlineData("open chat three", 3)]
    [InlineData("Öffne das Projekt drei", 3)]
    public void A_project_named_by_its_number_is_that_one(string said, int number)
    {
        SpokenChatSwitch.TryRead(said, out var named).ShouldBeTrue();
        named.ShouldBe(number);
    }

    /// <summary>Only the whole of what was said is one: a sentence that mentions a project goes to the brain.</summary>
    [Theory]
    [InlineData("three")]
    [InlineData("chat")]
    [InlineData("what is chat three doing")]
    [InlineData("chat three is done")]
    [InlineData("start a chat in CodeSwitchX")]
    [InlineData("three chats")]
    [InlineData("activity")]
    [InlineData("project")]
    [InlineData("what is new in project three")]
    [InlineData("chat three four")]
    [InlineData("go to the audio one")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_else_names_no_number(string? said)
    {
        SpokenChatSwitch.TryRead(said, out _).ShouldBeFalse();
    }
}
