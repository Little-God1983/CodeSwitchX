using System.Text;
using Shouldly;

namespace CodeSwitchX.ChatHost.Tests;

/// <summary>#530: the app replaces a running host when the host's file differs, so the file must come from its code alone.</summary>
public class HostBuildTests
{
    /// <summary>The commit it is built from stands in the symbols, by which the program itself differs too: their checksum is in it.</summary>
    [Fact]
    public void The_host_is_the_same_whatever_commit_it_is_built_from()
    {
        var symbols = Path.ChangeExtension(typeof(ChatHostServer).Assembly.Location, ".pdb");

        var text = Encoding.Latin1.GetString(File.ReadAllBytes(symbols));

        text.Contains("ChatHostServer.cs", StringComparison.Ordinal).ShouldBeTrue(); // these are the host's symbols, and readable this way
        text.Contains("\"documents\"", StringComparison.Ordinal).ShouldBeFalse("Source Link writes the commit into the symbols");
    }
}
