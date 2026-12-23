using System.Reflection;
using Aspire.Hosting.Azure;
using Aspire.Hosting.Eventing;
using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;
using Aspire.Hosting.Testing;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

public class FlociAzureIdentityAndAddressTests
{
    private const string SubscriptionId = "00000000-0000-0000-0000-000000000001";
    private const string ResourceGroupName = "rg-floci-az-test";

    [Test]
    public async Task Floci_DistributedApplication_Start_Runs_Unchanged_AddDotnetProject_Workload_Over_Tls()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;

        var flociName = $"floci-p3-{Guid.NewGuid():N}"[..16];
        var accountName = $"flocip3{Guid.NewGuid():N}"[..16];
        var workloadProjectPath = typeof(FlociAzureIdentityAndAddressTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(static attr => string.Equals(attr.Key, "WorkloadProjectPath", StringComparison.Ordinal))
            .Value!;

        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Azure_Integration_AppHost>(
            new DistributedApplicationTestingBuilderOptions { EnableDashboard = false },
            [],
            ct);

        var floci = builder.AddFlociForAzure(flociName)
            .WithEnvironment("QUARKUS_HTTP_ACCESS_LOG_ENABLED", "true")
            .WithEnvironment("QUARKUS_HTTP_ACCESS_LOG_PATTERN", "ACCESS host=%{i,Host} method=%m uri=%U status=%s");

        // Mark storage with EmulatorResourceAnnotation so Aspire's native Azure provisioner skips real Azure
        // while AzureModelClassifier still adopts it: the bare annotation does not conceal it.
        var storage = builder.AddAzureStorage("storage-p3")
            .WithAnnotation(new EmulatorResourceAnnotation());
        var blobs = storage.AddBlobs("blobs");

        // The annotation above switches Aspire's provisioner off, so this test creates the account itself once Floci is healthy.
        builder.Eventing.Subscribe<ResourceReadyEvent>(floci.Resource, async (_, readyCt) =>
        {
            var port = floci.Resource.PrimaryEndpoint.Port;
            var caPem = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port, readyCt).ConfigureAwait(false);
            await WaitForFlociHttpsReadyAsync(port, caPem, readyCt).ConfigureAwait(false);
            var advertised = await ProvisionStorageAccountAsync(port, caPem, accountName, readyCt).ConfigureAwait(false);
            var hostEndpoint = AzureEndpointTranslator.TranslateForFloci(
                advertised, accountName, flociName, port, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Host);
            storage.Resource.Outputs["blobEndpoint"] = hostEndpoint.LogicalUri.ToString();
            storage.Resource.ProvisioningTaskCompletionSource?.TrySetResult();
        });

