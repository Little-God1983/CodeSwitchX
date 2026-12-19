using CodeSwitchX.Core.ComfyRegistry;

namespace CodeSwitchX.Core.Tests.ComfyRegistry;

public class ComfyRegistryStatusTests
{
    /// <summary>An entry as the registry gives it, with the fields nobody reads left out but for two.</summary>
    private static string Entry(string version, string status, string createdAt, string? reason = null) =>
        $$"""{"version":"{{version}}","status":"NodeVersionStatus{{status}}","createdAt":"{{createdAt}}","deprecated":false,"dependencies":["pillow>=10.3.0"],"status_reason":{{System.Text.Json.JsonSerializer.Serialize(reason ?? string.Empty)}}}""";

    private static ComfyRegistryStatus Read(params string[] entries) => ComfyRegistryStatus.Parse($"[{string.Join(',', entries)}]").ShouldNotBeNull();

    [Fact]
    public void The_versions_come_newest_first_in_the_users_words()
    {
        var status = Read(
            Entry("1.14.0", "Active", "2026-10-24T19:12:11.823029Z", "Passed automated checks"),
            Entry("1.15.0", "Flagged", "2026-12-01T15:36:54.618828Z", """{"message": "policy-v0.10: rce-remote-code", "by": "someone", "statusHistory": []}"""),
            Entry("1.17.0", "Pending", "2026-12-16T22:02:36Z"),
            Entry("1.16.0", "Pending", "2026-12-14T22:07:36.851584Z"));

        status.Versions.ShouldBe(
        [
            new ComfyPackVersion("1.17.0", ComfyReview.Pending, "pending"),
            new ComfyPackVersion("1.16.0", ComfyReview.Pending, "pending"),
            new ComfyPackVersion("1.15.0", ComfyReview.Rejected, "rejected", "policy-v0.10: rce-remote-code"),
            new ComfyPackVersion("1.14.0", ComfyReview.Accepted, "accepted"),
        ]);
        status.Newest!.Version.ShouldBe("1.17.0");
        status.Accepted!.Version.ShouldBe("1.14.0");
    }

    [Fact]
    public void A_deleted_version_is_left_out_and_an_unknown_status_keeps_its_name()
    {
        var status = Read(Entry("3.0.0", "Deleted", "2026-03-03T00:00:00Z"), Entry("2.0.0", "Banned", "2026-02-02T00:00:00Z", "Not allowed"));

        status.Versions.ShouldBe([new ComfyPackVersion("2.0.0", ComfyReview.Other, "banned", "Not allowed")]);
        status.Accepted.ShouldBeNull();
    }

    [Theory]
    [InlineData("A plain\n text", "A plain text")]
    [InlineData("", null)]
    [InlineData("{\"by\": \"someone\"}", null)]
    [InlineData("{ torn", null)]
    [InlineData("[ {\"admin_tags\": []} ]", null)]
    [InlineData("{\"message\": \"[\\n {\\\"admin_tags\\\": []} ]\"}", null)]
    public void A_rejection_gives_its_reason_where_a_person_can_read_it(string reason, string? shown) =>
        Read(Entry("1.0.0", "Flagged", "2026-01-01T00:00:00Z", reason)).Newest!.Reason.ShouldBe(shown);

    [Fact]
    public void A_long_reason_is_cut() =>
        Read(Entry("1.0.0", "Flagged", "2026-01-01T00:00:00Z", new string('x', 500))).Newest!.Reason!.Length.ShouldBe(120);

    [Fact]
    public void A_pack_the_registry_does_not_know_has_no_versions()
    {
        var status = Read();

        status.Newest.ShouldBeNull();
        status.Accepted.ShouldBeNull();
    }

    [Theory]
    [InlineData("""{"error":"","message":"Node not found"}""")]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("null")]
    [InlineData("")]
    public void An_answer_that_is_no_list_is_no_status(string json) => ComfyRegistryStatus.Parse(json).ShouldBeNull();

    [Fact]
    public void An_entry_without_a_version_or_a_status_is_passed_over() =>
        ComfyRegistryStatus.Parse("""[1, {"version":"1.0.0"}, {"status":"NodeVersionStatusActive"}]""").ShouldNotBeNull().Versions.ShouldBeEmpty();
}
