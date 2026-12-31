using System.Net.Http;

namespace CodeSwitchX.UI.Raven;

/// <summary>Sends a line to the user's phone (#540).</summary>
public interface IPhone
{
    /// <returns>Null once it is on its way; else what went wrong, in a sentence that does not hold the address. Never faults, but for <paramref name="ct"/>.</returns>
    Task<string?> SendAsync(Uri address, string text, CancellationToken ct);
}

/// <summary>By ntfy (https://ntfy.sh), or a server of the user's own that runs it: what is sent to a topic's address, the phones that listen to that topic show.</summary>
/// <remarks>Whoever knows the topic can read along: the address is as good as a password, and is not logged.</remarks>
public sealed class NtfyPhone(HttpClient http) : IPhone
{
    /// <summary>A client for the app. It follows no redirect: a POST that is sent on arrives as a GET, and would count as sent.</summary>
    public static HttpClient CreateClient() => new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 64 * 1024,
    };

    /// <summary>The address of a topic as the user wrote it: "https://ntfy.sh/my-topic", or without the "https://". Null for what is none.</summary>
    public static Uri? AddressOf(string? written)
    {
        var text = (written ?? "").Trim();
        if (text.Length > 0 && !text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        // A slash at the end is no part of the topic, and ntfy knows no topic by it.
        return !text.Contains(' ') && Uri.TryCreate(text.TrimEnd('/'), UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp)
            && address.AbsolutePath.Length > 1 ? address : null;
    }

    public async Task<string?> SendAsync(Uri address, string text, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new StringContent(text) };
            request.Headers.Add("Title", "CodeSwitchX");
            using var answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var code = (int)answer.StatusCode;
            return code switch
            {
                >= 200 and < 300 => null,
                >= 300 and < 400 => $"The server sends this address on to another one ({code}): use that one, with https if it began with http.",
                401 or 403 => $"The server does not let this address send ({code}).",
                429 => $"The server got too many messages for now ({code}).",
                _ => $"The server did not take the message ({code}).",
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "The server did not answer in time.";
        }
        catch (HttpRequestException) // its message has the server's name in it
        {
            return "The server could not be reached.";
        }
    }
}

/// <summary>What the phone is told of what waits (#540).</summary>
internal static class PhoneWords
{
    /// <param name="names">Whether the project and the work are named: they leave the PC then.</param>
    public static string Of(IReadOnlyList<WaitingThing> waiting, bool names, DateTimeOffset now) =>
        names ? ReminderWords.Of(waiting, 0, now) : waiting.Count == 1 ? "One thing waits for you." : $"{waiting.Count} things wait for you.";
}
