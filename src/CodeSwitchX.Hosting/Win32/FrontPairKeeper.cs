namespace CodeSwitchX.Hosting.Win32;

/// <summary>
/// Keeps the shell and the VS Code window its Cab shows together at the front, the shell right under VS Code
/// (<see cref="ZOrder"/>): what the shell does with each move of its own (<see cref="Moving"/>, <see cref="Moved"/>), and
/// once it has given VS Code the foreground (<see cref="HandedOver"/>, <see cref="Settle"/>). UI thread only.
/// </summary>
public sealed class FrontPairKeeper
{
    /// <summary>How often <see cref="Settle"/> looks before it gives up: two seconds at the shell's 30 ms.</summary>
    public const int SettleSteps = 66;

    private readonly Func<nint, nint, nint, FrontMove> _keepUnder;
    private readonly Action<nint, nint> _tuckUnder;
    private readonly Action<nint, nint> _standUnder;
    private readonly Func<nint, nint, bool> _isFrontPair;
    private readonly Func<nint> _foreground;
    private readonly Func<nint, nint, bool> _isOf;
    private readonly Func<nint, bool> _isOurs;
    private bool _tuckWhenMoved;
    private bool _tucking;
    private int _stepsLeft;

    public FrontPairKeeper()
        : this(ZOrder.KeepUnder, ZOrder.TuckUnder, ZOrder.StandUnder, ZOrder.IsFrontPair, Win32WindowEnumerator.Foreground, ZOrder.IsOf, ZOrder.IsOurs)
    {
    }

    /// <param name="keepUnder"><see cref="ZOrder.KeepUnder"/>: the move's <c>WINDOWPOS</c>, the shell, VS Code.</param>
    /// <param name="tuckUnder"><see cref="ZOrder.TuckUnder"/>: the shell, VS Code.</param>
    /// <param name="standUnder"><see cref="ZOrder.StandUnder"/>: the shell, VS Code.</param>
    /// <param name="isFrontPair"><see cref="ZOrder.IsFrontPair(nint, nint)"/>: VS Code, the shell.</param>
    /// <param name="foreground">The window the user works in now; 0 while nobody has the foreground.</param>
    /// <param name="isOf"><see cref="ZOrder.IsOf"/>: a window, and the window it may be or belong to.</param>
    /// <param name="isOurs">Whether a window is of the shell's own process.</param>
    internal FrontPairKeeper(Func<nint, nint, nint, FrontMove> keepUnder, Action<nint, nint> tuckUnder, Action<nint, nint> standUnder,
        Func<nint, nint, bool> isFrontPair, Func<nint> foreground, Func<nint, nint, bool> isOf, Func<nint, bool> isOurs)
    {
        _keepUnder = keepUnder;
        _tuckUnder = tuckUnder;
        _standUnder = standUnder;
        _isFrontPair = isFrontPair;
        _foreground = foreground;
        _isOf = isOf;
        _isOurs = isOurs;
    }

    /// <summary>
    /// With each <c>WM_WINDOWPOSCHANGING</c> of the shell: a move over VS Code is held back or noted
    /// (<see cref="ZOrder.KeepUnder"/>). Not the shell's own move under VS Code: Windows reports it as a move right under
    /// the shell's hidden IME window, which reads as one more move over VS Code, and the shell tucked itself a second time
    /// from inside the first (#460).
    /// </summary>
    /// <param name="windowPos">The message's <c>WINDOWPOS</c>.</param>
    public void Moving(nint windowPos, nint self, nint upper)
    {
        if (!_tucking)
        {
            _tuckWhenMoved = _keepUnder(windowPos, self, upper) == FrontMove.Lifted;
        }
    }

    /// <summary>
    /// With each <c>WM_WINDOWPOSCHANGED</c> of the shell: gone over VS Code from behind another window, it puts itself back
    /// under VS Code as soon as the move is done, in the same message rather than a dispatcher pass later (#213).
    /// </summary>
    public void Moved(nint self, nint upper)
    {
        if (_tucking || !_tuckWhenMoved)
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
        _tucking = true;
        try
        {
            move(self, upper);
        }
        finally
        {
            _tucking = false;
        }
    }

    /// <summary>The shell has just given VS Code the foreground: <see cref="Settle"/> looks from now on.</summary>
    public void HandedOver() => _stepsLeft = SettleSteps;

    /// <summary>
    /// One look after <see cref="HandedOver"/>: with VS Code in front and a window still between it and the shell, the shell
    /// puts itself right under VS Code. Coming forward, the shell went under a VS Code that was still under the window in
    /// front and asked that window to go below; a window whose program is busy stays where it is until the program gets to
    /// it, and one of an elevated program refuses. The foreground then took VS Code alone to the front, and the shell stayed
    /// behind that window until it was activated a second time (#460). With VS Code on top the shell needs nothing from
    /// the other program, and asks nothing of it (<see cref="ZOrder.StandUnder"/>): a window that comes up over the two
    /// meanwhile stays where it is.
    /// <para>
    /// VS Code takes the foreground on its own thread, so the shell may have to look more than once: it waits while the
    /// foreground is still its own or nobody's, and ends when the pair stands, when another program has the foreground
    /// (the user went on), when a dialog of its own is up (put under VS Code, it would take the dialog along and hide it
    /// there), or after <see cref="SettleSteps"/> looks.
    /// </para>
    /// </summary>
    /// <param name="dialog">A dialog of the shell's that is up; 0 for none.</param>
    /// <returns>Whether to look again.</returns>
    public bool Settle(nint self, nint upper, nint dialog)
    {
        if (_stepsLeft <= 0)
        {
            return false;
        }

        _stepsLeft--;
        if (upper == 0 || dialog != 0 || _isFrontPair(upper, self))
        {
            _stepsLeft = 0;
            return false;
        }

        var front = _foreground();
        if (_isOf(front, upper))
        {
            MoveItself(_standUnder, self, upper);
        }
        else if (front != 0 && !_isOurs(front))
        {
            _stepsLeft = 0;
        }

        return _stepsLeft > 0;
    }
}
