using CodeSwitchX.Chats;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeSwitchX.UI.Settings;

/// <summary>
/// The Yard page's word on the program the chats run in (#530): a new version of it comes by itself once no chat is at work, and a server one of them
/// started would hold that up for good. UI thread.
/// </summary>
public sealed partial class ChatHostViewModel : ObservableObject
{
    private readonly IHostedChats _hosted;
    private readonly Func<string, string?> _titleOf;

    /// <summary>The chats that hold up a new version, for the user; null when nothing does.</summary>
    [ObservableProperty]
    private string? _waitsFor;

    /// <summary>Why they were not stopped.</summary>
    [ObservableProperty]
    private string? _problem;

    public ChatHostViewModel(IHostedChats hosted, Func<string, string?> titleOf, IUiDispatcher ui)
    {
        _hosted = hosted;
        _titleOf = titleOf;
        hosted.Changed += _ => ui.Post(Look);
        hosted.HostChanged += () => ui.Post(Look);
        Look();
    }

    private void Look()
    {
        var chats = _hosted.HostIsOutdated ? _hosted.AtWork : [];
        WaitsFor = chats.Count == 0 ? null
            : $"A new version of the chat host waits for: {string.Join(", ", chats.Select(c => _titleOf(c.Id) is { Length: > 0 } title ? title : "a chat without a title"))}";
        if (WaitsFor is null)
        {
            Problem = null;
        }
    }

    /// <summary>Each goes on with the user's next message.</summary>
    [RelayCommand]
    private async Task StopAsync()
    {
        Problem = null;
        try
        {
            await Task.WhenAll(_hosted.AtWork.Select(c => _hosted.RestAsync(c.Id, CancellationToken.None)));
        }
        catch (YardActionException ex)
        {
            Problem = ex.Message;
        }
    }
}
