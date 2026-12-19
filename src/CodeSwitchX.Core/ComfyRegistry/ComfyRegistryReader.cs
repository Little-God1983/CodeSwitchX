namespace CodeSwitchX.Core.ComfyRegistry;

/// <summary>Asks the Comfy registry for a pack's versions (#481): public, with no sign-in.</summary>
public sealed class ComfyRegistryReader(HttpClient http)
{
    /// <summary>A client for the app: a hung registry ends after half a minute, and the address is looked up again now and then.</summary>
    public static HttpClient CreateClient() => new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 8 * 1024 * 1024,
    };

    /// <returns>The versions, none for a pack the registry does not know; null when the answer is no list of versions. An answer that is an error throws.</returns>
    public async Task<ComfyRegistryStatus?> ReadAsync(string name, CancellationToken ct) =>
        ComfyRegistryStatus.Parse(await http.GetStringAsync(new Uri($"https://api.comfy.org/nodes/{Uri.EscapeDataString(name)}/versions?include_status_reason=true"), ct).ConfigureAwait(false));
}
