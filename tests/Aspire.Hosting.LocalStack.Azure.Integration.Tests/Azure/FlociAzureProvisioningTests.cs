using System.Collections.Concurrent;
using System.Reflection;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

/// <summary>
/// End-to-end Floci Azure provisioning tests exercising Aspire 17.0's stock provisioner reuse path,
/// wired health check isolation, the identity of the current provisioning task, rejection and restart, and
/// host and container output translation without <c>EmulatorResourceAnnotation</c> or manual provisioning stubs.
/// </summary>
public sealed class FlociAzureProvisioningTests
{
    [Test]
    public async Task Current_Provisioning_Task_Releases_Both_Workloads()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;

        var flociName = $"floci-task-{Guid.NewGuid():N}"[..16];
        var workloadProjectPath = typeof(FlociAzureProvisioningTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(static attr => string.Equals(attr.Key, "WorkloadProjectPath", StringComparison.Ordinal))
            .Value!;
        var workloadDir = AzureDockerProcess.WorkloadOutputDirectory;
        var expectedHostHash = ComputeExpectedPayloadHash("both-host-seed");

        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Azure_Integration_AppHost>(
            new DistributedApplicationTestingBuilderOptions { EnableDashboard = false },
            [],
            ct);

        var containerLogs = new ConcurrentQueue<(LogLevel Level, string Category, string Message)>();
        builder.Services.AddLogging(logging => logging.AddProvider(new CapturingLoggerProvider(containerLogs)));

        var floci = builder.AddFlociForAzure(flociName);
        var storage = builder.AddAzureStorage("storage");
        var blobs = storage.AddBlobs("blobs");

        // Control: an earlier completed task with a stale output must not release the workloads before provisioning starts.
        var earlierTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        earlierTcs.TrySetResult();
        storage.Resource.Outputs["blobEndpoint"] = "https://stale-before-start.invalid/";
        storage.Resource.ProvisioningTaskCompletionSource = earlierTcs;

        var hostWorkload = builder.AddDotnetProject("host-workload", workloadProjectPath, static options => options.ExcludeLaunchProfile = true)
            .WithArgs("--container", "both-box", "--write-blob", "from-host.bin", "--payload-seed", "both-host-seed")
            .WithEnvironment("AZURE_CLIENT_SECRET", "competing-dcp-host-secret")
            .WithReference(blobs);

        builder.AddContainer("container-workload", AzureDockerProcess.ContainerDotnetRuntimeImage)
            .WithBindMount(workloadDir, "/app", isReadOnly: true)
            .WithContainerRuntimeArgs("--user", "65532:65532") // Many images do not run as root, and the app must be able to read the certificate.
            .WithArgs(
                "dotnet", "/app/Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll",
                "--container", "both-box", "--write-blob", "from-container.bin",
                "--payload-seed", "both-container-seed", "--cross-read-blob", "from-host.bin")
            .WithReference(blobs)
            .WaitForCompletion(hostWorkload);

        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);

        await AssertWorkloadFinishedCleanlyAsync(app.ResourceNotifications, "host-workload", KnownResourceStates.Finished, ct);
        await AssertWorkloadFinishedCleanlyAsync(app.ResourceNotifications, "container-workload", KnownResourceStates.Exited, ct);

        var summaryLine = containerLogs
            .Where(static entry => entry.Category.EndsWith(".container-workload", StringComparison.Ordinal)
                && entry.Message.Contains("\"crossReadHash\"", StringComparison.Ordinal))
            .Select(static entry => entry.Message)
            .LastOrDefault();
        await Assert.That(summaryLine).IsNotNull();

