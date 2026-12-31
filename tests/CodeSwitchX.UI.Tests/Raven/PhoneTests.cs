using System.Net;
using System.Net.Http;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#540: the message on the phone.</summary>
public sealed class PhoneTests
{
    private static readonly Uri Topic = new("https://push.example/harbor-9f2c");
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    private sealed class Server(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public (HttpMethod Method, Uri? To, string Body, string Title)? Got { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Got = (request.Method, request.RequestUri, await request.Content!.ReadAsStringAsync(cancellationToken), string.Join(",", request.Headers.GetValues("Title")));
            return answer();
        }
    }

    private static async Task<(Server Server, string? Said)> SendAsync(Func<HttpResponseMessage> answer)
    {
        var server = new Server(answer);
        using var http = new HttpClient(server);
        return (server, await new NtfyPhone(http).SendAsync(Topic, "Two things wait for you – überall.", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_text_is_posted_to_the_topic()
    {
        var (server, said) = await SendAsync(() => new HttpResponseMessage(HttpStatusCode.OK));

        said.ShouldBeNull();
        server.Got.ShouldBe((HttpMethod.Post, Topic, "Two things wait for you – überall.", "CodeSwitchX"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "The server does not let this address send (403).")]
    [InlineData(HttpStatusCode.Unauthorized, "The server does not let this address send (401).")]
    [InlineData(HttpStatusCode.TooManyRequests, "The server got too many messages for now (429).")]
    [InlineData(HttpStatusCode.Moved, "The server sends this address on to another one (301): use that one, with https if it began with http.")]
    [InlineData(HttpStatusCode.BadGateway, "The server did not take the message (502).")]
    public async Task A_message_it_does_not_take_is_said_to_be_that(HttpStatusCode code, string said) =>
        (await SendAsync(() => new HttpResponseMessage(code))).Said.ShouldBe(said);

    [Fact]
    public async Task A_server_that_is_not_there_or_does_not_answer_is_said_to_be_that()
    {
        (await SendAsync(() => throw new HttpRequestException("push.example:443"))).Said.ShouldBe("The server could not be reached.");
        (await SendAsync(() => throw new TaskCanceledException("timeout"))).Said.ShouldBe("The server did not answer in time.");
    }

    [Fact]
    public async Task What_is_called_off_is_no_failure()
    {
        using var http = new HttpClient(new Server(() => new HttpResponseMessage(HttpStatusCode.OK)));
        await Should.ThrowAsync<OperationCanceledException>(() => new NtfyPhone(http).SendAsync(Topic, "x", new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData("https://ntfy.sh/harbor-9f2c", "https://ntfy.sh/harbor-9f2c")]
    [InlineData("  ntfy.sh/harbor-9f2c/ ", "https://ntfy.sh/harbor-9f2c")]
    [InlineData("http://192.168.1.20:8080/harbor", "http://192.168.1.20:8080/harbor")]
    [InlineData("https://push.example/ntfy/harbor?auth=abc", "https://push.example/ntfy/harbor?auth=abc")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("harbor", null)]
    [InlineData("https://ntfy.sh", null)]
    [InlineData("https://ntfy.sh/", null)]
    [InlineData("ftp://ntfy.sh/harbor", null)]
    [InlineData("file:///c:/harbor", null)]
    [InlineData("https://ntfy.sh/my harbor", null)]
    public void An_address_is_that_of_a_topic(string? written, string? address) => (NtfyPhone.AddressOf(written)?.AbsoluteUri).ShouldBe(address);

    [Fact]
    public void By_itself_it_says_only_how_many()
    {
        WaitingThing docs = new("docs", Now.AddMinutes(-10), null, "Harbor", "Docs pass", WaitingFor.Answer);
        WaitingThing lamp = new("lamp", Now.AddMinutes(-20), null, "Lighthouse", "the lamp", WaitingFor.Failed);

        PhoneWords.Of([docs], names: false, Now).ShouldBe("One thing waits for you.");
        PhoneWords.Of([lamp, docs], names: false, Now).ShouldBe("2 things wait for you.");
        PhoneWords.Of([docs], names: true, Now).ShouldBe("In Harbor, Docs pass waits for your answer, for 10 minutes now.");
        PhoneWords.Of([lamp, docs], names: true, Now).ShouldContain("Lighthouse");
    }
}
