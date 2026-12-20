using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

public class LocalStackAzureAddressAndAuthControlTests
{
    private const string SubscriptionId = "00000000-0000-0000-0000-000000000000";
    private const string ResourceGroupName = "rg-ls-az-test";

    [Test]
    public async Task LocalStack_Dynamic_Ports_Preserve_Https_Host_And_Container_IO_And_Pin_Measured_Gaps()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(LocalStackAzureConfigurationKeys.AuthToken)))
        {
            Assert.Fail("LOCALSTACK_AUTH_TOKEN is required to run live LocalStack Azure 2026.12.0 container tests.");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        var networkName = $"ls-az-net-{Guid.NewGuid():N}";
        string? firstContainerId = null;
        string? secondContainerId = null;

        try
        {
            await AzureDockerProcess.DockerAsync(["network", "create", "--internal", networkName], cancellationToken: ct);

            var port1 = AzureDockerProcess.ReserveEphemeralLoopbackPort();
            await Assert.That(port1).IsNotEqualTo(4566);

            var accountName = $"lsaza10a{Guid.NewGuid():N}"[..16];
            var blobHost = $"{accountName}.blob.core.azure.localhost.localstack.cloud";

            firstContainerId = await StartLocalStackAzureContainerAsync(port1, ct);
            await AzureDockerProcess.DockerAsync(
                ["network", "connect", "--alias", "azure.localhost.localstack.cloud", "--alias", blobHost, networkName, firstContainerId],
                cancellationToken: ct);
            await WaitForLocalStackHealthAsync(port1, ct);

            var advertisedBlob = await ProvisionStorageAccountAsync(port1, accountName, ct);
            var hostEndpoint = AzureEndpointTranslator.TranslateForLocalStack(
                advertisedBlob, accountName, "localstack-azure", port1, AzureEndpointView.Host);
            var containerEndpoint = AzureEndpointTranslator.TranslateForLocalStack(
                advertisedBlob, accountName, "localstack-azure", port1, AzureEndpointView.Container, containerAliasRegistered: true);

            await Assert.That(hostEndpoint.LogicalUri).IsEqualTo(new Uri($"https://{blobHost}:{port1}/"));
            await Assert.That(hostEndpoint.IsLocallyConfinedWithoutPublicDns).IsFalse();
            await Assert.That(containerEndpoint.IsLocallyConfinedWithoutPublicDns).IsTrue();

            var token = await AcquireLocalOAuthTokenAsync(port1, ct);
            await VerifyHostBlobAndGapControlsAsync(port1, accountName, blobHost, hostEndpoint.LogicalUri, token, ct);
            await VerifyIsolatedContainerAliasReachabilityAsync(networkName, blobHost, port1, ct);

            // Second LocalStack Azure instance on a DIFFERENT dynamic port (P2 != P1 != 4566).
            var port2 = ReserveDistinctPort(port1);
            secondContainerId = await StartLocalStackAzureContainerAsync(port2, ct);
            await WaitForLocalStackHealthAsync(port2, ct);
            var accountName2 = $"lsaza10b{Guid.NewGuid():N}"[..16];
            var advertisedBlob2 = await ProvisionStorageAccountAsync(port2, accountName2, ct);
            var hostEndpoint2 = AzureEndpointTranslator.TranslateForLocalStack(
                advertisedBlob2, accountName2, "localstack-azure-two", port2, AzureEndpointView.Host);
            await Assert.That(hostEndpoint2.LogicalUri.Port).IsEqualTo(port2);
        }
        finally
        {
            await AzureDockerProcess.RemoveContainerQuietlyAsync(secondContainerId);
            await AzureDockerProcess.RemoveContainerQuietlyAsync(firstContainerId);
            await AzureDockerProcess.RemoveNetworkQuietlyAsync(networkName);
        }
    }

    private static async Task VerifyHostBlobAndGapControlsAsync(
        int port,
        string accountName,
        string blobHost,
        Uri logicalUri,
        string token,
        CancellationToken ct)
    {
        var payload = BuildDeterministicPayload("ls-host-seed", 4102);
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));

        using var loopbackHandler = CreateLoopbackDialHandler(port);
        using var httpClient = new HttpClient(loopbackHandler) { Timeout = TimeSpan.FromSeconds(30) };

        var blobClient = new BlobServiceClient(
            logicalUri,
            new StaticBearerCredential(token),
            new BlobClientOptions { Transport = new HttpClientTransport(httpClient) });

        var container = blobClient.GetBlobContainerClient("ls-box");
        await container.CreateIfNotExistsAsync(cancellationToken: ct);
        var blob = container.GetBlobClient("from-host.bin");
        await blob.UploadAsync(new BinaryData(payload), overwrite: true, cancellationToken: ct);
        var downloaded = await blob.DownloadContentAsync(cancellationToken: ct);
        var downloadedHash = Convert.ToHexStringLower(SHA256.HashData(downloaded.Value.Content.ToArray()));
        await Assert.That(downloadedHash).IsEqualTo(expectedHash);

        // Anonymous request must be rejected (401).
        using var anonRequest = new HttpRequestMessage(HttpMethod.Put, new Uri($"https://{blobHost}:{port}/anon-box?restype=container"));
        anonRequest.Headers.Add("x-ms-version", "2023-11-03");
        using var anonResponse = await httpClient.SendAsync(anonRequest, ct);
        await Assert.That(anonResponse.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        // Measured gap control #1: LocalStack Azure 2026.12.0 exposes no Managed Identity endpoint (404).
        using var msiResponse = await httpClient.GetAsync(
            new Uri($"https://azure.localhost.localstack.cloud:{port}/msi/token?api-version=2019-08-01&resource=https://storage.azure.com/"),
            ct);
        await Assert.That(msiResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        // Measured gap control #2: path-style 127.0.0.1:<P>/<account> routes to AWS S3 (404), not Azure Blob.
        using var plainClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var pathStyleResponse = await plainClient.GetAsync(
            new Uri($"http://127.0.0.1:{port}/{accountName}/ls-box/from-host.bin"),
            ct);
        await Assert.That(pathStyleResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    private static async Task VerifyIsolatedContainerAliasReachabilityAsync(
        string networkName,
        string blobHost,
        int port,
        CancellationToken ct)
    {
        var result = await AzureDockerProcess.RunAsync(
            "docker",
            [
                "run", "--rm",
                "--network", networkName,
                AzureDockerProcess.ContainerDotnetRuntimeImage,
                "bash", "-c",
                $"exec 3<>/dev/tcp/{blobHost}/{port} && echo CONNECTED_LOCAL_ALIAS",
            ],
            timeout: TimeSpan.FromSeconds(30),
            cancellationToken: ct);
        await Assert.That(result.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardOutput).Contains("CONNECTED_LOCAL_ALIAS");
    }

    private static int ReserveDistinctPort(int previousPort)
    {
        var candidate = AzureDockerProcess.ReserveEphemeralLoopbackPort();
        while (candidate == previousPort || candidate == 4566)
        {
            candidate = AzureDockerProcess.ReserveEphemeralLoopbackPort();
        }

        return candidate;
    }

    private static async Task<string> StartLocalStackAzureContainerAsync(int port, CancellationToken cancellationToken)
    {
        var image = $"{LocalStackAzureContainerImageTags.Image}:{LocalStackAzureContainerImageTags.Tag}";
        return await AzureDockerProcess.DockerAsync(
            [
                "run", "-d",
                "-p", $"127.0.0.1:{port}:{port}",
                "-v", "/var/run/docker.sock:/var/run/docker.sock",
                "-e", LocalStackAzureConfigurationKeys.AuthToken,
                "-e", $"{LocalStackAzureConfigurationKeys.LocalStackHost}=localhost.localstack.cloud:{port}",
                "-e", $"{LocalStackAzureConfigurationKeys.GatewayListen}=0.0.0.0:4566,0.0.0.0:{port}",
                image,
            ],
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task WaitForLocalStackHealthAsync(int port, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var url = new Uri($"http://127.0.0.1:{port}/_localstack/health");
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
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(60),
            $"LocalStack Azure on port {port}",
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ProvisionStorageAccountAsync(int port, string accountName, CancellationToken cancellationToken)
    {
        using var handler = CreateLoopbackDialHandler(port);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };

        using var rgContent = new StringContent("""{"location":"eastus"}""", Encoding.UTF8, "application/json");
        using var rgResponse = await client.PutAsync(
            new Uri($"https://azure.localhost.localstack.cloud:{port}/subscriptions/{SubscriptionId}/resourcegroups/{ResourceGroupName}?api-version=2022-09-01"),
            rgContent,
            cancellationToken).ConfigureAwait(false);
        rgResponse.EnsureSuccessStatusCode();

        using var saContent = new StringContent(
            """{"location":"eastus","kind":"StorageV2","sku":{"name":"Standard_LRS"},"properties":{"allowSharedKeyAccess":false}}""",
            Encoding.UTF8,
            "application/json");
        using var saResponse = await client.PutAsync(
            new Uri($"https://azure.localhost.localstack.cloud:{port}/subscriptions/{SubscriptionId}/resourceGroups/{ResourceGroupName}/providers/Microsoft.Storage/storageAccounts/{accountName}?api-version=2023-05-01"),
            saContent,
            cancellationToken).ConfigureAwait(false);
        saResponse.EnsureSuccessStatusCode();

        string? blobEndpoint = null;
        await AzureDockerProcess.WaitUntilAsync(
            async ct =>
            {
                using var poll = await client.GetAsync(
                    new Uri($"https://azure.localhost.localstack.cloud:{port}/subscriptions/{SubscriptionId}/resourceGroups/{ResourceGroupName}/providers/Microsoft.Storage/storageAccounts/{accountName}?api-version=2023-05-01"),
                    ct).ConfigureAwait(false);
                if (!poll.IsSuccessStatusCode)
                {
                    return false;
                }

                var json = await poll.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var props = doc.RootElement.GetProperty("properties");
                if (!string.Equals(props.GetProperty("provisioningState").GetString(), "Succeeded", StringComparison.Ordinal))
                {
                    return false;
                }

                blobEndpoint = props.GetProperty("primaryEndpoints").GetProperty("blob").GetString();
                return !string.IsNullOrWhiteSpace(blobEndpoint);
            },
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(45),
            $"LocalStack Azure storage account '{accountName}'",
            cancellationToken).ConfigureAwait(false);

        return blobEndpoint!;
    }

    private static async Task<string> AcquireLocalOAuthTokenAsync(int port, CancellationToken cancellationToken)
    {
        using var handler = CreateLoopbackDialHandler(port);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = "local-test-client",
            ["client_secret"] = "local-test-secret",
            ["scope"] = "https://storage.azure.com/.default",
        });

        using var response = await client.PostAsync(
            new Uri($"https://azure.localhost.localstack.cloud:{port}/{SubscriptionId}/oauth2/v2.0/token"),
            form,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("access_token").GetString()!;
    }

    private static SocketsHttpHandler CreateLoopbackDialHandler(int localPort) =>
        new()
        {
            AllowAutoRedirect = false,
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, localPort, ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };

    private static byte[] BuildDeterministicPayload(string seed, int length)
    {
        var result = new byte[length];
        var seedBytes = Encoding.UTF8.GetBytes(seed);
        for (var i = 0; i < length; i++)
        {
            result[i] = (byte)((seedBytes[i % seedBytes.Length] + (i * 31) + (i / 17)) & 0xFF);
        }

        return result;
    }

    private sealed class StaticBearerCredential(string token) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(token, DateTimeOffset.UtcNow.AddMinutes(30));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AccessToken(token, DateTimeOffset.UtcNow.AddMinutes(30)));
    }
}
