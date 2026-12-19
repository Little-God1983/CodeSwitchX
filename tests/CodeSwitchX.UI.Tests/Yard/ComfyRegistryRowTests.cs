using CodeSwitchX.Core.ComfyRegistry;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>#481: a pack's row says what users get and where the newest version stands, and on hover the last four results.</summary>
public class ComfyRegistryRowTests
{
    private static ComfyPackVersion Accepted(string version) => new(version, ComfyReview.Accepted, "accepted");

    private static ComfyPackVersion Pending(string version) => new(version, ComfyReview.Pending, "pending");

    private static ComfyPackVersion Rejected(string version, string? reason = null) => new(version, ComfyReview.Rejected, "rejected", reason);

    private static GitLine Line(ComfyRegistryStatus? registry, string name = "acme-pack", string? version = null, string? folder = null, string path = @"C:\repos\Acme") =>
        new(folder, "main", 0, path, IsRepository: true, Pack: new ComfyPack(path, name, version), Registry: registry);

    private static ComfyRegistryRow Row(string? ownVersion, params ComfyPackVersion[] versions) =>
        ComfyRegistryRow.Of([Line(new ComfyRegistryStatus(versions), version: ownVersion)]).ShouldHaveSingleItem();

    [Fact]
    public void The_accepted_version_is_in_front_and_the_newest_in_the_pill()
    {
        var row = Row("1.17.0", Pending("1.17.0"), Pending("1.16.0"), Rejected("1.15.0", "policy-v0.10: rce-remote-code"), Accepted("1.14.0"), Accepted("1.13.0"));

        row.Lead.ShouldBe("Registry");
        row.Version.ShouldBe("1.14.0");
        row.Pill.ShouldBe("1.17.0 pending");
        row.Review.ShouldBe(ComfyReview.Pending);
        row.ToolTip.ShouldBe("1.17.0 pending\n1.16.0 pending\n1.15.0 rejected (policy-v0.10: rce-remote-code)\n1.14.0 accepted");
        row.Url.ShouldBe("https://registry.comfy.org/nodes/acme-pack");
        row.OpenText.ShouldBe("1.17.0 pending. Open acme-pack on the Comfy registry");
    }

    [Fact]
    public void A_newest_version_that_is_accepted_is_not_named_twice()
    {
        var row = Row("1.2.0", Accepted("1.2.0"), Rejected("1.1.0"));

        row.Version.ShouldBe("1.2.0");
        row.Pill.ShouldBe("accepted");
        row.ToolTip.ShouldBe("1.2.0 accepted\n1.1.0 rejected");
    }

    [Fact]
    public void A_pack_nothing_was_accepted_of_says_so()
    {
        var row = Row(null, Rejected("1.0.0"));

        row.Lead.ShouldBe("Registry: no accepted version");
        row.Version.ShouldBeNull();
        row.Pill.ShouldBe("1.0.0 rejected");
    }

    [Theory]
    [InlineData("1.10.0", true)]
    [InlineData("1.9.0", false)]
    [InlineData("1.8.0", false)]
    [InlineData("2.0.0-beta", false)]
    [InlineData(null, false)]
    public void A_version_higher_than_any_uploaded_is_named_as_not_there(string? own, bool named) =>
        Row(own, Pending("1.9.0"), Accepted("1.2.0")).ToolTip.EndsWith($"\n{own} is not on the registry yet", StringComparison.Ordinal).ShouldBe(named);

    [Fact]
    public void Two_checkouts_of_one_pack_are_one_row_with_the_higher_own_version()
    {
        var registry = new ComfyRegistryStatus([Accepted("1.0.0")]);

        var row = ComfyRegistryRow.Of([Line(registry, version: "1.0.0", path: @"C:\repos\Acme"), Line(registry, "Acme-Pack", "1.1.0", path: @"C:\repos\Acme-next")]).ShouldHaveSingleItem();

        row.Lead.ShouldBe("Registry");
        row.ToolTip.ShouldEndWith("\n1.1.0 is not on the registry yet");
    }

    [Fact]
    public void Two_packs_on_a_tile_carry_their_folders_names()
    {
        var registry = new ComfyRegistryStatus([Accepted("1.0.0")]);

        ComfyRegistryRow.Of([Line(registry, "one", folder: "One"), Line(registry, "two", folder: "Two")]).Select(r => r.Lead).ShouldBe(["One · Registry", "Two · Registry"]);
    }

    [Fact]
    public void A_pack_not_read_or_not_known_has_no_row() =>
        ComfyRegistryRow.Of([Line(null), Line(new ComfyRegistryStatus([]), "other"), new GitLine(null, "main", 0)]).ShouldBeEmpty();

    [Fact]
    public void The_same_lines_again_give_equal_rows()
    {
        var registry = new ComfyRegistryStatus([Accepted("1.0.0")]);

        ComfyRegistryRow.Of([Line(registry)]).ShouldBe(ComfyRegistryRow.Of([Line(registry)]));
    }
}
