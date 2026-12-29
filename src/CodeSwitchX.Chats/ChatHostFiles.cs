using System.Security.Cryptography;

namespace CodeSwitchX.Chats;

/// <summary>
/// The chat host as it ships with the app, and the copy it runs from in the data folder (#530). It goes on while the app is built or replaced, and run
/// from the app's own folder it would lock files there.
/// </summary>
/// <param name="shipped">Beside the app: <c>chathost\</c>.</param>
/// <param name="copies">Gets a folder per version.</param>
public sealed class ChatHostFiles(string shipped, string copies)
{
    public const string Exe = "CodeSwitchX.ChatHost.exe";

    /// <summary>The program itself; the exe only starts it and is the same in every version.</summary>
    internal const string Program = "CodeSwitchX.ChatHost.dll";

    private readonly Lazy<string> _version = new(() =>
    {
        using var program = File.OpenRead(Path.Combine(shipped, Program));
        return Convert.ToHexStringLower(SHA256.HashData(program))[..12];
    });

    /// <summary>The first 12 digits of the program's SHA-256, as the host itself says it: the same until its code changes.</summary>
    public string Version => _version.Value;

    /// <summary>The exe of this version's copy, made when it is not there yet or not whole.</summary>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: it cannot be made.</exception>
    public string EnsureCopy()
    {
        var folder = Path.Combine(copies, Version);
        if (!IsWhole(folder))
        {
            if (!Directory.Exists(folder))
            {
                // Beside it and then renamed: a copy broken off is never taken for one.
                var making = Path.Combine(copies, $"{Version}.{Guid.NewGuid():N}.tmp");
                CopyTo(making);
                try
                {
                    Directory.Move(making, folder);
                }
                catch (IOException) when (IsWhole(folder))
                {
                    Directory.Delete(making, recursive: true); // another one was quicker
                }
            }
            else
            {
                CopyTo(folder);
            }
        }

        return Path.Combine(folder, Exe);
    }

    /// <summary>Takes away the copies of other versions, but for one a host still runs from.</summary>
    public void RemoveOld()
    {
        if (!Directory.Exists(copies))
        {
            return;
        }

        foreach (var folder in Directory.GetDirectories(copies).Where(f => !Path.GetFileName(f).Equals(Version, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                foreach (var file in Directory.GetFiles(folder))
                {
                    using var free = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); // looked at first: half a folder is worse than an old one
                }

                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // in use: the next start of the app looks again
            }
        }
    }

    private bool IsWhole(string folder) =>
        Directory.GetFiles(shipped).All(f => new FileInfo(Path.Combine(folder, Path.GetFileName(f))) is { Exists: true } copy && copy.Length == new FileInfo(f).Length);

    private void CopyTo(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(shipped))
        {
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
        }
    }
}
