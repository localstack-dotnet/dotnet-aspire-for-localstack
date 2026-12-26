namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

[NotInParallel("IntegrationTests")]
public sealed class FlociAzureSearchTests
{
    /// <summary>AI Search gives out a public address inside a connection string. A full-text search is not covered, because Floci needs the Docker socket for it.</summary>
    [Test]
    public async Task An_Unchanged_App_Writes_And_Reads_A_Search_Document_On_The_Machine_And_In_A_Container()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await using var builder = await FlociAzureGoAppTests.CreateAppHostAsync(timeout.Token);
        builder.AddFlociForAzure("floci-azure");
        var apps = LocalStackAzureSignInTests.AddApps(builder, builder.AddAzureSearch("search"));

        await LocalStackAzureSignInTests.RunToTheEndAsync(builder, apps, timeout.Token);
    }
}
