using CodeSwitchX.Hosting.Win32;

namespace CodeSwitchX.Hosting.Tests;

public sealed class FrontPairKeeperTests
{
    private const nint VsCode = 10;
    private const nint VsCodeDialog = 11; // Save changes?, say
    private const nint Shell = 20;
    private const nint ShellDialog = 21; // Add workspace, say
    private const nint OtherApp = 30;

    private readonly FrontPairKeeper _keeper;
    private FrontMove _move = FrontMove.Lifted;
    private bool _pair;
    private nint _front;
    private int _tucks;
    private int _stands;
    private Action? _duringTuck;

    public FrontPairKeeperTests()
    {
        _keeper = new FrontPairKeeper(
            (_, self, upper) =>
            {
                (self, upper).ShouldBe((Shell, VsCode));
                return _move;
            },
            (self, upper) =>
            {
                (self, upper).ShouldBe((Shell, VsCode));
                _tucks++;
                _duringTuck?.Invoke();
            },
            (self, upper) =>
            {
                (self, upper).ShouldBe((Shell, VsCode));
                _stands++;
                _duringTuck?.Invoke();
            },
            (upper, lower) =>
            {
                (upper, lower).ShouldBe((VsCode, Shell));
                return _pair;
            },
            () => _front,
            (hwnd, window) => hwnd == window || (hwnd == VsCodeDialog && window == VsCode),
            hwnd => hwnd is Shell or ShellDialog);
    }

    /// <summary>
    /// As Windows does while the shell moves itself under VS Code: the move comes back to the shell as a move of its own,
    /// once with the change and, asked again, without one.
    /// </summary>
    private void WindowsReportsTheTuckAsAMove()
    {
        var reported = 0;
        _duringTuck = () =>
        {
            _keeper.Moving(0, Shell, VsCode);
            if (reported++ == 0)
            {
                _keeper.Moved(Shell, VsCode);
            }
        };
    }

    [Fact]
    public void A_move_over_VS_Code_from_behind_another_window_is_followed_by_a_tuck()
    {
        _keeper.Moving(0, Shell, VsCode);
        _tucks.ShouldBe(0, "not before the move is done");

        _keeper.Moved(Shell, VsCode);

        _tucks.ShouldBe(1);
    }

    [Fact]
    public void A_move_held_back_or_not_over_VS_Code_is_followed_by_none()
    {
        _move = FrontMove.Held;
        _keeper.Moving(0, Shell, VsCode);
        _keeper.Moved(Shell, VsCode);

        _move = FrontMove.None;
        _keeper.Moving(0, Shell, VsCode);
        _keeper.Moved(Shell, VsCode);

        _tucks.ShouldBe(0);
    }

    [Fact]
    public void One_move_is_tucked_once()
    {
        _keeper.Moving(0, Shell, VsCode);
        _keeper.Moved(Shell, VsCode);

        _keeper.Moved(Shell, VsCode);

        _tucks.ShouldBe(1);
    }

    // #460: the tuck's own move came back as "after the shell's hidden IME window" and was tucked again from inside the first
    [Fact]
    public void The_shells_own_tuck_is_not_taken_for_one_more_move_over_VS_Code()
    {
        WindowsReportsTheTuckAsAMove();
        _keeper.Moving(0, Shell, VsCode);

        _keeper.Moved(Shell, VsCode);

        _tucks.ShouldBe(1);
        _duringTuck = null;
        _keeper.Moved(Shell, VsCode);
        _tucks.ShouldBe(1, "no move is left to be tucked");
    }

    [Fact]
    public void A_tuck_asked_for_is_not_taken_for_a_move_over_VS_Code_either()
    {
        WindowsReportsTheTuckAsAMove();

        _keeper.TuckUnder(Shell, VsCode);

        _tucks.ShouldBe(1);
    }

    // #460: the window in front was busy and had not gone under the shell yet when VS Code took the foreground
    [Fact]
    public void Once_VS_Code_has_the_foreground_with_a_window_still_between_them_the_shell_goes_right_under_it()
    {
        _keeper.HandedOver();
        _front = VsCode;

        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeTrue("it looks again whether that made the pair");
        _stands.ShouldBe(1);

        _pair = true;
        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse();
        _stands.ShouldBe(1);
        _tucks.ShouldBe(0, "VS Code is on top: no window of another program is asked to give way");
    }

