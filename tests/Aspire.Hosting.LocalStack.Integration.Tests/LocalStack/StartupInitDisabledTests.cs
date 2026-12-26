using System.Net.Sockets;
using System.Text;
using Amazon.Runtime;
using Amazon.SimpleEmail;
using Amazon.SimpleEmail.Model;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

public sealed class StartupInitDisabledTests
{
    private const string OrdinaryAccessKeyId = "ordinary-synthetic-id";
    private const string OrdinarySecretAccessKey = "ordinary-synthetic-secret";
    private const string OrdinaryRegion = "eu-west-1";
    private const string EmailIdentity = "no-reply@example.com";

    [Test]
    [Timeout(120_000)]
    public async Task Unguarded_Seeder_With_Emulator_Disabled_Receives_Ordinary_Configuration_And_Hits_Recording_Boundary(
        CancellationToken cancellationToken)
    {
        await using var recorder = SesRecordingServer.Start();
        using var acceptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var recordTask = recorder.AcceptOnceAsync(acceptCts.Token);
        try
        {
            await using var builder = await DistributedApplicationTestingBuilder
                .CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
                    ["Aspire:Hosting:LocalStack:Enabled=false"], cancellationToken);

            var localStack = builder.AddLocalStack("localstack");
            await Assert.That(localStack.Resource.IsEnabled).IsFalse();

            // Check an unconfigured unguarded seeder does not receive emulator settings and would target real AWS.
            await AssertUnconfiguredSeederWouldReachAwsAsync(builder, localStack, cancellationToken);

            var recordedSeeder = builder.AddProbeSeederProject("seeder-unguarded", EmailIdentity)
                .WithReference(localStack)
                .WithEnvironment("AWS_ACCESS_KEY_ID", OrdinaryAccessKeyId)
                .WithEnvironment("AWS_SECRET_ACCESS_KEY", OrdinarySecretAccessKey)
                .WithEnvironment("AWS_REGION", OrdinaryRegion)
                .WithEnvironment("AWS_ENDPOINT_URL", recorder.Endpoint.ToString());

            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);

