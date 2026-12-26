using System.Reflection;
using Aspire.Hosting.Testing;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

[NotInParallel("IntegrationTests")]
public sealed class FlociAzureGoAppTests
{
    /// <summary>Go's Azure library refuses an identity setting that is present and empty. The other languages take it as missing.</summary>
    [Test]
    public async Task A_Go_App_On_The_Machine_Signs_In()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        await using var builder = await CreateAppHostAsync(ct);
        builder.AddFlociForAzure("floci-azure");
        var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");
        var fixture = typeof(FlociAzureGoAppTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(static attribute => attribute.Key is "GoBlobFixture").Value!;
        var app = builder.AddExecutable("go-app", "go", fixture, "run", ".").WithReference(blobs);

        await using var host = await builder.BuildAsync(ct);
        await host.StartAsync(ct);

        var ended = await host.ResourceNotifications.WaitForResourceAsync(app.Resource.Name, static update => update.Snapshot.ExitCode is not null, ct);
        await Assert.That(ended.Snapshot.ExitCode).IsEqualTo(0);
    }

    internal static Task<IDistributedApplicationTestingBuilder> CreateAppHostAsync(CancellationToken cancellationToken) =>
        DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Azure_Integration_AppHost>(
            new DistributedApplicationTestingBuilderOptions { EnableDashboard = false }, [], cancellationToken);
}
