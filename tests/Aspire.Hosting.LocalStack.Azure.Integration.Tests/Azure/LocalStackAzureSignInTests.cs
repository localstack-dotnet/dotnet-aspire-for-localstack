using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;
using Aspire.Hosting.Testing;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

/// <summary>Needs <c>LOCALSTACK_AUTH_TOKEN</c>, and <c>/var/run/docker.sock</c> because the emulator starts a container for each storage account.</summary>
[NotInParallel("IntegrationTests")]
public class LocalStackAzureSignInTests
{
    private const string ClosedProxy = "http://127.0.0.1:1";

    [Test]
    public async Task An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        await using var builder = await FlociAzureGoAppTests.CreateAppHostAsync(ct);
        builder.AddLocalStackForAzure("localstack-azure").WithBindMount("/var/run/docker.sock", "/var/run/docker.sock");
        var storage = builder.AddAzureStorage("storage");
        var vault = builder.AddAzureKeyVault("vault");
        vault.AddSecret("greeting", builder.AddParameter("greeting-text", "from-the-apphost", secret: true));
        var apps = AddApps(builder, storage.AddBlobs("blobs"), storage.AddQueues("queues"), storage.AddTables("tables"), vault);

        try
        {
            await RunToTheEndAsync(builder, apps, ct);
        }
        finally
        {
            if (storage.Resource.Outputs.TryGetValue("name", out var account))
            {
                await LocalStackAzureDiagnosticProbeTests.RemoveSpawnedStorageContainersAsync($"{account}");
            }
        }
    }

    /// <summary>
    /// Runs the same app on the machine and in a container. A request that wants to leave the machine ends at a closed port. The exceptions are the ones that the guide names.
    /// </summary>
    internal static string[] AddApps(IDistributedApplicationBuilder builder, params IResourceBuilder<IResourceWithConnectionString>[] services)
    {
        const string workload = "Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll";
        var output = AzureDockerProcess.LocateWorkloadOutputDirectory();
        return
        [
            Connect(builder.AddExecutable("program", "dotnet", ".", Path.Combine(output, workload))),
            Connect(builder.AddContainer("container", AzureDockerProcess.ContainerDotnetRuntimeImage)
                .WithBindMount(output, "/app", isReadOnly: true).WithArgs("dotnet", $"/app/{workload}")),
        ];

        string Connect<T>(IResourceBuilder<T> app) where T : IResourceWithEnvironment, IResourceWithWaitSupport
        {
            foreach (var service in services)
            {
                app.WithReference(service).WaitFor(service);
            }

            return app.WithEnvironment("HTTPS_PROXY", ClosedProxy).WithEnvironment("HTTP_PROXY", ClosedProxy)
                .WithEnvironment("NO_PROXY", "127.0.0.1,localhost,.localhost.localstack.cloud,.dev.internal").Resource.Name;
        }
    }

    internal static async Task RunToTheEndAsync(IDistributedApplicationTestingBuilder builder, string[] apps, CancellationToken cancellationToken)
    {
        await using var host = await builder.BuildAsync(cancellationToken);
        await host.StartAsync(cancellationToken);
        foreach (var app in apps)
        {
            var ended = await host.ResourceNotifications.WaitForResourceAsync(app, static update => update.Snapshot.ExitCode is not null, cancellationToken);
            await Assert.That(ended.Snapshot.ExitCode).IsEqualTo(0).Because(app);
        }
    }
}
