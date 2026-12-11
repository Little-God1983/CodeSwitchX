namespace CodeSwitchX.Hosting.Win32;

/// <summary>
/// Keeps the shell and the VS Code window its Cab shows together at the front, the shell right under VS Code
/// (<see cref="ZOrder"/>): what the shell does with each move of its own (<see cref="Moving"/>, <see cref="Moved"/>), and
/// once it has come forward (<see cref="CameForward"/>, <see cref="Settle"/>). UI thread only.
/// </summary>
public sealed class FrontPairKeeper
{
    /// <summary>How often <see cref="Settle"/> looks before it gives up: two seconds at the shell's 30 ms.</summary>
    public const int SettleSteps = 66;

    /// <summary>How many looks the window in front gets to give way before the shell leads VS Code up itself.</summary>
    public const int LeadAfter = 5;

    /// <summary>How many looks VS Code, asked up, is waited for: ten seconds.</summary>
    public const int AwaitSteps = 333;

    private readonly Func<nint, nint, nint, FrontMove> _keepUnder;
    private readonly Action<nint, nint> _tuckUnder;
    private readonly Action<nint, nint> _standUnder;
    private readonly Action<nint, nint> _leadUp;
    private readonly Func<nint, nint, bool> _isFrontPair;
    private readonly Func<nint, nint, bool> _isRightUnder;
    private readonly Func<nint> _foreground;
    private readonly Func<nint, nint, bool> _isOf;
    private readonly Func<nint, bool> _isOurs;
    private bool _tuckWhenMoved;
    private bool _movingItself;
    private int _stepsLeft;
    private bool _keepsForeground;
    private int _looksInFront;

    /// <summary>The VS Code window asked to come right under the shell (<see cref="ZOrder.LeadUp"/>) that has not come yet; 0 for none.</summary>
    private nint _awaited;
    private int _awaitLeft;

    public FrontPairKeeper()
        : this(ZOrder.KeepUnder, ZOrder.TuckUnder, ZOrder.StandUnder, ZOrder.LeadUp, ZOrder.IsFrontPair, ZOrder.IsRightUnder,
            Win32WindowEnumerator.Foreground, ZOrder.IsOf, ZOrder.IsOurs)
    {
    }

    /// <param name="keepUnder"><see cref="ZOrder.KeepUnder"/>: the move's <c>WINDOWPOS</c>, the shell, VS Code.</param>
    /// <param name="tuckUnder"><see cref="ZOrder.TuckUnder"/>: the shell, VS Code.</param>
    /// <param name="standUnder"><see cref="ZOrder.StandUnder"/>: the shell, VS Code.</param>
    /// <param name="leadUp"><see cref="ZOrder.LeadUp"/>: the shell, VS Code.</param>
    /// <param name="isFrontPair"><see cref="ZOrder.IsFrontPair(nint, nint)"/>: VS Code, the shell.</param>
    /// <param name="isRightUnder"><see cref="ZOrder.IsRightUnder(nint, nint)"/>: VS Code, the shell.</param>
    /// <param name="foreground">The window the user works in now; 0 while nobody has the foreground.</param>
    /// <param name="isOf"><see cref="ZOrder.IsOf"/>: a window, and the window it may be or belong to.</param>
    /// <param name="isOurs">Whether a window is of the shell's own process.</param>
    internal FrontPairKeeper(Func<nint, nint, nint, FrontMove> keepUnder, Action<nint, nint> tuckUnder, Action<nint, nint> standUnder,
        Action<nint, nint> leadUp, Func<nint, nint, bool> isFrontPair, Func<nint, nint, bool> isRightUnder, Func<nint> foreground,
        Func<nint, nint, bool> isOf, Func<nint, bool> isOurs)
    {
        _keepUnder = keepUnder;
        _tuckUnder = tuckUnder;
        _standUnder = standUnder;
        _leadUp = leadUp;
        _isFrontPair = isFrontPair;
        _isRightUnder = isRightUnder;
        _foreground = foreground;
        _isOf = isOf;
        _isOurs = isOurs;
    }

    /// <summary>
    /// With each <c>WM_WINDOWPOSCHANGING</c> of the shell: a move over VS Code is held back or noted
    /// (<see cref="ZOrder.KeepUnder"/>). Not a move the keeper makes itself (under VS Code, or to the top to lead it up):
    /// Windows reports the one under VS Code as a move right under the shell's hidden IME window, which reads as one more
    /// move over VS Code, and the shell tucked itself a second time from inside the first (#460). Nor while VS Code is on
    /// its way up to the shell: the shell is over it on purpose then, and held back or tucked it would leave VS Code where
    /// the shell no longer is.
    /// </summary>
    /// <param name="windowPos">The message's <c>WINDOWPOS</c>.</param>
    public void Moving(nint windowPos, nint self, nint upper)
    {
        if (_movingItself)
        {
            return;
        }

        _tuckWhenMoved = _awaited == 0 && _keepUnder(windowPos, self, upper) == FrontMove.Lifted;
    }

