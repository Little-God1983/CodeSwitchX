using System.Security.Cryptography;
using System.Security.Principal;
using CodeSwitchX.Chats.Protocol;

namespace CodeSwitchX.ChatHost;

/// <summary>
/// <c>CodeSwitchX.ChatHost.exe [--pipe &lt;name&gt;] [--log &lt;folder&gt;]</c>: runs the chats of CodeSwitchX, one Claude Code each, and goes on while
/// the app is closed, rebuilt or gone (#530). One per Windows user: a second ends at once.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var user = WindowsIdentity.GetCurrent();
        var pipe = After(args, "--pipe") ?? HostPipe.NameFor(user.User!.Value);
        using var only = new Mutex(initiallyOwned: false, @"Local\" + pipe, out var first);
        if (!first)
        {
            return 0;
        }

        var log = After(args, "--log") is { } folder ? new HostLog(folder, TimeProvider.System) : null;
        var version = Version();
        log?.RemoveOld();
        log?.Write($"started, version {version}");
        try
        {
            using var starter = new HostedProcessStarter();
            await new ChatHostServer(pipe, starter, TimeProvider.System, version, log is null ? null : log.Write).RunAsync(CancellationToken.None).ConfigureAwait(false);
            log?.Write("ended");
            return 0;
        }
        catch (Exception ex)
        {
            log?.Write($"failed: {ex}");
            return 1;
        }
    }

    /// <summary>The first 12 digits of this file's own SHA-256: the app compares it with the host it ships (ChatHostFiles).</summary>
    private static string Version()
    {
        using var file = File.OpenRead(typeof(Program).Assembly.Location);
        return Convert.ToHexStringLower(SHA256.HashData(file))[..12];
    }

    private static string? After(string[] args, string name) =>
        Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
}
