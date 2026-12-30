using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Mcp;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;
using NSubstitute;

namespace CodeSwitchX.Ingest.Tests.Mcp;

/// <summary>The tool that reads the reports (#537), on a Wednesday, 30 December.</summary>
public sealed class ReportToolsTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 18, 0, 0, TimeSpan.Zero));
    private readonly FakeYard _yard = new();
    private readonly IDayReports _reports = Substitute.For<IDayReports>();

    public ReportToolsTests()
    {
        _yard.Workspaces.Clear();
        _yard.Workspaces.Add(new(Guid.NewGuid(), "Harbor", "Apps", @"C:\repo\Harbor", [], [], Number: 1));
        _yard.Workspaces.Add(new(Guid.NewGuid(), "Marina", "Apps", @"C:\repo\Marina", [], [], Number: 2));
        _reports.All.Returns(
        [
            new DayReport(ReportSpan.Week, new(2026, 12, 21), [new("Harbor", "The pages went online.", "", ""), new("Old Pier", "The lamps were lit.", "", "")], 0, default),
            new DayReport(ReportSpan.Day, new(2026, 12, 28), [new("Harbor", "The banner hangs.", "", ""), new("Marina", "The jetty is green.", "", "")], 4, default),
        ]);
    }

    private Task<string> ReadAsync(string? when = null, string? project = null) => new ReportTools(_reports, _yard, _time).ReadReports(when, project, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Without_anything_said_it_is_this_week()
    {
        var said = await ReadAsync();

        said.ShouldBe($"{DayWords.WhatItIs}\nMonday 28 December:\nHarbor: The banner hangs.\nMarina: The jetty is green.");
    }

    [Theory]
    [InlineData("the harbor", "The pages went online.")]
    [InlineData("old pier", "The lamps were lit.")] // left the Yard
    public async Task One_project_of_a_time(string project, string expected)
    {
        var said = await ReadAsync("last week", project);

        said.ShouldContain(expected);
        said.Split('\n').Length.ShouldBe(3);
    }

    [Fact]
    public async Task Nothing_found_says_so_and_how_far_back_they_go() =>
        (await ReadAsync("2026-11", "marina")).ShouldBe("No report has anything of that time and project. The reports go back to Monday 21 December 2026. What was done since the last one, recall has.");

    [Fact]
    public async Task Before_the_first_one_it_says_that_there_is_none()
    {
        _reports.All.Returns([]);

        (await ReadAsync()).ShouldStartWith("No report is written yet");
    }

    [Fact]
    public async Task Reports_that_could_not_be_read_are_not_called_none()
    {
        _reports.All.Returns([]);
        _reports.IsUnread.Returns(true);

        (await ReadAsync()).ShouldStartWith("The reports could not be read");
    }

    [Fact]
    public async Task A_time_it_does_not_know_names_the_ways_to_say_one() =>
        (await Should.ThrowAsync<McpException>(() => ReadAsync("the other day"))).Message.ShouldContain("\"last week\"");

    /// <summary>The record has the chats' work under the tile's name, and what was decided in the talk under the name the user said (as recall knows, #536).</summary>
    [Theory]
    [InlineData("lantern")]
    [InlineData("Z-Lantern")]
    public async Task A_project_is_all_that_is_of_it_by_either_name(string said)
    {
        _yard.Workspaces.Add(new(Guid.NewGuid(), "Z-Lantern", "Apps", @"C:\repo\Z-Lantern", [], [], Number: 3));
        _reports.All.Returns([new DayReport(ReportSpan.Day, new(2026, 12, 29), [new("Z-Lantern", "The lamp was mended.", "", ""), new("Lantern", "", "The lamp stays green.", "")], 2, default)]);

        var answer = await ReadAsync("yesterday", said);

        answer.ShouldContain("The lamp was mended.");
        answer.ShouldContain("The lamp stays green.");
    }

    /// <summary>On Saturday nothing was done, or the user deleted it: what is told is the whole week's, and that has to be said.</summary>
    [Fact]
    public async Task A_day_without_a_report_that_is_told_by_its_week_says_so()
    {
        _reports.All.Returns([
            new DayReport(ReportSpan.Week, new(2026, 12, 21), [new("Harbor", "The pages went online.", "", "")], 0, default),
            new DayReport(ReportSpan.Day, new(2026, 12, 22), [new("Harbor", "The pages went online.", "", "")], 4, default)]);

        (await ReadAsync("saturday")).ShouldContain("Saturday 26 December");
    }

    /// <summary>Harbor left the Yard; HarborPilot is another project.</summary>
    [Fact]
    public async Task What_was_done_in_a_project_that_left_is_not_told_as_another_ones()
    {
        _yard.Workspaces.Clear();
        _yard.Workspaces.Add(new(Guid.NewGuid(), "HarborPilot", "Apps", @"C:\repo\HarborPilot", [], [], Number: 1));
        _reports.All.Returns([new DayReport(ReportSpan.Day, new(2026, 12, 29), [new("Harbor", "The lamp was mended.", "", ""), new("harbor pilot", "", "The pilot goes first.", "")], 2, default)]);

        var answer = await ReadAsync("yesterday", "HarborPilot");

        answer.ShouldNotContain("The lamp was mended.");
        answer.ShouldContain("The pilot goes first.");
    }
}
