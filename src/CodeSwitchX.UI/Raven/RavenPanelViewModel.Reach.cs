using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>A notification of Windows for what waits (#540).</summary>
/// <param name="SessionId">The chat it is of; null for several.</param>
public sealed record ScreenSign(string Title, string Text, Guid? Project, string? SessionId);

/// <summary>The ways to reach the user beyond the voice, the longer something waits (#540): a notification on the screen, and a message on the phone.</summary>
public sealed partial class RavenPanelViewModel
{
    private readonly IPhone? _phone;

    /// <summary>A reminder that was not reacted to is shown as a notification too ("Also show it on the screen" in Settings).</summary>
    public bool ShowsSign
    {
        get;
        set
        {
            field = value;
            if (!value)
            {
                TakeSignAway();
            }
        }
    } = true;

    /// <summary>The address of the user's ntfy topic as they wrote it; empty for no phone.</summary>
    public string PhoneAddress { get; set; } = "";

    /// <summary>The phone is told which project and work it is, and not only how many.</summary>
    public bool PhoneNames { get; set; }

    /// <summary>A notification is to be shown; null when there is nothing left of the last one. UI thread.</summary>
    internal event Action<ScreenSign?>? SignChanged;

    /// <summary>From which reminder of a thing on it is shown on the screen too.</summary>
    private const int SignFrom = 2;

    /// <summary>What the notification on the screen is of, until none of it waits any more.</summary>
    private IReadOnlyList<WaitingThing> _signed = [];

    /// <summary>A message is on its way to the phone.</summary>
    private bool _isPhoning;

    /// <summary>Not before then, whether the last message got through or not.</summary>
    private DateTimeOffset _phoneFrom;

    /// <summary>A reminder that was not reacted to is shown on the screen, unless it stands in the talk in front of the user.</summary>
    private void ShowSign(IReadOnlyList<WaitingThing> due, int step, string text)
    {
        if (!ShowsSign || step < SignFrom || IsWindowActive || _isLocked)
        {
            return;
        }

        _signed = due;
        var only = due is [var one] ? one : null;
        SignChanged?.Invoke(new ScreenSign("Raven", text, only?.Project, only?.SessionId));
    }

    /// <summary>The notification goes once nothing of what it names waits any more, or the user wants to hear no more of it.</summary>
    private void TakeSignAwayOnceOver(IReadOnlyList<WaitingThing> waiting)
    {
        if (!_signed.Any(s => waiting.Any(w => w.SessionId == s.SessionId && w.Since == s.Since) && _reminders?.Follows(s) == true && !ChatOf(s.Project).IsMuted))
        {
            TakeSignAway();
        }
    }

    private void TakeSignAway()
    {
        if (_signed.Count > 0)
        {
            _signed = [];
            SignChanged?.Invoke(null);
        }
    }

    /// <summary>Whether anything is looked for the phone while the PC is locked.</summary>
    private bool HasPhone => _phone is not null && Reminds && !IsMuted && NtfyPhone.AddressOf(PhoneAddress) is not null;

    /// <summary>Tells the phone of what waits, once it is due for it. Never faults.</summary>
    private async Task TellPhoneAsync()
    {
        if (_isPhoning || !HasPhone || _phone is not { } phone || _reminders is not { } reminders || NtfyPhone.AddressOf(PhoneAddress) is not { } address
            || _time.GetUtcNow() < _phoneFrom)
        {
            return;
        }

        // What is on screen behind the lock is in front of nobody.
        var due = reminders.ForPhone(t => _isLocked ? !ChatOf(t.Project).IsMuted : MayRemindOf(t), _isLocked ? reminders.AwaySince ?? _lockedAt : null);
        if (due.Count == 0)
        {
            return;
        }

        _isPhoning = true;
        try
        {
            var failed = await phone.SendAsync(address, PhoneWords.Of(due, PhoneNames, _time.GetUtcNow()), _closing.Token);
            if (failed is null)
            {
                reminders.Phoned(due);
            }
            else
            {
                _logger.LogWarning("The phone was not told of what waits: {Failure} It is tried again in ten minutes", failed);
            }
        }
        catch (OperationCanceledException)
        {
            // the app closes
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Telling the phone of what waits failed");
        }
        finally
        {
            (_isPhoning, _phoneFrom) = (false, _time.GetUtcNow() + Reminders.First);
        }
    }
}
