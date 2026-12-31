using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Infrastructure;

/// <summary>#540: the notification of Windows for what waits, on a played tray icon.</summary>
public class TraySignTests
{
    private readonly List<string> _done = [];
    private readonly TraySign _sign;
    private int _failures;

    public TraySignTests() => _sign = new TraySign((_, text) => Do("show " + text), () => Do("clear"), () => _done.Add("create"), NullLogger.Instance);

    private void Do(string what)
    {
        if (_failures-- > 0)
        {
            throw new InvalidOperationException("TrayIcon is not created.");
        }

        _done.Add(what);
    }

    private static ScreenSign Of(string text) => new("Raven", text, null, "lamp");

    /// <summary>To take one away the library takes the whole icon out of the tray and puts it back.</summary>
    [Fact]
    public void Only_one_that_was_shown_is_taken_away()
    {
        _sign.Show(null);
        _sign.Show(Of("one"));
        _sign.Show(Of("two"));
        _sign.Show(null);
        _sign.Show(null);

        _done.ShouldBe(["show one", "clear", "show two", "clear"]);
        _sign.Last.ShouldBeNull();
    }

    [Fact]
    public void One_that_failed_harms_nobody_and_the_icon_is_put_back()
    {
        _sign.Show(Of("one"));
        _failures = 1;
        _sign.Show(Of("two"));
        _done.ShouldBe(["show one", "create", "show two"]);
        _sign.Last!.Text.ShouldBe("two");

        _failures = 5;
        _sign.Show(Of("three"));
        _failures = 0;
        _sign.Show(Of("four"));
        _done[^1].ShouldBe("show four");
    }

    [Fact]
    public void A_long_text_ends_after_a_word()
    {
        _sign.Show(Of(string.Join(" ", Enumerable.Repeat("lighthouse", 40))));

        var shown = _done.ShouldHaveSingleItem()["show ".Length..];
        shown.Length.ShouldBeInRange(230, TraySign.Longest);
        shown.ShouldEndWith("lighthouse …");
    }
}
