using System.Globalization;
using global::LocalStack.Tools;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class DockerHubReleaseDriftTests
{
    [Test]
    [Arguments(HttpStatusCode.PartialContent, 1)]
    [Arguments(HttpStatusCode.PartialContent, 2)]
    [Arguments(HttpStatusCode.ServiceUnavailable, 2)]
    public async Task Rejects_Any_Page_That_Is_Not_Http_200(HttpStatusCode status, int failingPage)
    {
        using var handler = new TagPageHandler(failingPage == 1 ? [status] : [HttpStatusCode.OK, status]);
        using var client = new HttpClient(handler);
        using var output = new StringWriter();

        await Assert.That(() => DockerHubReleaseDrift.CheckAsync(client, output, CancellationToken.None))
            .ThrowsExactly<InvalidDataException>();
        await Assert.That(handler.RequestedQueries).Count().IsEqualTo(failingPage);
        await Assert.That(output.ToString()).IsEmpty();
    }

    [Test]
    public async Task Includes_Releases_From_A_Successful_Second_Page()
    {
        using var handler = new TagPageHandler([HttpStatusCode.OK, HttpStatusCode.OK]);
        using var client = new HttpClient(handler);
        using var output = new StringWriter();

        await Assert.That(await DockerHubReleaseDrift.CheckAsync(client, output, CancellationToken.None)).IsEqualTo(0);
        await Assert.That(handler.RequestedQueries).IsEquivalentTo(["?page_size=100&page=1", "?page_size=100&page=2"]);
        await Assert.That(output.ToString()).Contains($"LocalStack {TagPageHandler.NewerTag} is newer");
    }

    [Test]
    public async Task Orders_Date_Releases_Numerically_And_Rejects_Aliases_And_Suffixes()
    {
        var newest = DockerHubReleaseDrift.SelectNewestRelease(
            ["latest", "stable", "4.12.7", "2027.1.1-arm64", "2027.1.1-rc1", "2027.13.1",
             "2026.12", "2026.12.1.2", "2026.9.12", "2026.10.2", "2026.10.11"]);

        await Assert.That(newest).IsEqualTo("2026.10.11");
    }

    [Test]
    [Arguments("latest")]
    [Arguments("stable")]
    [Arguments("4.12.7")]
    [Arguments("2027.1.1-amd64")]
    public async Task A_Non_Release_Tag_Yields_No_Candidate(string tag)
    {
        var newest = DockerHubReleaseDrift.SelectNewestRelease([tag]);

        await Assert.That(newest).IsNull();
    }

    private sealed class TagPageHandler(HttpStatusCode[] statuses) : HttpMessageHandler
    {
        internal static string NewerTag { get; } = string.Create(CultureInfo.InvariantCulture,
            $"{Version.Parse(LocalStackContainerImageTags.Tag).Major + 1}.1.1");

        internal List<string> RequestedQueries { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var index = RequestedQueries.Count;
            RequestedQueries.Add(request.RequestUri?.Query ?? "");
            var next = index + 1 < statuses.Length ? "\"https://ignored.example/next\"" : "null";
            var tag = index == 0 ? LocalStackContainerImageTags.Tag : NewerTag;
            return Task.FromResult(new HttpResponseMessage(statuses[index])
            {
                Content = new StringContent($$"""{"results":[{"name":"{{tag}}"}],"next":{{next}}}"""),
            });
        }
    }
}
