using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Core.Tests.Sessions;

public class SpokenNoTests
{
    [Theory]
    [InlineData("No.")]
    [InlineData("no")]
    [InlineData("Nope")]
    [InlineData("No, don't.")]
    [InlineData("No, thanks.")]
    [InlineData("No thank you, Raven")]
    [InlineData("Don’t send it.")]
    [InlineData("No, do not send that")]
    [InlineData("Cancel that.")]
    [InlineData("Never mind.")]
    [InlineData("Forget it")]
    [InlineData("Nein.")]
    [InlineData("Nein danke")]
    [InlineData("Nein, nicht schicken.")]
    public void A_plain_no_is_one(string said) => SpokenNo.IsNo(said).ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("thanks")]
    [InlineData("No, the other one.")]
    [InlineData("No, send it.")]
    [InlineData("No problem, send it.")]
    [InlineData("No, tell it to wait.")]
    [InlineData("No?")]
    [InlineData("Not now.")]
    [InlineData("Don't send it yet, add the tests first.")]
    [InlineData("Forget it, and stop the docs pass.")]
    [InlineData("Yes")]
    public void Whatever_says_more_than_no_is_none(string said) => SpokenNo.IsNo(said).ShouldBeFalse();
}
