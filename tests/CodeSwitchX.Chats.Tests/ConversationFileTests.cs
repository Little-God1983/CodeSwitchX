using CodeSwitchX.Core.Sessions;
using System.Text;
using CodeSwitchX.Tests;

namespace CodeSwitchX.Chats.Tests;

/// <summary>A transcript read from its end, page by page, and followed (#516).</summary>
public sealed class ConversationFileTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "csx-conversation-" + Guid.NewGuid().ToString("N") + ".jsonl");

    public void Dispose() => File.Delete(_path);

    private void Write(params IEnumerable<string> lines) => File.WriteAllText(_path, string.Concat(lines.Select(l => l + "\n")));

    private void Append(string text) => File.AppendAllText(_path, text);

    private static string[] Ids(ConversationPage page) => [.. page.Items.Select(i => i.Id)];

    private static IEnumerable<string> Prompts(int from, int count) => Enumerable.Range(from, count).Select(i => Lines.Prompt($"Prompt {i} ü", $"u{i}"));

    [Fact]
    public void Pages_read_backwards_give_every_item_once_and_in_order()
    {
        Write(Prompts(0, 500));
        var file = new ConversationFile(_path, pageBytes: 2_000);

        var page = file.ReadNewest();
        List<string> ids = [.. Ids(page)];
        ids.Count.ShouldBeInRange(30, 200, "a page, not the whole file");
        while (page.HasOlder)
        {
            page = file.ReadOlder();
            ids.InsertRange(0, Ids(page));
        }

        ids.ShouldBe(Enumerable.Range(0, 500).Select(i => $"u{i}"));
        file.ReadOlder().Items.ShouldBeEmpty();
    }

    [Fact]
    public void A_line_longer_than_a_page_is_read_whole()
    {
        Write([Lines.Prompt(new string('x', 50_000), "long"), .. Prompts(0, 2)]);

        var page = new ConversationFile(_path, pageBytes: 1_000).ReadNewest();

        Ids(page).ShouldBe(["long", "u0", "u1"]);
        page.Items[0].ShouldBeOfType<PromptItem>().Text.Length.ShouldBe(50_000);
        page.HasOlder.ShouldBeFalse();
    }

    [Fact]
    public void What_is_appended_comes_once_and_half_a_line_waits_for_its_end()
    {
        Write(Prompts(0, 1));
        var file = new ConversationFile(_path);
        file.ReadNewest();
        var line = Lines.Prompt("Second ü", "u1");

        Append(line[..40]);
        file.ReadNew().Items.ShouldBeEmpty();
        Append(line[40..] + "\n");

        Ids(file.ReadNew()).ShouldBe(["u1"]);
        file.ReadNew().Items.ShouldBeEmpty();
    }

    [Fact]
    public void A_line_not_finished_as_the_file_is_opened_comes_once_it_is()
    {
        Write(Prompts(0, 1));
        var line = Lines.Prompt("Second", "u1");
        Append(line[..40]);
        var file = new ConversationFile(_path);

        Ids(file.ReadNewest()).ShouldBe(["u0"]);
        Append(line[40..] + "\n");

        Ids(file.ReadNew()).ShouldBe(["u1"]);
    }

    [Fact]
    public void A_file_that_was_cut_is_read_anew()
    {
        Write(Prompts(0, 5));
        var file = new ConversationFile(_path);
        file.ReadNewest();

        Write(Prompts(0, 3));
        var page = file.ReadNew();

        page.Reset.ShouldBeTrue();
        Ids(page).ShouldBe(["u0", "u1", "u2"]);
        file.ReadNew().Reset.ShouldBeFalse();
    }

    [Fact]
    public void A_file_written_again_at_another_length_is_read_anew()
    {
        Write(Prompts(0, 5));
        var file = new ConversationFile(_path);
        file.ReadNewest();

        Write([Lines.Prompt("Another", "x"), .. Prompts(1, 5)]);
        var page = file.ReadNew();

        page.Reset.ShouldBeTrue();
        Ids(page).ShouldBe(["x", "u1", "u2", "u3", "u4", "u5"]);
    }

    [Fact]
    public void A_result_finds_its_step_in_an_older_page()
    {
        Write([Lines.Bash("t1", "build"), .. Prompts(0, 100), Lines.Result("t1", "ok"), .. Prompts(100, 40)]);
        var file = new ConversationFile(_path, pageBytes: 2_000);
        var page = file.ReadNewest();
        page.Items.ShouldNotContain(i => i is StepItem);

        while (page.HasOlder)
        {
            page = file.ReadOlder();
        }

        page.Items[0].ShouldBeOfType<StepItem>().State.ShouldBe(StepState.Done);
    }

    [Fact]
    public void A_step_that_runs_as_the_file_is_opened_is_given_again_when_it_is_done()
    {
        Write(Lines.Bash("t1", "build"));
        var file = new ConversationFile(_path);
        file.ReadNewest().Items.ShouldHaveSingleItem().ShouldBeOfType<StepItem>().State.ShouldBe(StepState.Running);

        Append(Lines.Result("t1", "ok") + "\n");

        file.ReadNew().Items.ShouldHaveSingleItem().ShouldBeOfType<StepItem>().State.ShouldBe(StepState.Done);
    }

    [Fact]
    public void Within_a_page_a_step_comes_once_with_its_result()
    {
        Write(Lines.Bash("t1", "build"), Lines.Answer("Wait"), Lines.Result("t1", "ok"));

        new ConversationFile(_path).ReadNewest().Items.Select(i => i.GetType()).ShouldBe([typeof(StepItem), typeof(AnswerItem)]);
    }

    [Fact]
    public void A_file_that_is_not_there_yet_is_empty_and_read_once_it_is()
    {
        var file = new ConversationFile(_path);
        file.ReadNewest().ShouldSatisfyAllConditions(p => p.Items.ShouldBeEmpty(), p => p.HasOlder.ShouldBeFalse());
        file.ReadNew().Items.ShouldBeEmpty();

        Write(Prompts(0, 2));

        Ids(file.ReadNew()).ShouldBe(["u0", "u1"]);
    }

    [Fact]
    public void It_is_read_while_Claude_Code_has_it_open_to_write()
    {
        Write(Prompts(0, 1));
        using var writer = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var file = new ConversationFile(_path);
        file.ReadNewest();

        writer.Write(Encoding.UTF8.GetBytes(Lines.Prompt("More", "u1") + "\n"));
        writer.Flush();

        Ids(file.ReadNew()).ShouldBe(["u1"]);
    }

    /// <summary>A chat just opened has no transcript until its first prompt, and nobody knows its folder before.</summary>
    [Fact]
    public void A_file_not_there_yet_is_looked_for_until_it_is()
    {
        string? found = null;
        var file = new ConversationFile(() => found);
        file.ReadNewest().Items.ShouldBeEmpty();
        file.ReadNew().Items.ShouldBeEmpty();
        file.ReadOlder().Items.ShouldBeEmpty();

        var path = Path.Combine(Path.GetTempPath(), "csx-late-" + Guid.NewGuid().ToString("N") + ".jsonl");
        File.WriteAllLines(path, [Lines.Prompt("Hello")]);
        try
        {
            found = path;
            file.ReadNew().Items.ShouldHaveSingleItem();

            found = null;
            File.AppendAllLines(path, [Lines.Answer("Hi")]);
            file.ReadNew().Items.ShouldHaveSingleItem("once found, it is not looked for again");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>#517: as far back as somebody needs it, in one piece.</summary>
    [Fact]
    public void Read_back_it_goes_page_before_page_until_it_is_enough()
    {
        Write(Prompts(0, 400));
        ConversationFile Few() => new(_path, pageBytes: 8 * 1024);
        var first = Few().ReadNewest();

        var once = Few().ReadBack(5, _ => true, TestContext.Current.CancellationToken);
        var some = Few().ReadBack(5, p => p.Items.Count > first.Items.Count, TestContext.Current.CancellationToken);
        var most = Few().ReadBack(3, _ => false, TestContext.Current.CancellationToken);
        var all = Few().ReadBack(1000, _ => false, TestContext.Current.CancellationToken);

        Ids(once).ShouldBe(Ids(first));
        some.Items.Count.ShouldBeInRange(first.Items.Count + 1, 399);
        some.HasOlder.ShouldBeTrue();
        most.HasOlder.ShouldBeTrue("three pages and no more");
        most.Items.Count.ShouldBeGreaterThan(some.Items.Count);
        Ids(all).ShouldBe(Enumerable.Range(0, 400).Select(i => "u" + i), "in the order of the conversation, each once");
        all.HasOlder.ShouldBeFalse();
    }

    public static TheoryData<int> PageSizes => [.. Enumerable.Range(0, 60).Select(i => 3_000 + (i * 97))];

    /// <summary>The older pages are read before the newest are: what comes before the ping there says nothing of the lines after it.</summary>
    [Theory]
    [MemberData(nameof(PageSizes))] // a page may begin anywhere, also between the ping and its answer
    public void The_answer_to_a_ping_is_left_out_of_every_page_it_stands_in(int pageBytes)
    {
        Write([.. Prompts(0, 60), Lines.FromOther(KeepAlive.Text, id: "ping1"), Lines.Answer("ok", "ok1"), .. Prompts(60, 60), Lines.Answer("ok", "real"),
            Lines.FromOther(KeepAlive.Text, id: "ping2")]);
        var file = new ConversationFile(_path, pageBytes);

        var all = file.ReadBack(1000, _ => false, TestContext.Current.CancellationToken);
        File.AppendAllText(_path, Lines.Answer("ok", "ok2") + "\n");

        all.Items.OfType<AnswerItem>().Select(i => i.Id).ShouldBe(["real#0"]);
        all.Items.Count.ShouldBe(121, "and nothing else is");
        file.ReadNew().Items.ShouldBeEmpty("the ping before it was read last");
    }

    /// <summary>A message is taken back while the file is read: "nothing before that" would be said of a chat that has hours before it.</summary>
    [Fact]
    public void Written_anew_while_it_is_read_back_it_is_read_from_its_end_again()
    {
        Write(Prompts(0, 400));
        var looks = 0;

        var all = new ConversationFile(_path, pageBytes: 8 * 1024).ReadBack(1000, _ =>
        {
            if (++looks == 2)
            {
                File.WriteAllLines(_path, Prompts(0, 300));
            }

            return false;
        }, TestContext.Current.CancellationToken);

        Ids(all).ShouldBe(Enumerable.Range(0, 300).Select(i => "u" + i));
        all.HasOlder.ShouldBeFalse();
    }
}
