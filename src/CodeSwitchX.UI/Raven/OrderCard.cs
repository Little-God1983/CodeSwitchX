using CodeSwitchX.Core.Yard;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// The "Send?" card (#535): what Raven is about to send, whole, open until the user says yes or no to it. It is sent word for word as it stands here.
/// </summary>
/// <param name="number">By which the user and Raven's brain name it.</param>
public sealed partial class OrderCard(int number, IReadOnlyList<RavenOrder> orders, DateTimeOffset at) : ObservableObject
{
    public int Number { get; } = number;

    public IReadOnlyList<RavenOrder> Orders { get; } = orders;

    public DateTimeOffset At { get; } = at;

    /// <summary>The orders as the card shows them.</summary>
    public IReadOnlyList<OrderLine> Lines { get; } = [.. orders.Select(OrderWords.OnCard)];

    /// <summary>What the user is asked with it: "Shall I send it?".</summary>
    public string Asks { get; } = OrderWords.Asks(orders);

    /// <summary>What the button that says yes to it is called.</summary>
    public string YesText { get; } = orders switch { [NewChatOrder] => "Start", [StopAskingOrder] => "Yes", [CloseChatOrder] => "Close it", _ => "Send" };

    /// <summary>What the one that says no is called.</summary>
    public string NoText { get; } = orders is [CloseChatOrder] ? "Keep it" : "Don't send";

    public string YesToolTip { get; } = orders is [CloseChatOrder] ? "It stays among the project's earlier chats, and can be opened again" : "Exactly as it stands here";

    public string NoToolTip { get; } = orders is [CloseChatOrder] ? "It stays open, and Raven does not offer it again" : "Nothing of it goes out";

    /// <summary>Raven offered to close a chat (#539): nothing is sent by it, and nothing the user asked for is lost with it.</summary>
    internal bool IsOffer { get; } = OrderWords.IsOffer(orders);

    public string AwaitsYesLine { get; } = orders is [NewChatOrder or StopAskingOrder or CloseChatOrder] ? "Say yes, or click." : "Say yes to send it, or click.";

    /// <summary>What its orders are for, to be followed up on; what the user said for them and how.</summary>
    internal OrderSource Source { get; init; } = new([], Aloud: false, Mutes: null);

    [ObservableProperty]
    private bool _isOpen = true;

    /// <summary>It was read to the user, and their next yes is for it.</summary>
    [ObservableProperty]
    private bool _awaitsYes;

    /// <summary>What became of it, once it is closed; null while it is open.</summary>
    [ObservableProperty]
    private string? _outcome;
}

/// <summary>One order on a card.</summary>
/// <param name="Whom">"Harbor · Docs pass", "Atlas · new chat".</param>
/// <param name="Text">What is sent, whole.</param>
/// <param name="Then">What is sent after that, by itself; empty for nothing.</param>
/// <param name="Asked">The question it answers; null for none.</param>
public sealed record OrderLine(string Whom, string Text, IReadOnlyList<string> Then, string? Asked = null);

/// <summary>Whose words the orders are, for what comes of them (<see cref="Missions"/>).</summary>
/// <param name="Lines">What the user said for them.</param>
/// <param name="Aloud">They said it, and did not type it.</param>
/// <param name="Mutes">How often Raven had been muted by then; null when a report led to them, which is quiet by itself after a mute.</param>
internal sealed record OrderSource(IReadOnlyList<UserLine> Lines, bool Aloud, int? Mutes);

/// <summary>What became of an order.</summary>
/// <param name="Chat">Who has it; null when there is none, or the Yard does not show it yet.</param>
/// <param name="Failure">Why it did not go out, a sentence for the user; null when it did.</param>
/// <param name="SendTo">The send name of the chat in a VS Code tab that Raven's brain is still to send it to; null when the app has done it.</param>
public sealed record Delivery(RavenOrder Order, YardChat? Chat, string? Failure = null, string? SendTo = null);