            var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
            var result = await notifications.WaitForResourceAsync(recordedSeeder.Resource.Name,
                update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal),
                cancellationToken);
            await Assert.That(result.Snapshot.ExitCode).IsEqualTo(0);

            var startedEnv = result.Snapshot.EnvironmentVariables.Where(entry => entry.IsFromSpec)
                .ToDictionary(entry => entry.Name, entry => entry.Value ?? string.Empty, StringComparer.Ordinal);
            await Assert.That(startedEnv.Keys.Where(static key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEmpty();
            await Assert.That(startedEnv["AWS_ACCESS_KEY_ID"]).IsEqualTo(OrdinaryAccessKeyId);
            await Assert.That(startedEnv["AWS_REGION"]).IsEqualTo(OrdinaryRegion);

            var request = await recordTask;
            await Assert.That(request).IsNotNull();
            await Assert.That(request!.Authorization).Contains($"Credential={OrdinaryAccessKeyId}/");
            await Assert.That(request.Authorization).Contains($"/{OrdinaryRegion}/ses/aws4_request");
            await Assert.That(request.Body).Contains("Action=VerifyEmailIdentity");
            await Assert.That(request.Body).Contains(Uri.EscapeDataString(EmailIdentity));
        }
        finally
        {
            if (!recordTask.IsCompleted)
            {
                await acceptCts.CancelAsync();
                recorder.Stop();
                _ = await recordTask;
            }
        }
    }

    [Test]
    [Timeout(60_000)]
    public async Task Guarded_Seeder_Is_Absent_From_Model_When_Disabled(CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
                ["Aspire:Hosting:LocalStack:Enabled=false"], cancellationToken);

        var localStack = builder.AddLocalStack("localstack");

        if (localStack.Resource.IsEnabled)
        {
            builder.AddProbeSeederProject("seeder-project", EmailIdentity)
                .WaitFor(localStack);
        }

        await using var app = await builder.BuildAsync(cancellationToken);
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();

        await Assert.That(localStack.Resource.IsEnabled).IsFalse();
        await Assert.That(model.Resources.Select(static resource => resource.Name)).DoesNotContain("localstack");
        await Assert.That(model.Resources.Select(static resource => resource.Name)).DoesNotContain("seeder-project");
    }

    [Test]
    [Timeout(60_000)]
    public async Task Guarded_Seeder_Is_Absent_From_Published_Manifest(CancellationToken cancellationToken)
    {
        await AssertManifestExcludesGuardedSeedersAsync(enabled: false, cancellationToken);
        await AssertManifestExcludesGuardedSeedersAsync(enabled: true, cancellationToken);
    }

    private static async Task AssertManifestExcludesGuardedSeedersAsync(bool enabled, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("startup-init-manifest-");
        try
        {
            var path = Path.Combine(directory.FullName, "manifest.json");
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--publisher", "manifest", "--output-path", path],
                ProjectDirectory = directory.FullName,
                DisableDashboard = true,
            });
            builder.AddParameter("visible-input", "non-sensitive-control", publishValueAsDefault: true);

            var localStack = builder.AddLocalStack("localstack", options => options.WithEnabled(enabled));

            if (localStack.Resource.IsEnabled && builder.ExecutionContext.IsRunMode)
            {
                builder.AddExecutable("seeder-run-only", "dotnet", directory.FullName, "--info")
                    .WaitFor(localStack);
            }

            if (localStack.Resource.IsEnabled)
            {
                builder.AddExecutable("seeder-excluded", "dotnet", directory.FullName, "--info")
                    .WaitFor(localStack)
                    .ExcludeFromManifest();
            }

            await using var app = builder.Build();
            await app.RunAsync(cancellationToken);

            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, cancellationToken));
            var resources = document.RootElement.GetProperty("resources");
            await Assert.That(resources.TryGetProperty("visible-input", out _)).IsTrue();
            await Assert.That(resources.TryGetProperty("localstack", out _)).IsFalse();
            await Assert.That(resources.TryGetProperty("seeder-run-only", out _)).IsFalse();
            await Assert.That(resources.TryGetProperty("seeder-excluded", out _)).IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task AssertUnconfiguredSeederWouldReachAwsAsync(
        IDistributedApplicationTestingBuilder builder, IResourceBuilder<LocalStackResource> localStack, CancellationToken cancellationToken)
    {
        var unconfigured = builder.AddProbeSeederProject("seeder-unconfigured", EmailIdentity)
            .WithReference(localStack);
        var unconfiguredEnvironment = new EnvironmentCallbackContext(builder.ExecutionContext, unconfigured.Resource);
        foreach (var annotation in unconfigured.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(unconfiguredEnvironment);
        }

        await Assert.That(unconfiguredEnvironment.EnvironmentVariables.Keys.Where(IsEmulatorOrAwsKey)).IsEmpty();

        using var blockedClient = new AmazonSimpleEmailServiceClient(
            new BasicAWSCredentials(OrdinaryAccessKeyId, OrdinarySecretAccessKey),
            new AmazonSimpleEmailServiceConfig { RegionEndpoint = RegionEndpoint.GetBySystemName(OrdinaryRegion), MaxErrorRetry = 0 });
        var blocked = await Assert.That(async () => await blockedClient.VerifyEmailIdentityAsync(
                new VerifyEmailIdentityRequest { EmailAddress = EmailIdentity }, cancellationToken))
            .ThrowsExactly<EgressBlockedException>();
        await Assert.That(blocked?.Message).Contains($"email.{OrdinaryRegion}.amazonaws.com");

        // Remove the unconfigured resource so only the recorder-backed unguarded seeder launches.
        builder.Resources.Remove(unconfigured.Resource);
    }

    private static bool IsEmulatorOrAwsKey(string key) =>
        key.StartsWith("LocalStack__", StringComparison.Ordinal)
        || key.StartsWith("AWS_", StringComparison.Ordinal)
        || key.StartsWith("AWS__", StringComparison.Ordinal);

    private sealed record RecordedSesRequest(string Authorization, string Body);

    private sealed class SesRecordingServer : IAsyncDisposable
    {
        private const string ResponseXml =
            """<VerifyEmailIdentityResponse xmlns="http://ses.amazonaws.com/doc/2010-12-01/"><ResponseMetadata><RequestId>00000000-0000-0000-0000-000000000000</RequestId></ResponseMetadata></VerifyEmailIdentityResponse>""";

        private readonly TcpListener _listener;

        private SesRecordingServer(TcpListener listener)
        {
            _listener = listener;
            Endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        }

        internal Uri Endpoint { get; }

        internal static SesRecordingServer Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return new SesRecordingServer(listener);
        }

        internal void Stop() => _listener.Stop();

        public ValueTask DisposeAsync()
        {
            _listener.Stop();
            return ValueTask.CompletedTask;
        }

        internal async Task<RecordedSesRequest?> AcceptOnceAsync(CancellationToken cancellationToken)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested
                && ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return null;
            }

            using var ownedClient = client;
            await using var stream = ownedClient.GetStream();
            var requestText = await ReadHttpRequestAsync(stream, cancellationToken);
            var headerEnd = requestText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var headers = headerEnd >= 0 ? requestText[..headerEnd] : requestText;
            var body = headerEnd >= 0 ? requestText[(headerEnd + 4)..] : string.Empty;
            var authorization = headers.Split("\r\n")
                .FirstOrDefault(static line => line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)) ?? string.Empty;

            var bodyBytes = Encoding.UTF8.GetBytes(ResponseXml);
            var responseHeader =
                $"HTTP/1.1 200 OK\r\nContent-Type: text/xml\r\nContent-Length: {bodyBytes.Length.ToString(CultureInfo.InvariantCulture)}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(responseHeader), cancellationToken);
            await stream.WriteAsync(bodyBytes, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            return new RecordedSesRequest(authorization, body);
        }

        private static async Task<string> ReadHttpRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            var headerEnd = -1;
            var contentLength = 0;

            while (true)
            {
                var read = await stream.ReadAsync(chunk, cancellationToken);

                if (read == 0)
                {
                    break;
                }

                await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
                var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);

                if (headerEnd < 0)
                {
                    headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);

                    if (headerEnd >= 0)
                    {
                        var lengthLine = text[..headerEnd].Split("\r\n")
                            .FirstOrDefault(static line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));

                        if (lengthLine is not null && int.TryParse(lengthLine["Content-Length:".Length..].Trim(), CultureInfo.InvariantCulture, out var parsed))
                        {
                            contentLength = parsed;
                        }
                    }
                }

                if (headerEnd >= 0 && buffer.Length >= headerEnd + 4 + contentLength)
                {
                    return text;
                }
            }

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
    }
}