        builder.AddDotnetProject("blob-workload", workloadProjectPath, static options => options.ExcludeLaunchProfile = true)
            .WithArgs(
                "--container", "p3-box",
                "--write-blob", "from-project.bin",
                "--payload-seed", "p3-project-seed")
            .WithEnvironment("AZURE_CLIENT_SECRET", "competing-dcp-host-secret")
            .WithReference(blobs);

        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);

        var terminal = await WaitForTerminalStateAsync(app.ResourceNotifications, "blob-workload", ct);
        await Assert.That(terminal.State?.Text).IsEqualTo(KnownResourceStates.Finished);
        await Assert.That(terminal.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task Floci_Unchanged_Workload_CrossReads_From_Host_And_NonRoot_Isolated_Container_On_Two_Dynamic_Ports()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var tempDir = Directory.CreateTempSubdirectory("floci-az-live-");
        var networkName = $"floci-az-net-{Guid.NewGuid():N}";
        string? firstContainerId = null;
        string? secondContainerId = null;

        try
        {
            var workloadDir = AzureDockerProcess.LocateWorkloadOutputDirectory();
            var workloadDll = Path.Combine(workloadDir, "Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll");
            var azMarker = Path.Combine(tempDir.FullName, "az-invoked.log");
            var decoyBin = await AzureDockerProcess.CreateDecoyAzCliDirectoryAsync(tempDir.FullName, azMarker, ct);

            await AzureDockerProcess.DockerAsync(["network", "create", "--internal", networkName], cancellationToken: ct);

            const string emulatorName = "floci-azure";
            var wired = await WireWorkloadsThroughAppHostAsync(emulatorName, ct);
            try
            {
                firstContainerId = await StartFlociContainerAsync(networkName, emulatorName, wired.FlociResource.ManagedIdentityHeaderSecret, ct);
                var port1 = await AzureDockerProcess.GetMappedHostPortAsync(firstContainerId, FlociAzureContainerImageTags.DefaultContainerPort, ct);
                await Assert.That(port1).IsNotEqualTo(4577).And.IsNotEqualTo(4566);

                await WaitForFlociHealthAsync(port1, ct);
                var caPem = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port1, ct);
                await WaitForFlociHttpsReadyAsync(port1, caPem, ct);
                await VerifyWrongCaRejectedAsync(port1, ct);

                var accountName = $"flociaz1{Guid.NewGuid():N}"[..16];
                var advertisedBlob = await ProvisionStorageAccountAsync(port1, caPem, accountName, ct);

                using var hostObserver = new WireTlsObserver("127.0.0.1", port1);
                var hostEndpoint = AzureEndpointTranslator.TranslateForFloci(
                    advertisedBlob, accountName, emulatorName, hostObserver.ListenPort, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Host);
                var containerEndpoint = AzureEndpointTranslator.TranslateForFloci(
                    advertisedBlob, accountName, emulatorName, port1, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Container);

                var resolved = await ResolveWiredEnvironmentsAsync(wired, hostObserver.ListenPort, ct);
                await Assert.That(resolved.HostEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
                await Assert.That(resolved.ContainerEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
                await Assert.That(resolved.ContainerCaMountSource).IsNotNull();

                var hostHash = await RunHostWorkloadAndAssertAsync(
                    workloadDll, resolved.HostEnv, wired.FlociResource.HostScopedCaBundlePath, hostEndpoint.LogicalUri, accountName, "shared-box", "from-host.bin", "host-seed-p1", decoyBin, azMarker, ct);

                await Assert.That(hostObserver.Connections).IsNotEmpty();
                await Assert.That(hostObserver.Connections.Select(static c => c.TargetPeer).Distinct(StringComparer.Ordinal).ToArray())
                    .IsEquivalentTo([$"127.0.0.1:{port1}"]);
                await Assert.That(hostObserver.Connections.Select(static c => c.TlsServerName).Distinct(StringComparer.Ordinal).ToArray())
                    .IsEquivalentTo([(string?)null]);

                // Non-root UID 65532:65532 proves 0755/0644 permissions on the caller-scoped CA mount (S5).
                await RunNonRootContainerWorkloadAndAssertCrossReadAsync(
                    networkName, workloadDir, resolved.ContainerCaMountSource!, resolved.ContainerEnv, containerEndpoint.LogicalUri, hostHash, ct);

                await VerifyParsedFlociAccessLogsAsync(firstContainerId, emulatorName, hostObserver.ListenPort, accountName, ct);
            }
            finally
            {
                wired.FlociResource.CleanupScopedCaBundleDirectory();
            }

            secondContainerId = await VerifySecondDynamicPortInstanceAsync(networkName, firstContainerId, workloadDll, decoyBin, azMarker, ct);
        }
        finally
        {
            await AzureDockerProcess.RemoveContainerQuietlyAsync(secondContainerId);
            await AzureDockerProcess.RemoveContainerQuietlyAsync(firstContainerId);
            await AzureDockerProcess.RemoveNetworkQuietlyAsync(networkName);
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Floci_Unavailable_Issuer_Fails_Locally_Without_Data_Request_Or_Cli_Fallback()
    {
        using var timeout = new CancellationTokenSource(AzureDockerProcess.UnreachableIssuerLimit + TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var tempDir = Directory.CreateTempSubdirectory("floci-az-no-issuer-");

        using var dataListener = new TcpListener(IPAddress.Loopback, 0);
        dataListener.Start();
        var dataPort = ((IPEndPoint)dataListener.LocalEndpoint).Port;
        var dataConnections = 0;
        using var listenerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var acceptTask = Task.Run(async () =>
        {
            while (!listenerCts.Token.IsCancellationRequested)
            {
                try
                {
                    using var accepted = await dataListener.AcceptTcpClientAsync(listenerCts.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref dataConnections);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, CancellationToken.None);

        try
        {
            var closedIssuerPort = AzureDockerProcess.ReserveEphemeralLoopbackPort();
            var workloadDll = Path.Combine(
                AzureDockerProcess.LocateWorkloadOutputDirectory(),
                "Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll");
            var azMarker = Path.Combine(tempDir.FullName, "az-invoked.log");
            var decoyBin = await AzureDockerProcess.CreateDecoyAzCliDirectoryAsync(tempDir.FullName, azMarker, ct);

            var flociResource = new FlociAzureResource("floci-down", new FlociAzureHostingOptions());
            var env = new Dictionary<string, object>(StringComparer.Ordinal);
            WorkloadIdentity.ApplyFlociManagedIdentity(
                env, flociResource, AzureEndpointView.Host, closedIssuerPort, FlociAzureContainerImageTags.DefaultContainerPort, scopedCaBundlePath: null);

            var procEnv = ToProcessEnvironment(env);
            procEnv["ConnectionStrings__blobs"] = $"https://127.0.0.1:{dataPort}/flociacct01";
            procEnv["PATH"] = $"{decoyBin}:{Environment.GetEnvironmentVariable("PATH")}";

            var result = await AzureDockerProcess.RunAsync("dotnet", [workloadDll], procEnv, AzureDockerProcess.UnreachableIssuerLimit, ct);

            await Assert.That(result.ExitCode).IsNotEqualTo(0);
            await Assert.That(Volatile.Read(ref dataConnections)).IsEqualTo(0);
            await Assert.That(File.Exists(azMarker)).IsFalse();
        }
        finally
        {
            await listenerCts.CancelAsync();
            dataListener.Stop();
            await acceptTask;
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Floci_Health_Isolation_Reflects_Stop_And_Recovery_And_Preserves_Neighbor_Checks()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        var networkName = $"floci-az-hc-{Guid.NewGuid():N}";
        string? containerId = null;

        try
        {
            await AzureDockerProcess.DockerAsync(["network", "create", "--internal", networkName], cancellationToken: ct);
            const string emulatorName = "floci-hc";
            const string accountName = "flocihcacct01";
            var msiSecret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

            (containerId, var state) = await StartAndProvisionForHealthAsync(networkName, emulatorName, msiSecret, accountName, ct);
            var neighborCalls = 0;

            var builder = DistributedApplication.CreateBuilder(["--DcpPublisher:CliPath=model-only-dcp", "--DcpPublisher:DashboardPath=model-only-dashboard"]);
            builder.Services.AddHealthChecks().AddCheck("neighbor-user-check", () =>
            {
                Interlocked.Increment(ref neighborCalls);
                return HealthCheckResult.Healthy("neighbor-ok");
            });

            var storage = builder.AddAzureStorage("adopted-storage");
            var blobs = storage.AddBlobs("adopted-blobs");
            builder.AddFlociForAzure(emulatorName);
            var adoptedCheckName = $"{blobs.Resource.Name}_check";

            AzureHealthCheckIsolation.ReplaceRegistration(
                builder.Services,
                adoptedCheckName,
                _ => new FlociAccountHealthCheck(() => state));

            await using var app = builder.Build();
            var healthService = app.Services.GetRequiredService<HealthCheckService>();
            Func<HealthCheckRegistration, bool> healthPredicate = reg =>
                string.Equals(reg.Name, adoptedCheckName, StringComparison.Ordinal)
                || string.Equals(reg.Name, "neighbor-user-check", StringComparison.Ordinal);

            var healthyReport = await healthService.CheckHealthAsync(healthPredicate, ct);
            await Assert.That(healthyReport.Entries[adoptedCheckName].Status).IsEqualTo(HealthStatus.Healthy);
            await Assert.That(healthyReport.Entries["neighbor-user-check"].Status).IsEqualTo(HealthStatus.Healthy);
            await Assert.That(neighborCalls).IsEqualTo(1);

            await AzureDockerProcess.DockerAsync(["stop", containerId], cancellationToken: ct);
            var stoppedReport = await healthService.CheckHealthAsync(healthPredicate, ct);
            await Assert.That(stoppedReport.Entries[adoptedCheckName].Status).IsEqualTo(HealthStatus.Unhealthy);
            await Assert.That(stoppedReport.Entries["neighbor-user-check"].Status).IsEqualTo(HealthStatus.Healthy);
            await Assert.That(neighborCalls).IsEqualTo(2);

            await AzureDockerProcess.RemoveContainerQuietlyAsync(containerId);
            (containerId, state) = await StartAndProvisionForHealthAsync(networkName, emulatorName, msiSecret, accountName, ct);

            var recoveredReport = await healthService.CheckHealthAsync(healthPredicate, ct);
            await Assert.That(recoveredReport.Entries[adoptedCheckName].Status).IsEqualTo(HealthStatus.Healthy);
            await Assert.That(recoveredReport.Entries["neighbor-user-check"].Status).IsEqualTo(HealthStatus.Healthy);
            await Assert.That(neighborCalls).IsEqualTo(3);
        }
        finally
        {
            await AzureDockerProcess.RemoveContainerQuietlyAsync(containerId);
            await AzureDockerProcess.RemoveNetworkQuietlyAsync(networkName);
        }
    }

    [Test]
    public async Task Floci_Access_Log_Parser_Rejects_Malformed_Reordered_Or_Extra_Fields()
    {
        const string validLine = "2026-12-20 INFO ACCESS host=127.0.0.1:10000 method=GET uri=/msi/token status=200";
        var parsed = ParseAccessLogs(validLine);
        await Assert.That(parsed).IsEquivalentTo([new AccessLogEntry("127.0.0.1:10000", "GET", "/msi/token", 200)], CollectionOrdering.Matching);

        string[] malformedInputs =
        [
            validLine + "\n2026-12-20 INFO ACCESS host=127.0.0.1:10000 method=GET uri=/x status=200 extra=1",
            validLine + "\n2026-12-20 INFO ACCESS method=GET host=127.0.0.1:10000 uri=/x status=200",
            validLine + "\n2026-12-20 INFO ACCESS host=127.0.0.1:10000 method=GET uri=/x status=200 status=200",
            validLine + "\n2026-12-20 INFO ACCESS host=127.0.0.1:10000 method=GET uri=/x status=ok",
            validLine + "\n2026-12-20 INFO ACCESS host=127.0.0.1:10000 method=GET uri=/x",
            validLine + "\n2026-12-20 INFO ACCESS",
            validLine + "\nACCESS",
        ];

        foreach (var malformed in malformedInputs)
        {
            await Assert.That(() => ParseAccessLogs(malformed)).Throws<FormatException>();
        }
    }

    private static async Task<CustomResourceSnapshot> WaitForTerminalStateAsync(
        ResourceNotificationService notifications,
        string resourceName,
        CancellationToken ct)
    {
        await foreach (var update in notifications.WatchAsync(ct).ConfigureAwait(false))
        {
            if (!string.Equals(update.Resource.Name, resourceName, StringComparison.Ordinal))
            {
                continue;
            }

            var state = update.Snapshot.State?.Text;
            if (string.Equals(state, KnownResourceStates.Finished, StringComparison.Ordinal)
                || string.Equals(state, KnownResourceStates.FailedToStart, StringComparison.Ordinal)
                || string.Equals(state, KnownResourceStates.Exited, StringComparison.Ordinal))
            {
                return update.Snapshot;
            }
        }

        throw new TimeoutException($"Resource '{resourceName}' did not reach a terminal state.");
    }

    private static async Task VerifyParsedFlociAccessLogsAsync(
        string containerId,
        string emulatorName,
        int hostObservedPort,
        string accountName,
        CancellationToken ct)
    {
        var logs = await AzureDockerProcess.DockerAsync(["logs", containerId], cancellationToken: ct);
        var entries = ParseAccessLogs(logs);
        var hostAuthority = $"127.0.0.1:{hostObservedPort}";
        var containerAuthority = $"{emulatorName}:{FlociAzureContainerImageTags.DefaultContainerPort}";

        // Filter to workload traffic (MSI + Blob data plane) and assert exact ordered sequence of parsed fields.
        var workloadEntries = entries
            .Where(e => (string.Equals(e.Host, hostAuthority, StringComparison.Ordinal)
                         || string.Equals(e.Host, containerAuthority, StringComparison.Ordinal))
                        && !e.Uri.StartsWith("/_floci/", StringComparison.Ordinal))
            .ToArray();

        AccessLogEntry[] expected =
        [
            new(hostAuthority, "GET", "/msi/token?api-version=2019-08-01&resource=https://storage.azure.com", 200),
            new(hostAuthority, "PUT", $"/{accountName}/shared-box?restype=container", 201),
            new(hostAuthority, "PUT", $"/{accountName}/shared-box/from-host.bin", 201),
            new(hostAuthority, "GET", $"/{accountName}/shared-box/from-host.bin", 200),
            new(containerAuthority, "GET", "/msi/token?api-version=2019-08-01&resource=https://storage.azure.com", 200),
            new(containerAuthority, "PUT", $"/{accountName}/shared-box?restype=container", 409),
            new(containerAuthority, "PUT", $"/{accountName}/shared-box/from-container.bin", 201),
            new(containerAuthority, "GET", $"/{accountName}/shared-box/from-container.bin", 200),
            new(containerAuthority, "GET", $"/{accountName}/shared-box/from-host.bin", 200),
        ];

        await Assert.That(workloadEntries).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    private static async Task<string> VerifySecondDynamicPortInstanceAsync(
        string networkName,
        string firstContainerId,
        string workloadDll,
        string decoyBin,
        string azMarker,
        CancellationToken ct)
    {
        var firstPort = await AzureDockerProcess.GetMappedHostPortAsync(firstContainerId, FlociAzureContainerImageTags.DefaultContainerPort, ct);
        const string secondName = "floci-azure-two";
        var wired2 = await WireWorkloadsThroughAppHostAsync(secondName, ct);
        string? containerId = null;
        try
        {
            containerId = await StartFlociContainerAsync(networkName, secondName, wired2.FlociResource.ManagedIdentityHeaderSecret, ct);
            var port2 = await AzureDockerProcess.GetMappedHostPortAsync(containerId, FlociAzureContainerImageTags.DefaultContainerPort, ct);
            await Assert.That(port2).IsNotEqualTo(firstPort).And.IsNotEqualTo(4577).And.IsNotEqualTo(4566);

            await WaitForFlociHealthAsync(port2, ct);
            var caPem2 = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port2, ct);
            await WaitForFlociHttpsReadyAsync(port2, caPem2, ct);
            var accountName2 = $"flociaz2{Guid.NewGuid():N}"[..16];
            var advertisedBlob2 = await ProvisionStorageAccountAsync(port2, caPem2, accountName2, ct);
            var hostEndpoint2 = AzureEndpointTranslator.TranslateForFloci(
                advertisedBlob2, accountName2, secondName, port2, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Host);

            var resolved2 = await ResolveWiredEnvironmentsAsync(wired2, port2, ct);
            await RunHostWorkloadAndAssertAsync(
                workloadDll, resolved2.HostEnv, wired2.FlociResource.HostScopedCaBundlePath, hostEndpoint2.LogicalUri, accountName2, "box-p2", "from-host-p2.bin", "host-seed-p2", decoyBin, azMarker, ct);

            var logs2 = await AzureDockerProcess.DockerAsync(["logs", containerId], cancellationToken: ct);
            var authority2 = $"127.0.0.1:{port2}";
            var workloadEntries2 = ParseAccessLogs(logs2)
                .Where(e => string.Equals(e.Host, authority2, StringComparison.Ordinal)
                            && !e.Uri.StartsWith("/_floci/", StringComparison.Ordinal)
                            && !e.Uri.StartsWith("/subscriptions/", StringComparison.Ordinal))
                .ToArray();
            AccessLogEntry[] expected2 =
            [
                new(authority2, "GET", "/msi/token?api-version=2019-08-01&resource=https://storage.azure.com", 200),
                new(authority2, "PUT", $"/{accountName2}/box-p2?restype=container", 201),
                new(authority2, "PUT", $"/{accountName2}/box-p2/from-host-p2.bin", 201),
                new(authority2, "GET", $"/{accountName2}/box-p2/from-host-p2.bin", 200),
            ];
            await Assert.That(workloadEntries2).IsEquivalentTo(expected2, CollectionOrdering.Matching);
            return containerId;
        }
        finally
        {
            wired2.FlociResource.CleanupScopedCaBundleDirectory();
        }
    }

    private static async Task<AppHostModelFixture> WireWorkloadsThroughAppHostAsync(string emulatorName, CancellationToken ct)
    {
        var builder = DistributedApplication.CreateBuilder(["--DcpPublisher:CliPath=model-only-dcp", "--DcpPublisher:DashboardPath=model-only-dashboard"]);
        var floci = builder.AddFlociForAzure(emulatorName);
        var storage = builder.AddAzureStorage("storage");
        var blobs = storage.AddBlobs("blobs");

        var hostWorker = builder.AddExecutable("host-worker", "dotnet", ".")
            .WithEnvironment("AZURE_CLIENT_ID", "competing-host-client")
            .WithEnvironment("AZURE_CLIENT_SECRET", "competing-host-secret")
            .WithEnvironment("AZURE_TENANT_ID", "competing-host-tenant")
            .WithEnvironment("AZURE_AUTHORITY_HOST", "https://competing-authority.invalid/")
            .WithReference(blobs);
        var containerWorker = builder.AddContainer("container-worker", AzureDockerProcess.ContainerDotnetRuntimeImage)
            .WithEnvironment("AZURE_CLIENT_ID", "competing-container-client")
            .WithEnvironment("AZURE_TENANT_ID", "competing-container-tenant")
            .WithReference(blobs);

        await using var app = builder.Build();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        await app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new BeforeStartEvent(app.Services, model), ct);

        return new AppHostModelFixture(builder.ExecutionContext, floci.Resource, hostWorker.Resource, containerWorker.Resource);
    }

    private static async Task<AppHostWiredWorkloads> ResolveWiredEnvironmentsAsync(
        AppHostModelFixture fixture,
        int allocatedHostPort,
        CancellationToken ct)
    {
        var endpointAnnotation = fixture.FlociResource.Annotations.OfType<EndpointAnnotation>()
            .Single(static e => string.Equals(e.Name, FlociAzureResource.PrimaryEndpointName, StringComparison.Ordinal));
        endpointAnnotation.AllocatedEndpoint = new AllocatedEndpoint(endpointAnnotation, "127.0.0.1", allocatedHostPort);
        await fixture.FlociResource.EnsureCaBundleWrittenAsync(ct);

        var hostEnv = await EvaluateResolvedEnvironmentAsync(fixture.ExecutionContext, fixture.HostWorker, ct);
        var containerEnv = await EvaluateResolvedEnvironmentAsync(fixture.ExecutionContext, fixture.ContainerWorker, ct);
        var caMount = fixture.ContainerWorker.Annotations.OfType<ContainerMountAnnotation>()
            .SingleOrDefault(static m => string.Equals(m.Target, FlociAzureResource.ContainerScopedCaMountPath, StringComparison.Ordinal));

        return new AppHostWiredWorkloads(hostEnv, containerEnv, caMount?.Source);
    }

    private static async Task<Dictionary<string, string?>> EvaluateResolvedEnvironmentAsync(
        DistributedApplicationExecutionContext executionContext,
        IResource resource,
        CancellationToken ct)
    {
        var context = new EnvironmentCallbackContext(executionContext, resource);
        foreach (var callback in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await callback.Callback(context).ConfigureAwait(false);
        }

        var resolved = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in context.EnvironmentVariables)
        {
            if (key.StartsWith("ConnectionStrings__", StringComparison.Ordinal)
                || (value is ReferenceExpression refExpr && refExpr.ValueProviders.Any(static p => p is BicepOutputReference)))
            {
                continue;
            }

            resolved[key] = value switch
            {
                string s => s,
                ReferenceExpression expr => await expr.GetValueAsync(ct).ConfigureAwait(false),
                _ => value.ToString(),
            };
        }

        return resolved;
    }

    private static async Task VerifyWrongCaRejectedAsync(int port, CancellationToken ct)
    {
        var wrongCaPem = AzureDockerProcess.CreateSelfSignedWrongCaPem();
        using var wrongHandler = FlociAzureCaTrust.CreateScopedTlsHandler(wrongCaPem);
        using var wrongClient = new HttpClient(wrongHandler) { Timeout = TimeSpan.FromSeconds(10) };
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            wrongClient.GetAsync(new Uri($"https://127.0.0.1:{port}/_floci/health"), ct));
    }

    private static async Task<string> RunHostWorkloadAndAssertAsync(
        string workloadDll,
        IReadOnlyDictionary<string, string?> wiredHostEnv,
        string scopedCaBundlePath,
        Uri blobUri,
        string expectedAccountName,
        string containerName,
        string writeBlob,
        string payloadSeed,
        string decoyBin,
        string azMarker,
        CancellationToken ct)
    {
        var procEnv = new Dictionary<string, string?>(wiredHostEnv, StringComparer.Ordinal)
        {
            ["ConnectionStrings__blobs"] = blobUri.ToString(),
            [WorkloadIdentity.SslCertFileKey] = scopedCaBundlePath,
            ["PATH"] = $"{decoyBin}:{Environment.GetEnvironmentVariable("PATH")}",
        };

        var run = await AzureDockerProcess.RunAsync(
            "dotnet",
            [workloadDll, "--container", containerName, "--write-blob", writeBlob, "--payload-seed", payloadSeed],
            procEnv,
            TimeSpan.FromSeconds(60),
            ct);

        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(File.Exists(azMarker)).IsFalse();
        using var doc = JsonDocument.Parse(ExtractLastJsonLine(run.StandardOutput));
        var hash = doc.RootElement.GetProperty("downloadedHash").GetString()!;
        await Assert.That(doc.RootElement.GetProperty("expectedHash").GetString()).IsEqualTo(hash);
        await Assert.That(doc.RootElement.GetProperty("accountName").GetString()).IsEqualTo(expectedAccountName);
        return hash;
    }

    private static async Task RunNonRootContainerWorkloadAndAssertCrossReadAsync(
        string networkName,
        string workloadDir,
        string certsDir,
        IReadOnlyDictionary<string, string?> wiredContainerEnv,
        Uri containerBlobUri,
        string expectedHostHash,
        CancellationToken ct)
    {
        // Run as non-root UID/GID 65532:65532 to verify 0755 directory / 0644 file permissions on the CA bind mount.
        List<string> dockerRunArgs =
        [
            "run", "--rm",
            "--user", "65532:65532",
            "--network", networkName,
            "-v", $"{workloadDir}:/workload:ro",
            "-v", $"{certsDir}:{FlociAzureResource.ContainerScopedCaMountPath}:ro",
            "-e", $"ConnectionStrings__blobs={containerBlobUri}",
        ];
        foreach (var (k, v) in wiredContainerEnv)
        {
            if (v is not null)
            {
                dockerRunArgs.Add("-e");
                dockerRunArgs.Add($"{k}={v}");
            }
        }

        dockerRunArgs.AddRange([
            AzureDockerProcess.ContainerDotnetRuntimeImage,
            "dotnet", "/workload/Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll",
            "--container", "shared-box",
            "--write-blob", "from-container.bin",
            "--payload-seed", "container-seed-p1",
            "--cross-read-blob", "from-host.bin",
        ]);

        var run = await AzureDockerProcess.RunAsync("docker", dockerRunArgs, timeout: TimeSpan.FromSeconds(90), cancellationToken: ct);
        await Assert.That(run.ExitCode).IsEqualTo(0);
        using var doc = JsonDocument.Parse(ExtractLastJsonLine(run.StandardOutput));
        await Assert.That(doc.RootElement.GetProperty("downloadedHash").GetString())
            .IsEqualTo(doc.RootElement.GetProperty("expectedHash").GetString());
        await Assert.That(doc.RootElement.GetProperty("crossReadLength").GetInt32()).IsEqualTo(4102);
        await Assert.That(doc.RootElement.GetProperty("crossReadHash").GetString()).IsEqualTo(expectedHostHash);
    }

    private static AccessLogEntry[] ParseAccessLogs(string logs)
    {
        List<AccessLogEntry> parsed = [];
        foreach (var line in logs.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var markerIndex = Array.IndexOf(tokens, "ACCESS");
            if (markerIndex < 0)
            {
                continue;
            }

            var fields = tokens[(markerIndex + 1)..];
            if (fields.Length != 4
                || !TryExtractField(fields[0], "host=", out var host)
                || !TryExtractField(fields[1], "method=", out var method)
                || !TryExtractField(fields[2], "uri=", out var uri)
                || !TryExtractField(fields[3], "status=", out var statusText)
                || !int.TryParse(statusText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedStatus))
            {
                throw new FormatException($"Malformed Floci ACCESS log line: '{line}'.");
            }

            parsed.Add(new AccessLogEntry(host, method, uri, parsedStatus));
        }

        return [.. parsed];
    }

    private static bool TryExtractField(string field, string prefix, out string value)
    {
        if (field.StartsWith(prefix, StringComparison.Ordinal) && field.Length > prefix.Length)
        {
            value = field[prefix.Length..];
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static async Task<(string ContainerId, HealthProbeTarget Target)> StartAndProvisionForHealthAsync(
        string networkName,
        string emulatorName,
        string msiSecret,
        string accountName,
        CancellationToken ct)
    {
        var containerId = await StartFlociContainerAsync(networkName, emulatorName, msiSecret, ct);
        var port = await AzureDockerProcess.GetMappedHostPortAsync(containerId, FlociAzureContainerImageTags.DefaultContainerPort, ct);
        await WaitForFlociHealthAsync(port, ct);
        var caPem = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port, ct);
        await WaitForFlociHttpsReadyAsync(port, caPem, ct);
        var advertisedBlob = await ProvisionStorageAccountAsync(port, caPem, accountName, ct);
        var hostEndpoint = AzureEndpointTranslator.TranslateForFloci(
            advertisedBlob, accountName, emulatorName, port, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Host);
        return (containerId, new HealthProbeTarget(port, caPem, hostEndpoint.LogicalUri, msiSecret));
    }

    private static Dictionary<string, string?> ToProcessEnvironment(Dictionary<string, object> modelEnv) =>
        modelEnv.ToDictionary(static kvp => kvp.Key, static kvp => kvp.Value.ToString(), StringComparer.Ordinal);

    private static async Task<string> StartFlociContainerAsync(
        string networkName,
        string alias,
        string msiSecret,
        CancellationToken cancellationToken)
    {
        var image = $"{FlociAzureContainerImageTags.Image}:{FlociAzureContainerImageTags.Tag}";
        var containerId = await AzureDockerProcess.DockerAsync(
            [
                "run", "-d",
                "-p", $"127.0.0.1:0:{FlociAzureContainerImageTags.DefaultContainerPort}",
                "-e", $"{FlociAzureConfigurationKeys.TlsEnabled}=true",
                "-e", $"{FlociAzureConfigurationKeys.Port}={FlociAzureContainerImageTags.DefaultContainerPort}",
                "-e", $"{FlociAzureConfigurationKeys.Hostname}={alias}",
                "-e", $"{FlociAzureConfigurationKeys.ManagedIdentityHeaderSecret}={msiSecret}",
                "-e", "QUARKUS_HTTP_ACCESS_LOG_ENABLED=true",
                "-e", "QUARKUS_HTTP_ACCESS_LOG_PATTERN=ACCESS host=%{i,Host} method=%m uri=%U status=%s",
                image,
            ],
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await AzureDockerProcess.DockerAsync(
            ["network", "connect", "--alias", alias, networkName, containerId],
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return containerId;
    }

    private static async Task WaitForFlociHealthAsync(int port, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var url = new Uri($"http://127.0.0.1:{port}/_floci/health");
        await AzureDockerProcess.WaitUntilAsync(
            async ct =>
            {
                try
                {
                    using var response = await client.GetAsync(url, ct).ConfigureAwait(false);
                    return response.IsSuccessStatusCode;
                }
                catch (HttpRequestException)
                {
                    return false;
                }
            },
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromSeconds(30),
            $"Floci Azure on port {port}",
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task WaitForFlociHttpsReadyAsync(int port, string caPem, CancellationToken cancellationToken)
    {
        using var handler = FlociAzureCaTrust.CreateScopedTlsHandler(caPem);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var url = new Uri($"https://127.0.0.1:{port}/_floci/health");
        await AzureDockerProcess.WaitUntilAsync(
            async ct =>
            {
                try
                {
                    using var response = await client.GetAsync(url, ct).ConfigureAwait(false);
                    return response.IsSuccessStatusCode;
                }
                catch (HttpRequestException)
                {
                    return false;
                }
            },
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromSeconds(20),
            $"Floci Azure HTTPS on port {port}",
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ProvisionStorageAccountAsync(
        int port,
        string caPem,
        string accountName,
        CancellationToken cancellationToken)
    {
        using var handler = FlociAzureCaTrust.CreateScopedTlsHandler(caPem);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

        using var rgContent = new StringContent("""{"location":"eastus"}""", Encoding.UTF8, "application/json");
        using var rgResponse = await client.PutAsync(
            new Uri($"https://127.0.0.1:{port}/subscriptions/{SubscriptionId}/resourcegroups/{ResourceGroupName}?api-version=2022-09-01"),
            rgContent,
            cancellationToken).ConfigureAwait(false);
        rgResponse.EnsureSuccessStatusCode();

        using var saContent = new StringContent(
            """{"location":"eastus","kind":"StorageV2","sku":{"name":"Standard_LRS"},"properties":{"allowSharedKeyAccess":false}}""",
            Encoding.UTF8,
            "application/json");
        using var saResponse = await client.PutAsync(
            new Uri($"https://127.0.0.1:{port}/subscriptions/{SubscriptionId}/resourceGroups/{ResourceGroupName}/providers/Microsoft.Storage/storageAccounts/{accountName}?api-version=2023-05-01"),
            saContent,
            cancellationToken).ConfigureAwait(false);
        saResponse.EnsureSuccessStatusCode();

        var json = await saResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement
            .GetProperty("properties")
            .GetProperty("primaryEndpoints")
            .GetProperty("blob")
            .GetString()!;
    }

    private static string ExtractLastJsonLine(string stdout) =>
        stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Last(static line => line is ['{', .., '}']);

    private sealed record AccessLogEntry(string Host, string Method, string Uri, int Status);

    private sealed record AppHostModelFixture(
        DistributedApplicationExecutionContext ExecutionContext,
        FlociAzureResource FlociResource,
        IResource HostWorker,
        IResource ContainerWorker);

    private sealed record AppHostWiredWorkloads(
        Dictionary<string, string?> HostEnv,
        Dictionary<string, string?> ContainerEnv,
        string? ContainerCaMountSource);

    private sealed record HealthProbeTarget(int Port, string CaPem, Uri BlobUri, string MsiSecret);

    private sealed class FlociAccountHealthCheck(Func<HealthProbeTarget> targetProvider) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            var target = targetProvider();
            try
            {
                using var handler = FlociAzureCaTrust.CreateScopedTlsHandler(target.CaPem);
                using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };

                using var tokenRequest = new HttpRequestMessage(
                    HttpMethod.Get,
                    new Uri($"https://127.0.0.1:{target.Port}{FlociAzureConfigurationKeys.ManagedIdentityTokenPath}?api-version=2019-08-01&resource=https://storage.azure.com/"));
                tokenRequest.Headers.Add("X-IDENTITY-HEADER", target.MsiSecret);
                using var tokenResponse = await httpClient.SendAsync(tokenRequest, cancellationToken).ConfigureAwait(false);
                if (!tokenResponse.IsSuccessStatusCode)
                {
                    return HealthCheckResult.Unhealthy($"Local identity endpoint returned {(int)tokenResponse.StatusCode}.");
                }

                var tokenJson = await tokenResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var tokenDoc = JsonDocument.Parse(tokenJson);
                var accessToken = tokenDoc.RootElement.GetProperty("access_token").GetString()!;

                var blobOptions = new BlobClientOptions
                {
                    Transport = new HttpClientTransport(httpClient),
                };
                var blobClient = new BlobServiceClient(target.BlobUri, new StaticBearerCredential(accessToken), blobOptions);
                await blobClient.GetPropertiesAsync(cancellationToken).ConfigureAwait(false);
                return HealthCheckResult.Healthy("Adopted Floci Azure Blob account is healthy.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or global::Azure.RequestFailedException)
            {
                return HealthCheckResult.Unhealthy("Adopted Floci Azure Blob account is unreachable.", ex);
            }
        }
    }

    private sealed class StaticBearerCredential(string token) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(token, DateTimeOffset.UtcNow.AddMinutes(30));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AccessToken(token, DateTimeOffset.UtcNow.AddMinutes(30)));
    }
}
