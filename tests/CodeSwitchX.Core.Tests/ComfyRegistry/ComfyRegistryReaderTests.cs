using System.Net;
using CodeSwitchX.Core.ComfyRegistry;

namespace CodeSwitchX.Core.Tests.ComfyRegistry;

public class ComfyRegistryReaderTests
{
    private sealed class Answering(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task The_versions_are_asked_for_with_their_reasons()
    {
        using var handler = new Answering(HttpStatusCode.OK, "[]");
        using var http = new HttpClient(handler);

        var status = await new ComfyRegistryReader(http).ReadAsync("acme-pack", TestContext.Current.CancellationToken);

        status.ShouldNotBeNull().Versions.ShouldBeEmpty();
        handler.Asked!.AbsoluteUri.ShouldBe("https://api.comfy.org/nodes/acme-pack/versions?include_status_reason=true");
    }

    [Fact]
    public async Task An_error_of_the_registry_is_no_answer()
    {
        using var handler = new Answering(HttpStatusCode.BadGateway, "[]");
        using var http = new HttpClient(handler);

        await Should.ThrowAsync<HttpRequestException>(() => new ComfyRegistryReader(http).ReadAsync("acme-pack", TestContext.Current.CancellationToken));
    }
}
