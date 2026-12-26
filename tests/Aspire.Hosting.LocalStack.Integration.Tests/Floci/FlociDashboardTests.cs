using System.Text;

namespace Aspire.Hosting.LocalStack.Integration.Tests.Floci;

[NotInParallel(TestLocks.Emulators)]
public sealed class FlociDashboardTests
{
    private const string ClosedProxy = "http://127.0.0.1:1";
    private const string PageDigest = "43afa6d3b51a87834afc515d96aebaa7f8ac145698d0c0224351d7a68b7cb43d";

    /// <summary>Runs both examples of "In the Dashboard" in the guide: a shell creates a queue, and Floci's page shows it.</summary>
    [Test]
    [Timeout(300_000)]
    public async Task Floci_Page_Shows_What_The_Shell_Created_And_Agents_Can_Only_Read(CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
            ["--environment=Testing", "DcpPublisher:EnableDashboard=false"], cancellationToken);
        var floci = builder.AddFlociForAws("floci");
        builder.AddContainer("floci-ui", "floci/floci-ui", "0.12.0").WithImageSHA256(PageDigest)
            .WithHttpEndpoint(targetPort: 4500)
            .WithHttpHealthCheck("/")
            .WithReference(floci)
            .WithEnvironment("FLOCI_ENDPOINT", floci.GetEndpoint("http"))
            .WithEnvironment("FLOCI_MCP_READ_ONLY", "true")
            .WithEnvironment("HTTPS_PROXY", ClosedProxy);
        // Real AWS is HTTPS. An old AWS CLI that ignores the emulator ends at the closed proxy.
        var shell = builder.AddExecutable("aws-shell", "bash", ".", "-c", "aws sqs create-queue --queue-name from-the-shell --no-cli-pager")
            .WithEnvironment("TERM", "xterm-256color").WithEnvironment("HTTPS_PROXY", ClosedProxy)
            .WithTerminal().WaitFor(floci);

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        var ended = await app.ResourceNotifications.WaitForResourceAsync(shell.Resource.Name,
            static update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text, StringComparer.Ordinal), cancellationToken);
        await Assert.That(ended.Snapshot.ExitCode).IsEqualTo(0);

        await app.ResourceNotifications.WaitForResourceHealthyAsync("floci-ui", cancellationToken);
        using var page = app.CreateHttpClient("floci-ui", "http");
        var resources = await AskAsync(page, "tools/call", """{"name":"list_resources","arguments":{"cloud":"aws","service":"messaging"}}""", cancellationToken);
        await Assert.That(resources)
            .Contains("from-the-shell");
        var tools = await AskAsync(page, "tools/list", "{}", cancellationToken);
        await Assert.That(tools)
            .Contains("list_resources").And.DoesNotContain("delete_resource");
    }

    /// <summary>The page has one address for agents, and it answers with the same data that the page shows.</summary>
    private static async Task<string> AskAsync(HttpClient page, string method, string parameters, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp");
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Content = new StringContent($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{parameters}}}""", Encoding.UTF8, "application/json");
        using var response = await page.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
