using System.Security.Cryptography;

namespace CodeSwitchX.Chats.Tests;

/// <summary>The chat host's copy in the data folder (#530): run where it is built, it would lock its files and fail the next build.</summary>
public sealed class ChatHostFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "csx-hostfiles-" + Guid.NewGuid().ToString("N"));
    private readonly string _shipped;
    private readonly string _copies;
    private readonly ChatHostFiles _files;

    public ChatHostFilesTests()
    {
        _shipped = Path.Combine(_root, "shipped");
        _copies = Path.Combine(_root, "copies");
        Ship("the program");
        _files = new ChatHostFiles(_shipped, _copies);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Its_version_is_what_the_program_is() =>
        _files.Version.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(_shipped, ChatHostFiles.Program))))[..12]);

    [Fact]
    public void The_copy_is_made_once_and_whole()
    {
        var exe = _files.EnsureCopy();

        exe.ShouldBe(Path.Combine(_copies, _files.Version, ChatHostFiles.Exe));
        Names(Path.GetDirectoryName(exe)!).ShouldBe(Names(_shipped));
        Directory.GetDirectories(_copies).ShouldHaveSingleItem();

        using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _files.EnsureCopy().ShouldBe(exe, "a host that runs from it holds the file");
        }
    }

    [Fact]
    public void A_copy_half_made_is_made_again()
    {
        var exe = _files.EnsureCopy();
        File.Delete(Path.Combine(Path.GetDirectoryName(exe)!, ChatHostFiles.Program));
        File.WriteAllText(exe, "");

        _files.EnsureCopy();

        File.ReadAllText(exe).ShouldBe("exe");
        Names(Path.GetDirectoryName(exe)!).ShouldBe(Names(_shipped));
    }

    [Fact]
    public void A_version_in_use_is_not_removed()
    {
        var used = _files.EnsureCopy();
        Ship("the next program");
        var unused = new ChatHostFiles(_shipped, _copies).EnsureCopy();
        Ship("the newest program");
        var newest = new ChatHostFiles(_shipped, _copies);
        newest.EnsureCopy();

        using (new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            newest.RemoveOld();
        }

        Names(Path.GetDirectoryName(used)!).ShouldBe(Names(_shipped), "all of it: the host still runs");
        Directory.Exists(Path.GetDirectoryName(unused)).ShouldBeFalse();
        File.Exists(newest.EnsureCopy()).ShouldBeTrue();
    }

    [Fact]
    public void A_folder_a_copy_was_left_half_way_in_goes_too()
    {
        var left = Path.Combine(_copies, "0123456789ab.tmp");
        Directory.CreateDirectory(left);
        File.WriteAllText(Path.Combine(left, ChatHostFiles.Exe), "ex");

        _files.RemoveOld();

        Directory.Exists(left).ShouldBeFalse();
    }

    private void Ship(string program)
    {
        Directory.CreateDirectory(_shipped);
        File.WriteAllText(Path.Combine(_shipped, ChatHostFiles.Exe), "exe");
        File.WriteAllText(Path.Combine(_shipped, ChatHostFiles.Program), program);
        File.WriteAllText(Path.Combine(_shipped, "CodeSwitchX.ChatHost.runtimeconfig.json"), "{}");
    }

    private static string[] Names(string folder) => [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];
}
