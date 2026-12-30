using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeSwitchX.UI.Raven;

/// <summary>What the panel holds in sight of the projects while the talk goes on (#534): the cards that wait.</summary>
public sealed partial class RavenPanelViewModel
{
    /// <summary>The most waiting cards named under the log; the rest are counted.</summary>
    internal const int MostWaitingCards = 3;

    /// <summary>The cards that wait, the oldest first, under the log: with one talk about every project they would scroll away (UI thread).</summary>
    public ObservableCollection<ChatAskCard> WaitingCards { get; } = [];

    /// <summary>"and 2 more" under them; null when all are named.</summary>
    [ObservableProperty]
    private string? _moreWaiting;

    /// <summary>A card came, was answered, or its project went.</summary>
    private void RefreshWaitingCards()
    {
        var open = OpenCards();
        List<ChatAskCard> named = [.. open.Take(MostWaitingCards)];
        if (!named.SequenceEqual(WaitingCards))
        {
            WaitingCards.Clear();
            named.ForEach(WaitingCards.Add);
        }

        MoreWaiting = open.Count > named.Count ? $"and {open.Count - named.Count} more" : null;
    }

    /// <summary>The card is scrolled to in the log. One the log let go of (<see cref="MaximumLogEntries"/>) comes back at its end: it still waits.</summary>
    [RelayCommand]
    private void ShowCard(ChatAskCard card)
    {
        var entry = Log.LastOrDefault(e => e.Ask == card);
        if (entry is null)
        {
            entry = new RavenLogEntry(card.Permission is null ? RavenLogKind.Question : RavenLogKind.Permission, card.Said, card.Ask.At) { Chat = card.ShownIn ?? YardChat, Ask = card };
            TrimLog(room: 1);
            Log.Add(entry);
        }

        if (Reports is { } page)
        {
            page.IsOpen = false;
        }

        CardRequested?.Invoke(entry);
    }

    /// <summary>Shows the oldest card that waits of the project, on the word of a click elsewhere in the app.</summary>
    public void ShowCardOf(Guid workspaceId)
    {
        if (OpenCards().FirstOrDefault(c => c.ShownIn?.WorkspaceId == workspaceId) is { } card)
        {
            ShowCard(card);
        }
    }
}
