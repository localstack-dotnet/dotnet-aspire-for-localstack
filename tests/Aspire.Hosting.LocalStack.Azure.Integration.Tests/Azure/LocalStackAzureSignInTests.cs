using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

/// <summary>Needs <c>LOCALSTACK_AUTH_TOKEN</c>, and <c>/var/run/docker.sock</c> because the emulator starts a container for each storage account.</summary>
[NotInParallel("IntegrationTests")]
public class LocalStackAzureSignInTests
{
    private const string ClosedProxy = "http://127.0.0.1:1";

    [Test]
    public async Task An_Unchanged_App_Waits_For_Storage_And_Writes_A_Blob_On_The_Machine_And_In_A_Container()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        await using var builder = await FlociAzureGoAppTests.CreateAppHostAsync(ct);
        // Docker gives a container the proxy of the developer. The request for a token must not go there.
        builder.AddLocalStackForAzure("localstack-azure").WithBindMount("/var/run/docker.sock", "/var/run/docker.sock").WithEnvironment("HTTP_PROXY", ClosedProxy);
        var storage = builder.AddAzureStorage("storage");
        var blobs = storage.AddBlobs("blobs");

        const string workload = "Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll";
        var output = AzureDockerProcess.LocateWorkloadOutputDirectory();
        string[] apps =
        [
            KeepAwayFromRealAzure(builder.AddExecutable("program", "dotnet", ".", Path.Combine(output, workload)).WithReference(blobs).WaitFor(blobs)),
            KeepAwayFromRealAzure(builder.AddContainer("container", AzureDockerProcess.ContainerDotnetRuntimeImage)
                .WithBindMount(output, "/app", isReadOnly: true).WithArgs("dotnet", $"/app/{workload}").WithReference(blobs).WaitFor(blobs)),
        ];

        try
        {
            await using var host = await builder.BuildAsync(ct);
            await host.StartAsync(ct);

            foreach (var app in apps)
            {
                var ended = await host.ResourceNotifications.WaitForResourceAsync(app, static update => update.Snapshot.ExitCode is not null, ct);
                await Assert.That(ended.Snapshot.ExitCode).IsEqualTo(0).Because(app);
            }
        }
        finally
        {
            if (storage.Resource.Outputs.TryGetValue("name", out var account))
            {
                await LocalStackAzureDiagnosticProbeTests.RemoveSpawnedStorageContainersAsync($"{account}");
            }
        }
    }

    /// <summary>A request that wants to leave the machine ends at a closed port. The exceptions are the ones that the guide names.</summary>
    private static string KeepAwayFromRealAzure<T>(IResourceBuilder<T> app) where T : IResourceWithEnvironment =>
        app.WithEnvironment("HTTPS_PROXY", ClosedProxy).WithEnvironment("HTTP_PROXY", ClosedProxy)
            .WithEnvironment("NO_PROXY", "127.0.0.1,localhost,.localhost.localstack.cloud,.dev.internal").Resource.Name;
}
