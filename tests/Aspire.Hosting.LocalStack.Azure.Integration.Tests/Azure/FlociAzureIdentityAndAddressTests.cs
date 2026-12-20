using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

public class FlociAzureIdentityAndAddressTests
{
    private const string SubscriptionId = "00000000-0000-0000-0000-000000000001";
    private const string ResourceGroupName = "rg-floci-az-test";

    [Test]
    public async Task Floci_Unchanged_Workload_CrossReads_From_Host_And_Isolated_Container_On_Two_Dynamic_Ports()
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
            firstContainerId = await StartFlociContainerAsync(networkName, emulatorName, $"floci-az-msi-{emulatorName}", ct);
            var port1 = await AzureDockerProcess.GetMappedHostPortAsync(firstContainerId, FlociAzureContainerImageTags.DefaultContainerPort, ct);
            await Assert.That(port1).IsNotEqualTo(4577).And.IsNotEqualTo(4566);

            await WaitForFlociHealthAsync(port1, ct);
            var caPem = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port1, ct);
            await WaitForFlociHttpsReadyAsync(port1, caPem, ct);
            var bundlePath = await FlociAzureCaTrust.WriteScopedCaBundleAsync(tempDir.FullName, caPem, ct);
            await VerifyWrongCaRejectedAsync(port1, ct);

            var accountName = $"flociaz1{Guid.NewGuid():N}"[..16];
            var advertisedBlob = await ProvisionStorageAccountAsync(port1, caPem, accountName, ct);
            var hostEndpoint = AzureEndpointTranslator.TranslateForFloci(
                advertisedBlob, accountName, emulatorName, port1, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Host);
            var containerEndpoint = AzureEndpointTranslator.TranslateForFloci(
                advertisedBlob, accountName, emulatorName, port1, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Container);

            await Assert.That(hostEndpoint.LogicalUri).IsEqualTo(new Uri($"https://127.0.0.1:{port1}/{accountName}"));
            await Assert.That(containerEndpoint.LogicalUri).IsEqualTo(new Uri($"https://{emulatorName}:{FlociAzureContainerImageTags.DefaultContainerPort}/{accountName}"));

            var flociResource = new FlociAzureResource(emulatorName, new FlociAzureHostingOptions());
            var hostHash = await RunHostWorkloadAndAssertAsync(
                workloadDll, flociResource, port1, bundlePath, hostEndpoint.LogicalUri, accountName, "shared-box", "from-host.bin", "host-seed-p1", decoyBin, azMarker, ct);
            await RunContainerWorkloadAndAssertCrossReadAsync(
                networkName, workloadDir, tempDir.FullName, flociResource, port1, containerEndpoint.LogicalUri, hostHash, ct);

            // Second Floci instance on a DIFFERENT dynamically allocated host port.
            const string secondName = "floci-azure-two";
            secondContainerId = await StartFlociContainerAsync(networkName, secondName, $"floci-az-msi-{secondName}", ct);
            var port2 = await AzureDockerProcess.GetMappedHostPortAsync(secondContainerId, FlociAzureContainerImageTags.DefaultContainerPort, ct);
            await Assert.That(port2).IsNotEqualTo(port1).And.IsNotEqualTo(4577).And.IsNotEqualTo(4566);

            await WaitForFlociHealthAsync(port2, ct);
            var caPem2 = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port2, ct);
            await WaitForFlociHttpsReadyAsync(port2, caPem2, ct);
            var bundlePath2 = await FlociAzureCaTrust.WriteScopedCaBundleAsync(Path.Combine(tempDir.FullName, "run2"), caPem2, ct);
            var accountName2 = $"flociaz2{Guid.NewGuid():N}"[..16];
            var advertisedBlob2 = await ProvisionStorageAccountAsync(port2, caPem2, accountName2, ct);
            var hostEndpoint2 = AzureEndpointTranslator.TranslateForFloci(
                advertisedBlob2, accountName2, secondName, port2, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Host);

            var flociResource2 = new FlociAzureResource(secondName, new FlociAzureHostingOptions());
            await RunHostWorkloadAndAssertAsync(
                workloadDll, flociResource2, port2, bundlePath2, hostEndpoint2.LogicalUri, accountName2, "box-p2", "from-host-p2.bin", "host-seed-p2", decoyBin, azMarker, ct);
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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

            var result = await AzureDockerProcess.RunAsync("dotnet", [workloadDll], procEnv, TimeSpan.FromSeconds(30), ct);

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
            var msiSecret = $"floci-az-msi-{emulatorName}";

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
        FlociAzureResource flociResource,
        int port,
        string bundlePath,
        Uri blobUri,
        string expectedAccountName,
        string containerName,
        string writeBlob,
        string payloadSeed,
        string decoyBin,
        string azMarker,
        CancellationToken ct)
    {
        var modelEnv = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["AZURE_CLIENT_ID"] = "competing-host-client",
            ["AZURE_CLIENT_SECRET"] = "competing-host-secret",
            ["AZURE_TENANT_ID"] = "competing-host-tenant",
            ["AZURE_AUTHORITY_HOST"] = "https://competing-authority.invalid/",
        };
        WorkloadIdentity.ApplyFlociManagedIdentity(
            modelEnv, flociResource, AzureEndpointView.Host, port, FlociAzureContainerImageTags.DefaultContainerPort, bundlePath);
        AzureIdentitySentinel.InspectEnvironment("host-workload", modelEnv, isContainer: false);

        var procEnv = ToProcessEnvironment(modelEnv);
        procEnv["ConnectionStrings__blobs"] = blobUri.ToString();
        procEnv["PATH"] = $"{decoyBin}:{Environment.GetEnvironmentVariable("PATH")}";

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

    private static async Task RunContainerWorkloadAndAssertCrossReadAsync(
        string networkName,
        string workloadDir,
        string certsDir,
        FlociAzureResource flociResource,
        int hostPort,
        Uri containerBlobUri,
        string expectedHostHash,
        CancellationToken ct)
    {
        var containerModelEnv = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["AZURE_CLIENT_ID"] = "competing-container-client",
            ["AZURE_TENANT_ID"] = "competing-container-tenant",
        };
        WorkloadIdentity.ApplyFlociManagedIdentity(
            containerModelEnv, flociResource, AzureEndpointView.Container, hostPort, FlociAzureContainerImageTags.DefaultContainerPort, "/certs/floci-azure-ca-bundle.pem");
        AzureIdentitySentinel.InspectEnvironment("container-workload", containerModelEnv, isContainer: true);

        List<string> dockerRunArgs =
        [
            "run", "--rm",
            "--network", networkName,
            "-v", $"{workloadDir}:/workload:ro",
            "-v", $"{certsDir}:/certs:ro",
            "-e", $"ConnectionStrings__blobs={containerBlobUri}",
        ];
        foreach (var (k, v) in containerModelEnv)
        {
            dockerRunArgs.Add("-e");
            dockerRunArgs.Add($"{k}={v}");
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