    [Fact]
    public void With_a_dialog_of_the_shell_up_the_shell_stays_where_the_dialog_is()
    {
        // Put under VS Code, the shell would take the dialog along and hide it there.
        _keeper.HandedOver();
        _front = VsCode;

        _keeper.Settle(Shell, VsCode, ShellDialog).ShouldBeFalse();

        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse("ended, until the foreground is handed over again");
        (_stands, _tucks).ShouldBe((0, 0));
    }

    [Fact]
    public void A_move_over_VS_Code_after_a_tuck_is_tucked_as_the_first_was()
    {
        WindowsReportsTheTuckAsAMove();
        _keeper.Moving(0, Shell, VsCode);
        _keeper.Moved(Shell, VsCode);
        _duringTuck = null;

        _keeper.Moving(0, Shell, VsCode);
        _keeper.Moved(Shell, VsCode);

        _tucks.ShouldBe(2);
    }

    [Fact]
    public void A_dialog_of_VS_Code_in_front_counts_as_VS_Code()
    {
        _keeper.HandedOver();
        _front = VsCodeDialog;

        _keeper.Settle(Shell, VsCode, dialog: 0);

        _stands.ShouldBe(1);
    }

    [Fact]
    public void While_the_foreground_is_on_its_way_to_VS_Code_the_shell_waits()
    {
        _keeper.HandedOver();

        _front = Shell; // VS Code has not taken it yet
        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeTrue();
        _front = 0; // nobody has it for a moment
        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeTrue();
        _front = ShellDialog;
        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeTrue();

        (_stands, _tucks).ShouldBe((0, 0));
    }

    [Fact]
    public void The_pair_at_the_front_ends_it()
    {
        _keeper.HandedOver();
        _pair = true;
        _front = VsCode;

        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse();

        (_stands, _tucks).ShouldBe((0, 0));
    }

    [Fact]
    public void Another_app_in_front_ends_it_and_nothing_is_moved()
    {
        _keeper.HandedOver();
        _front = OtherApp; // the user went on

        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse();

        _front = VsCode;
        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse("ended, until the foreground is handed over again");
        (_stands, _tucks).ShouldBe((0, 0));
    }

    [Fact]
    public void No_VS_Code_in_the_Cab_ends_it()
    {
        _keeper.HandedOver();
        _front = VsCode;

        _keeper.Settle(Shell, upper: 0, dialog: 0).ShouldBeFalse();

        (_stands, _tucks).ShouldBe((0, 0));
    }

    [Fact]
    public void It_gives_up_after_its_steps()
    {
        _keeper.HandedOver();
        _front = Shell; // VS Code never takes the foreground
        for (var step = 1; step < FrontPairKeeper.SettleSteps; step++)
        {
            _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeTrue($"step {step}");
        }

        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse("the last step");

        _front = VsCode;
        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse();
        (_stands, _tucks).ShouldBe((0, 0));
    }

    [Fact]
    public void Nothing_is_settled_before_the_foreground_was_handed_over()
    {
        _front = VsCode;

        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse();

        (_stands, _tucks).ShouldBe((0, 0));
    }

    [Fact]
    public void Handing_over_again_starts_the_steps_anew()
    {
        _keeper.HandedOver();
        _front = OtherApp;
        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeFalse();

        _keeper.HandedOver();
        _front = VsCode;

        _keeper.Settle(Shell, VsCode, dialog: 0).ShouldBeTrue();
        _stands.ShouldBe(1);
    }

    [Fact]
    public void The_move_that_settles_is_not_taken_for_a_move_over_VS_Code()
    {
        WindowsReportsTheTuckAsAMove();
        _keeper.HandedOver();
        _front = VsCode;

        _keeper.Settle(Shell, VsCode, dialog: 0);

        (_stands, _tucks).ShouldBe((1, 0));
    }
}