        await AssertCurrentTaskOutputsAndHealthAsync(
            app.Services, floci.Resource, storage.Resource, blobs.Resource, earlierTcs, flociName, summaryLine!, expectedHostHash, ct);
    }

    [Test]
    [NotInParallel("ProcessExitCode")]
    public async Task Rejected_Deployment_Never_Releases_A_Successful_Output_And_Recovers_Fresh_After_Restart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var previousExitCode = Environment.ExitCode;
        var tempDir = Directory.CreateTempSubdirectory("floci-az-rejected-");

        try
        {
            Environment.ExitCode = 0;

            var invalidBicepPath = Path.Combine(tempDir.FullName, "bad.bicep");
            await File.WriteAllTextAsync(invalidBicepPath, "param storageName string\nresource broken 'Invalid/Type@2020-01-01' = {", ct);

            var firstRunAccountName = await RunLateRejectionScenarioAsync(invalidBicepPath, ct);

            Environment.ExitCode = 0;
            await VerifyFreshDeploymentAfterRestartAsync(firstRunAccountName, ct);
        }
        finally
        {
            Environment.ExitCode = previousExitCode;
            tempDir.Delete(recursive: true);
        }
    }

    private static async Task AssertCurrentTaskOutputsAndHealthAsync(
        IServiceProvider services,
        FlociAzureResource floci,
        AzureStorageResource storage,
        AzureBlobStorageResource blobs,
        TaskCompletionSource earlierTcs,
        string flociName,
        string summaryLine,
        string expectedHostHash,
        CancellationToken ct)
    {
        var currentTcs = storage.ProvisioningTaskCompletionSource;
        await Assert.That(currentTcs).IsNotNull();
        await Assert.That(ReferenceEquals(earlierTcs, currentTcs)).IsFalse();
        await Assert.That(ReferenceEquals(earlierTcs.Task, currentTcs.Task)).IsFalse();
        await Assert.That(currentTcs.Task.IsCompletedSuccessfully).IsTrue();

        var hostPort = floci.PrimaryEndpoint.Port;
        var accountName = storage.Outputs["name"]?.ToString();
        await Assert.That(accountName).IsNotNull().And.IsNotEmpty();
        await Assert.That(storage.Outputs["blobEndpoint"]?.ToString()).IsEqualTo($"https://127.0.0.1:{hostPort}/{accountName}");

        var jsonStart = summaryLine.IndexOf('{', StringComparison.Ordinal);
        using var summaryDoc = JsonDocument.Parse(summaryLine[jsonStart..]);
        await Assert.That(summaryDoc.RootElement.GetProperty("serviceUri").GetString())
            .IsEqualTo($"https://{flociName}.dev.internal:{FlociAzureContainerImageTags.DefaultContainerPort}/{accountName}");
        await Assert.That(summaryDoc.RootElement.GetProperty("crossReadLength").GetInt32()).IsEqualTo(4102);
        await Assert.That(summaryDoc.RootElement.GetProperty("crossReadHash").GetString()).IsEqualTo(expectedHostHash);

        var health = await CheckHealthAsync(services, blobs, ct);
        await Assert.That(health).IsEqualTo(HealthStatus.Healthy);
    }

    /// <summary>Runs the health check that the package puts in the place of Aspire's own.</summary>
    private static async Task<HealthStatus> CheckHealthAsync(IServiceProvider services, AzureBlobStorageResource blobs, CancellationToken ct)
    {
        var report = await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(
            registration => string.Equals(registration.Name, $"{blobs.Name}_check", StringComparison.Ordinal), ct);
        await Assert.That(report.Entries).HasSingleItem();
        return report.Status;
    }

    private static async Task<string> RunLateRejectionScenarioAsync(string invalidBicepPath, CancellationToken ct)
    {
        var capturedLogs = new ConcurrentQueue<(LogLevel Level, string Category, string Message)>();
        await using var rejectBuilder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Azure_Integration_AppHost>(
            new DistributedApplicationTestingBuilderOptions { EnableDashboard = false },
            [],
            ct);

        rejectBuilder.Services.AddLogging(logging => logging.AddProvider(new CapturingLoggerProvider(capturedLogs)));
        var floci1 = rejectBuilder.AddFlociForAzure($"floci-r1-{Guid.NewGuid():N}"[..16]);
        var storageOk = rejectBuilder.AddAzureStorage("storage-ok");
        storageOk.AddBlobs("blobs-ok");
        var badBicep = rejectBuilder.AddBicepTemplate("bad-bicep", invalidBicepPath)
            .WithParameter("storageName", storageOk.GetOutput("name"));

        await using var rejectApp = await rejectBuilder.BuildAsync(ct);
        var lifetime = rejectApp.Services.GetRequiredService<IHostApplicationLifetime>();
        var stoppingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var stopReg = lifetime.ApplicationStopping.Register(() => stoppingTcs.TrySetResult());

        await rejectApp.StartAsync(ct);

        await stoppingTcs.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
        await Assert.That(Environment.ExitCode).IsEqualTo(1);

        var firstRunPort = floci1.Resource.PrimaryEndpoint.Port;
        var firstRunAccountName = storageOk.Resource.Outputs["name"]?.ToString();
        await Assert.That(firstRunAccountName).IsNotNull().And.IsNotEmpty();
        await Assert.That(storageOk.Resource.Outputs["blobEndpoint"]?.ToString())
            .IsEqualTo($"https://127.0.0.1:{firstRunPort}/{firstRunAccountName}");
        await Assert.That(badBicep.Resource.Outputs).IsEmpty();
        await Assert.That(badBicep.Resource.ProvisioningTaskCompletionSource?.Task.IsFaulted).IsTrue();

        var rejectionEntries = capturedLogs
            .Where(static entry => entry.Level == LogLevel.Error
                && entry.Category.Contains("AzureProvisioningObserver", StringComparison.Ordinal))
            .Select(static entry => entry.Message)
            .ToArray();
        await Assert.That(rejectionEntries).HasSingleItem();
        await Assert.That(rejectionEntries[0])
            .Contains("bad-bicep")
            .And.Contains("Floci Azure")
            .And.Contains("Bicep template compilation failed");

        return firstRunAccountName!;
    }

    private static async Task VerifyFreshDeploymentAfterRestartAsync(string previousAccountName, CancellationToken ct)
    {
        await using var freshBuilder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Azure_Integration_AppHost>(
            new DistributedApplicationTestingBuilderOptions { EnableDashboard = false },
            [],
            ct);

        var floci2 = freshBuilder.AddFlociForAzure($"floci-r2-{Guid.NewGuid():N}"[..16]);
        var storageFresh = freshBuilder.AddAzureStorage("storage-ok");
        var blobsFresh = storageFresh.AddBlobs("blobs-ok");

        await using var freshApp = await freshBuilder.BuildAsync(ct);
        await freshApp.StartAsync(ct);

        await freshApp.ResourceNotifications.WaitForResourceAsync(
            "storage-ok",
            static ev => string.Equals(ev.Snapshot.State?.Text, KnownResourceStates.Running, StringComparison.Ordinal),
            ct);

        var secondRunPort = floci2.Resource.PrimaryEndpoint.Port;
        var secondRunAccountName = storageFresh.Resource.Outputs["name"]?.ToString();
        await Assert.That(secondRunAccountName).IsNotNull().And.IsNotEmpty();
        await Assert.That(secondRunAccountName).IsNotEqualTo(previousAccountName);
        await Assert.That(storageFresh.Resource.Outputs["blobEndpoint"]?.ToString())
            .IsEqualTo($"https://127.0.0.1:{secondRunPort}/{secondRunAccountName}");

        var healthInSecondRun = await CheckHealthAsync(freshApp.Services, blobsFresh.Resource, ct);
        await Assert.That(healthInSecondRun).IsEqualTo(HealthStatus.Healthy);

        var commands = freshApp.Services.GetRequiredService<ResourceCommandService>();
        var stop = await commands.ExecuteCommandAsync(floci2.Resource, KnownResourceCommands.StopCommand, ct);
        await Assert.That(stop.Success).IsTrue();
        var healthWhenStopped = await CheckHealthAsync(freshApp.Services, blobsFresh.Resource, ct);
        await Assert.That(healthWhenStopped).IsEqualTo(HealthStatus.Unhealthy);

        // A restarted Floci container keeps its port but presents a new CA.
        var start = await commands.ExecuteCommandAsync(floci2.Resource, KnownResourceCommands.StartCommand, ct);
        await Assert.That(start.Success).IsTrue();
        await freshApp.ResourceNotifications.WaitForResourceHealthyAsync(floci2.Resource.Name, ct);
        var redeployment = await commands.ExecuteCommandAsync(storageFresh.Resource, "reprovision", ct);
        await Assert.That(redeployment.Success).IsTrue();
        var healthAfterRestart = await CheckHealthAsync(freshApp.Services, blobsFresh.Resource, ct);
        await Assert.That(healthAfterRestart).IsEqualTo(HealthStatus.Healthy);
    }

    private static async Task AssertWorkloadFinishedCleanlyAsync(
        ResourceNotificationService notifications,
        string resourceName,
        string expectedTerminalState,
        CancellationToken ct)
    {
        var ev = await notifications.WaitForResourceAsync(
            resourceName,
            static resourceEvent =>
                string.Equals(resourceEvent.Snapshot.State?.Text, KnownResourceStates.Finished, StringComparison.Ordinal)
                || string.Equals(resourceEvent.Snapshot.State?.Text, KnownResourceStates.FailedToStart, StringComparison.Ordinal)
                || string.Equals(resourceEvent.Snapshot.State?.Text, KnownResourceStates.Exited, StringComparison.Ordinal),
            ct).ConfigureAwait(false);
        await Assert.That(ev.Snapshot.State?.Text).IsEqualTo(expectedTerminalState);
        await Assert.That(ev.Snapshot.ExitCode).IsEqualTo(0);
    }

    private static string ComputeExpectedPayloadHash(string seed)
    {
        var payload = new byte[4102];
        var seedBytes = Encoding.UTF8.GetBytes(seed);
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)((seedBytes[i % seedBytes.Length] + (i * 31) + (i / 17)) & 0xFF);
        }

        return Convert.ToHexStringLower(SHA256.HashData(payload));
    }

    private sealed class CapturingLoggerProvider(ConcurrentQueue<(LogLevel Level, string Category, string Message)> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, sink);
        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(string category, ConcurrentQueue<(LogLevel Level, string Category, string Message)> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Enqueue((logLevel, category, formatter(state, exception)));
    }
}
