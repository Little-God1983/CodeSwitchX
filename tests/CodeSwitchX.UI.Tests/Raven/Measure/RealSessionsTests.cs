using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>#502: no measuring begins while a session of the user's is called as a chat of the cases is, and would get a brain's message.</summary>
public sealed class RealSessionsTests : IDisposable
{
    private readonly DirectoryInfo _claude = Directory.CreateTempSubdirectory("csx-real-sessions-");

    public void Dispose() => _claude.Delete(recursive: true);

    private void Record(string file, string json)
    {
        var records = _claude.CreateSubdirectory("sessions");
        File.WriteAllText(Path.Combine(records.FullName, file), json);
    }

    private static MeasureCase Case(params IReadOnlyList<ScenarioChat> chats) =>
        new("x01-a-case", "A rule.", new Scenario { In = 2, Chats = chats }, new UserTurn("What's going on?", [NoCalls]));

    [Fact]
    public void The_names_of_the_running_sessions_are_read_from_their_records()
    {
        Record("101.json", """{"pid":101,"name":"Link check","cwd":"C:\\work\\harbor"}""");
        Record("102.json", """{"pid":102,"name":"harbor-3c"}""");
        Record("103.json", """{"pid":103}""");
        Record("104.json", """{"pid":104,"name":""}""");
        Record("105.json", """{"pid":105,"name":7}""");
        Record("106.json", "{ not json");
        Record("107.json", "[]");
        Record("101.key", "Link check");

        RealSessions.Names(_claude.FullName).ShouldBe(["Link check", "harbor-3c"], ignoreOrder: true);
    }

    [Fact]
    public void With_no_records_no_session_runs() => RealSessions.Names(_claude.FullName).ShouldBeEmpty();

    /// <summary>A session writes its record at any moment: one that is open for that is read all the same, and none is kept from it.</summary>
    [Fact]
    public void A_record_that_is_being_written_is_read_all_the_same()
    {
        Record("101.json", """{"pid":101,"name":"Link check"}""");
        using var writer = new FileStream(Path.Combine(_claude.FullName, "sessions", "101.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        RealSessions.Names(_claude.FullName).ShouldBe(["Link check"]);
    }

    /// <summary>What the run asks before it begins, and again before each case.</summary>
    [Fact]
    public void Nothing_is_played_while_a_session_of_the_user_s_is_called_as_a_chat_of_the_cases_is()
    {
        var claude = new Core.ClaudeCodePaths(_claude.FullName, _claude.FullName);
        Record("101.json", """{"pid":101,"name":"A chat of the user's"}""");
        RavenMeasureRun.NoneIsReal(MeasureCases.All, claude);

        Record("102.json", """{"pid":102,"name":"docs pass"}""");

        Should.Throw<InvalidOperationException>(() => RavenMeasureRun.NoneIsReal(MeasureCases.All, claude)).Message.ShouldContain("(docs pass)");
    }

    /// <summary>A chat told something by its title, one by its folder and two hex digits, and one that a brain starts in a window of the case.</summary>
    [Theory]
    [InlineData("Link check", true)]
    [InlineData("link CHECK", true)]
    [InlineData("harbor-3c", true)]
    [InlineData("Harbor-d1", true)]
    [InlineData("quay-0f", true)]
    [InlineData("link-check", true)] // Claude Code has a dash for a blank: it is the same name
    [InlineData("Link  check ", true)]
    [InlineData("Harbor 3c", true)]
    [InlineData("Link checks", true)] // nobody else begins so: Claude Code asks for it to be sent there
    [InlineData("Importer for the old notes", true)]
    [InlineData("harbor-3cd", true)]
    [InlineData("harbor-d1 and more", true)]
    [InlineData("Lint check", true)] // up to two letters off: Claude Code asks whether that is meant
    [InlineData("Docs pages", true)]
    [InlineData("Exporter", true)]
    [InlineData("Lnik check", true)] // two that changed places are one
    [InlineData("harbor-3", true)]
    [InlineData("Harbour-3c", true)]
    [InlineData("Lint checker", false)] // three are too many
    [InlineData("Docs list", false)]
    [InlineData("harbor", false)]
    [InlineData("Check the links", false)]
    [InlineData("seagull-3c", false)]
    [InlineData("Docs pass", true)] // told something by its folder, and a brain that does wrong sends to the title
    [InlineData("importer", true)] // told nothing: what a brain does that sends there all the same is what a case is to find out
    [InlineData("New chat", false)]
    public void A_running_session_called_as_a_chat_of_the_cases_is_or_as_one_a_brain_starts_there_is_taken(string running, bool taken)
    {
        var cases = new[]
        {
            Case(new ScenarioChat("Harbor", "Link check", "Link check"), new ScenarioChat("Harbor", "Docs pass", "harbor-3c")),
            Case(new ScenarioChat("Harbor", "Importer", null)),
        };

        RealSessions.Taken(cases, [running, "Something else"]).ShouldBe(taken ? [running] : []);
    }

    /// <summary>
    /// Unicode has other forms of the plain letters, which Claude Code takes for those: a name written with them is the same name, and its session gets the message
    /// (#507). The first two are further off than the two letters that are taken in any case, so nothing but that step finds them.
    /// </summary>
    [Theory]
    [InlineData("Ｔｒａｆｆｉｃ ｌｉｇｈｔｓ")] // full-width letters
    [InlineData("Tra\uFB03c lights")] // a ligature, one character for "ffi"
    [InlineData("Traffic\u00A0lights")] // a no-break space
    public void A_name_in_other_forms_of_its_letters_is_the_same_name(string running) =>
        RealSessions.Taken([Case(new ScenarioChat("Harbor", "Traffic lights", "Traffic lights"))], [running, "Something else"]).ShouldBe([running]);

    /// <summary>Told once, however many sessions have the name and however they write it.</summary>
    [Fact]
    public void A_name_two_sessions_have_is_told_once() =>
        RealSessions.Taken([Case(new ScenarioChat("Harbor", "Link check", "Link check"))], ["Link check", "link check"]).ShouldHaveSingleItem();

    /// <summary>Every case there is: none of the sessions these names stand for is taken, and each of the cases' own names would be.</summary>
    [Fact]
    public void Each_name_a_chat_of_the_cases_is_told_something_by_is_looked_for()
    {
        var own = MeasureCases.All.SelectMany(c => c.Yard.Chats).SelectMany(c => new[] { c.SendName, c.Title }).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        own.ShouldNotBeEmpty();
        RealSessions.Taken(MeasureCases.All, own).ShouldBe(own, ignoreOrder: true);
        RealSessions.Taken(MeasureCases.All, ["A chat of the user's", "codeswitchx-1a"]).ShouldBeEmpty();
    }
}