    /// <summary>
    /// With each <c>WM_WINDOWPOSCHANGED</c> of the shell: gone over VS Code from behind another window, it puts itself back
    /// under VS Code as soon as the move is done, in the same message rather than a dispatcher pass later (#213).
    /// </summary>
    public void Moved(nint self, nint upper)
    {
        if (_movingItself || !_tuckWhenMoved)
        {
            return;
        }

        _tuckWhenMoved = false;
        TuckUnder(self, upper);
    }

    /// <summary><see cref="ZOrder.TuckUnder"/>, as a move of the shell's own that <see cref="Moving"/> leaves alone.</summary>
    public void TuckUnder(nint self, nint upper) => MoveItself(_tuckUnder, self, upper);

    private void MoveItself(Action<nint, nint> move, nint self, nint upper)
    {
        _movingItself = true;
        try
        {
            move(self, upper);
        }
        finally
        {
            _movingItself = false;
        }
    }

    /// <summary>The shell has just come forward: <see cref="Settle"/> looks from now on.</summary>
    /// <param name="keepsForeground">
    /// False when it gave VS Code the foreground (activated by the keyboard or the taskbar, a title-bar click released);
    /// true when it keeps it: a click on its content, or one on its title bar that is still held.
    /// </param>
    public void CameForward(bool keepsForeground)
    {
        _keepsForeground = keepsForeground;
        _looksInFront = 0;
        _stepsLeft = SettleSteps;
    }

    /// <summary>
    /// One look after <see cref="CameForward"/>, until the shell stands right under VS Code at the front. Coming forward,
    /// the shell went under a VS Code that was still under the window in front and asked that window to go below; a window
    /// whose program is busy stays where it is until the program gets to it, and one of an elevated program refuses (#460).
    /// <para>
    /// With the foreground given to VS Code, VS Code then came to the front alone and the shell stayed behind that window
    /// until it was activated a second time. Once VS Code has the foreground it is on top, and the shell puts itself right
    /// under it: that needs nothing from the other program and asks nothing of it (<see cref="ZOrder.StandUnder"/>), so a
    /// window that comes up over the two meanwhile stays where it is. VS Code takes the foreground on its own thread: the
    /// shell waits while the foreground is still its own or nobody's.
    /// </para>
    /// <para>
    /// With the foreground kept, neither came forward until that window answered. The window gets <see cref="LeadAfter"/>
    /// looks to give way; then the shell goes to the top and asks VS Code to come right under it, which Windows grants
    /// where it refuses VS Code the top (<see cref="ZOrder.LeadUp"/>). Asked once: asked again, a VS Code that is slow
    /// would go back under the shell after the shell went under it. Not with the foreground given away: VS Code would
    /// take the foreground first and then go under the shell, as it was asked.
    /// </para>
    /// <para>
    /// VS Code right under the shell is the pair the wrong way round, and the shell goes under it wherever the two are
    /// (<see cref="ZOrder.IsRightUnder(nint, nint)"/>). VS Code asked up answers on its own thread, so it is waited for
    /// past everything below, for <see cref="AwaitSteps"/> looks: it would come under the shell with nobody looking.
    /// </para>
    /// <para>
    /// Otherwise the looks end when the Cab shows no VS Code, when the pair stands, when another program has the
    /// foreground (the user went on), when a dialog of the shell's is up (put under VS Code, the shell would take the
    /// dialog along and hide it there), or after <see cref="SettleSteps"/> of them.
    /// </para>
    /// </summary>
    /// <param name="dialog">A dialog of the shell's that is up; 0 for none.</param>
    /// <returns>Whether to look again.</returns>
    public bool Settle(nint self, nint upper, nint dialog)
    {
        // Another VS Code in the Cab by now, or none; or the one asked up never came.
        if (_awaited != 0 && (upper != _awaited || --_awaitLeft <= 0))
        {
            _awaited = 0;
        }

        var looks = _stepsLeft > 0;
        if (!looks && _awaited == 0)
        {
            return false;
        }

        _stepsLeft = Math.Max(0, _stepsLeft - 1);
        if (upper == 0 || dialog != 0)
        {
            _stepsLeft = 0;
        }
        else if (_isRightUnder(upper, self))
        {
            MoveItself(_standUnder, self, upper);
            _awaited = 0;
        }
        else if (looks)
        {
            Look(self, upper);
        }

        return _stepsLeft > 0 || _awaited != 0;
    }

    private void Look(nint self, nint upper)
    {
        if (_isFrontPair(upper, self))
        {
            _stepsLeft = 0;
            return;
        }

        var front = _foreground();
        if (_isOf(front, upper))
        {
            MoveItself(_standUnder, self, upper);
        }
        else if (front == self && _keepsForeground)
        {
            if (_awaited == 0 && _looksInFront++ == LeadAfter)
            {
                MoveItself(_leadUp, self, upper);
                _awaited = upper;
                _awaitLeft = AwaitSteps;
            }
        }
        else if (front != 0 && !_isOurs(front))
        {
            _stepsLeft = 0;
        }
    }
}
