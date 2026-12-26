using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;
using Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;
using Aspire.Hosting.Testing;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

/// <summary>Needs <c>LOCALSTACK_AUTH_TOKEN</c>, and <c>/var/run/docker.sock</c> because the emulator starts a container for each storage account.</summary>
[NotInParallel(TestLocks.Emulators)]
[Category("LocalStackAzure")]
public sealed class LocalStackAzureSignInTests
{
    private const string ClosedProxy = "http://127.0.0.1:1";

    [Test]
    public async Task An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container()
    {
        using var timeout = HangGuard.After(TimeSpan.FromMinutes(5));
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
            await RemoveStorageContainersAsync(storage.Resource);
        }
    }

    [Test]
    public async Task The_Commands_Work_With_What_Is_Inside()
    {
        using var timeout = HangGuard.After(TimeSpan.FromMinutes(5));
        await using var builder = await FlociAzureGoAppTests.CreateAppHostAsync(timeout.Token);
        var emulator = builder.AddLocalStackForAzure("azure").WithBindMount("/var/run/docker.sock", "/var/run/docker.sock");
        var storage = builder.AddAzureStorage("storage").Resource;
        try
        {
            await FlociAzureCommandsTests.UseTheCommandsAsync(builder, emulator.Resource, storage, takesAnyName: false, timeout.Token);
        }
        finally
        {
            await RemoveStorageContainersAsync(storage);
        }
    }

    /// <summary>When this fails, look at the answer: a token means that the image can do it now, and <c>LocalStackAzureIdentityForwarder</c> can go.</summary>
    [Test]
    public async Task LocalStack_Gives_Out_No_Token_Under_Its_Own_Name()
    {
        using var timeout = HangGuard.After(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        await using var builder = await FlociAzureGoAppTests.CreateAppHostAsync(ct);
        IAzureEmulatorBackend emulator = builder.AddLocalStackForAzure("azure").Resource;
        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceHealthyAsync("azure", ct);

        using var client = new HttpClient(emulator.CreateLocalArmTransportHandler());
        client.DefaultRequestHeaders.Add("Metadata", "true");
        foreach (var path in new[] { "/msi/token?api-version=2019-08-01", "/metadata/identity/oauth2/token?api-version=2018-02-01" })
        {
            using var answer = await client.GetAsync(new Uri(emulator.GetLocalArmEndpoint(), $"{path}&resource=https://storage.azure.com/"), ct);
            await Assert.That(answer.StatusCode).IsEqualTo(HttpStatusCode.NotFound).Because(path);
        }
    }

    /// <summary>Runs the sample in <c>playground/sqs-to-blob</c> beside each AWS emulator. Its page lists the blobs of the app on the machine and of the one in the container.</summary>
    [Test]
    [Arguments("localstack")]
    [Arguments("floci")]
    public async Task Sqs_Messages_Become_Azure_Blobs_Beside_Each_Aws_Emulator(string awsEmulator)
    {
        using var timeout = HangGuard.After(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        var (builder, project, blobs) = await FlociAzureWithAwsTests.CreateSampleAsync(awsEmulator, "Playground:AzureEmulator=localstack", ct);
        await using var builderLifetime = builder;
        try
        {
            await using var app = await builder.BuildAsync(ct);
            await app.StartAsync(ct);
            var sent = await FlociAzureWithAwsTests.SendToBothAppsAsync(app, awsEmulator, ct);

            await app.ResourceNotifications.WaitForResourceHealthyAsync(project.Resource.Name, ct);
            using var page = app.CreateHttpClient(project.Resource.Name, "http");
            await AzureDockerProcess.WaitUntilAsync(async token =>
            {
                // The app creates the blob container itself, so its page can fail at first.
                using var answer = await page.GetAsync(new Uri("/", UriKind.Relative), token);

                if (!answer.IsSuccessStatusCode)
                {
                    return false;
                }

                var stored = await answer.Content.ReadFromJsonAsync<Dictionary<string, string>>(token);
                return sent.All(stored!.ContainsValue);
            }, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), "the blobs of both apps", ct);
        }
        finally
        {
            await RemoveStorageContainersAsync(blobs.Resource.Parent);
        }
    }

    private static async Task RemoveStorageContainersAsync(AzureStorageResource storage)
    {
        if (!storage.Outputs.TryGetValue("name", out var account))
        {
            return;
        }

        var list = await AzureDockerProcess.RunAsync("docker", ["ps", "-aq", "--filter", $"name={account}"], timeout: TimeSpan.FromSeconds(15));
        foreach (var id in list.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            await DockerCli.RemoveContainerAsync(id);
        }
    }

    /// <summary>
    /// Runs the same app on the machine and in a container. A request that wants to leave the machine ends at a closed port. The exceptions are the ones that the guide names.
    /// </summary>
    internal static string[] AddApps(IDistributedApplicationBuilder builder, params IResourceBuilder<IResourceWithConnectionString>[] services)
    {
        const string workload = "Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll";
        var output = AzureDockerProcess.WorkloadOutputDirectory;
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
