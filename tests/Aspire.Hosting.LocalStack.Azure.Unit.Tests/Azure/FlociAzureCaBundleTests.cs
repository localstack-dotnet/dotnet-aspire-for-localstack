using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Aspire.Hosting.LocalStack.Azure.Floci;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

/// <summary>When Floci's per-run CA is fetched, shared, renewed, and written for workloads.</summary>
public class FlociAzureCaBundleTests
{
    [Test]
    public async Task Floci_BeforeResourceStarted_Stops_Waiting_Before_Ca_Fetch_When_Floci_Fails_To_Start()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = cts.Token;

        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-b4");
        var blobs = builder.AddAzureStorage("storage-b4").AddBlobs("blobs-b4");
        var worker = builder.AddExecutable("worker-b4", "dotnet", ".").WithReference(blobs);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();

        // Publish Floci as FailedToStart without allocating its endpoint.
        await notifications.PublishUpdateAsync(floci.Resource, static snapshot => snapshot with
        {
            State = KnownResourceStates.FailedToStart,
        });

        var ex = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            eventing.PublishAsync(new BeforeResourceStartedEvent(worker.Resource, app.Services), ct));
        await Assert.That(ex!.Message).Contains("Stopped waiting for resource 'floci-b4' to become healthy");
    }

    [Test]
    public async Task Floci_BeforeResourceStarted_Completes_And_Writes_Ca_Bundle_Once_Floci_Becomes_Healthy()
    {
        // Positive-path verification that the BeforeResourceStarted handler completes and writes
        // the scoped CA bundle once Floci transitions from Running/Unhealthy to Healthy.
        // Floci_BeforeResourceStarted_Stops_Waiting_Before_Ca_Fetch_When_Floci_Fails_To_Start is the wait-before-fetch oracle.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;

        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-b4-ok");
        var blobs = builder.AddAzureStorage("storage-b4-ok").AddBlobs("blobs-b4-ok");
        var worker = builder.AddExecutable("worker-b4-ok", "dotnet", ".").WithReference(blobs);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var server = new GateableFlociCaServer(CreateSelfSignedPem());
        var serverTask = server.RunAsync(serverCts.Token);
        var endpointAnnotation = floci.Resource.Annotations.OfType<EndpointAnnotation>()
            .Single(static e => string.Equals(e.Name, FlociAzureResource.PrimaryEndpointName, StringComparison.Ordinal));
        endpointAnnotation.AllocatedEndpoint = new AllocatedEndpoint(endpointAnnotation, "127.0.0.1", server.Port);

        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();
        var healthCheckHostedService = app.Services.GetServices<IHostedService>()
            .Single(static svc => string.Equals(svc.GetType().Name, "ResourceHealthCheckService", StringComparison.Ordinal));

        await healthCheckHostedService.StartAsync(ct);
        try
        {
            await notifications.PublishUpdateAsync(floci.Resource, static snapshot => snapshot with
            {
                State = KnownResourceStates.Running,
            });

            await WaitForHealthStatusAsync(notifications, floci.Resource.Name, HealthStatus.Unhealthy, ct);

            var startedTask = eventing.PublishAsync(new BeforeResourceStartedEvent(worker.Resource, app.Services), ct);
            server.AllowHealthy();
            await startedTask;

            await Assert.That(server.CaFetchCount).IsGreaterThanOrEqualTo(1);
            await Assert.That(floci.Resource.CertificateAuthorityCollection.Certificates.Count).IsEqualTo(1);
            await Assert.That(File.Exists(floci.Resource.HostScopedCaBundlePath)).IsTrue();
        }
        finally
        {
            await healthCheckHostedService.StopAsync(CancellationToken.None);
            await serverCts.CancelAsync();
            server.Stop();
            await serverTask;
            floci.Resource.CleanupScopedCaBundleDirectory();
        }
    }

    [Test]
    public async Task Floci_Ca_Write_Is_Shared_Survives_A_Cancelled_First_Caller_And_Is_Renewed_When_Floci_Starts_Again()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;

        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-ca");
        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var firstPem = CreateSelfSignedPem();
        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var server = new GateableFlociCaServer(firstPem);
        var endpointAnnotation = floci.Resource.Annotations.OfType<EndpointAnnotation>()
            .Single(static e => string.Equals(e.Name, FlociAzureResource.PrimaryEndpointName, StringComparison.Ordinal));
        endpointAnnotation.AllocatedEndpoint = new AllocatedEndpoint(endpointAnnotation, "127.0.0.1", server.Port);

        // The server does not answer until RunAsync. This fetch is still running when Floci starts again.
        var overtaken = floci.Resource.EnsureCaBundleWrittenAsync(ct);
        await app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new BeforeResourceStartedEvent(floci.Resource, app.Services), ct);

        // Both callers wait for one new fetch.
        using var firstCaller = new CancellationTokenSource();
        var first = floci.Resource.EnsureCaBundleWrittenAsync(firstCaller.Token);
        var second = floci.Resource.EnsureCaBundleWrittenAsync(ct);
        await firstCaller.CancelAsync();
        await ((Task)first).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await Assert.That(first.IsCanceled).IsTrue();

        var serverTask = server.RunAsync(serverCts.Token);
        try
        {
            await ((Task)overtaken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Assert.That(overtaken.Exception?.InnerException).IsTypeOf<InvalidOperationException>();
            var bundlePath = await second;
            await Assert.That(server.CaFetchCount).IsEqualTo(2);
            await Assert.That(await File.ReadAllTextAsync(bundlePath, ct)).Contains(firstPem);
            var firstCertificate = floci.Resource.CertificateAuthorityCollection.Certificates.Single();

            // A restart keeps the host port but creates a new CA.
            var secondPem = CreateSelfSignedPem();
            server.CaPem = secondPem;
            await app.Services.GetRequiredService<IDistributedApplicationEventing>()
                .PublishAsync(new BeforeResourceStartedEvent(floci.Resource, app.Services), ct);
            bundlePath = await floci.Resource.EnsureCaBundleWrittenAsync(ct);

            await Assert.That(server.CaFetchCount).IsEqualTo(3);
            await Assert.That(await File.ReadAllTextAsync(bundlePath, ct)).Contains(secondPem).And.DoesNotContain(firstPem);
            await Assert.That(floci.Resource.CertificateAuthorityCollection.Certificates.Single().ExportCertificatePem()).IsEqualTo(secondPem);
            // Aspire can still hold the replaced certificate for a workload that is starting.
            await Assert.That(firstCertificate.ExportCertificatePem()).IsEqualTo(firstPem);
        }
        finally
        {
            await serverCts.CancelAsync();
            server.Stop();
            await serverTask;
            floci.Resource.CleanupScopedCaBundleDirectory();
        }
    }

    [Test]
    public async Task Floci_Bundle_Directory_And_File_Use_0755_And_0644_Permissions_On_Unix()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.Test("Windows has no Unix file modes.");
            return;
        }

        var floci = new FlociAzureResource("perm-test", new FlociAzureHostingOptions());
        try
        {
            var dir = floci.ScopedCaBundleDirectory;
            var dirMode = File.GetUnixFileMode(dir);
            const UnixFileMode expectedDirMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            await Assert.That(dirMode).IsEqualTo(expectedDirMode);

            var samplePem = CreateSelfSignedPem();
            var bundlePath = await FlociAzureCaTrust.StageScopedCaBundleAsync(dir, samplePem, CancellationToken.None);
            var fileMode = File.GetUnixFileMode(bundlePath);
            const UnixFileMode expectedFileMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            await Assert.That(fileMode).IsEqualTo(expectedFileMode);
        }
        finally
        {
            floci.CleanupScopedCaBundleDirectory();
        }
    }

    private static async Task WaitForHealthStatusAsync(
        ResourceNotificationService notifications,
        string resourceName,
        HealthStatus expectedStatus,
        CancellationToken ct)
    {
        await foreach (var update in notifications.WatchAsync(ct).ConfigureAwait(false))
        {
            if (string.Equals(update.Resource.Name, resourceName, StringComparison.Ordinal)
                && update.Snapshot.HealthStatus == expectedStatus)
            {
                return;
            }
        }

        throw new TimeoutException($"Resource '{resourceName}' did not reach health status '{expectedStatus}'.");
    }

    private static string CreateSelfSignedPem()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=unit-test-ca", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return cert.ExportCertificatePem();
    }

    private sealed class GateableFlociCaServer : IDisposable
    {
        private readonly TcpListener _listener;
        private int _healthy;
        private int _caFetchCount;

        public GateableFlociCaServer(string caPem)
        {
            CaPem = caPem;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }

        public int Port { get; }

        public string CaPem { get; set; }

        public int CaFetchCount => Volatile.Read(ref _caFetchCount);

        public void AllowHealthy() => Interlocked.Exchange(ref _healthy, 1);

        public void Stop() => _listener.Stop();

        public void Dispose() => _listener.Dispose();

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient? client = null;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                    await HandleClientAsync(client, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or IOException)
                {
                    client?.Dispose();
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using (client)
            await using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true))
            {
                var requestLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrEmpty(requestLine))
                {
                    return;
                }

                string? headerLine;
                do
                {
                    headerLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                }
                while (!string.IsNullOrEmpty(headerLine));

                var parts = requestLine.Split(' ');
                var path = parts.Length > 1 ? parts[1] : "/";
                if (string.Equals(path, "/_floci/tls-cert", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _caFetchCount);
                    await WriteResponseAsync(stream, "200 OK", "application/x-pem-file", CaPem, cancellationToken).ConfigureAwait(false);
                    return;
                }

                var isHealthy = Volatile.Read(ref _healthy) == 1;
                await WriteResponseAsync(
                    stream,
                    isHealthy ? "200 OK" : "503 Service Unavailable",
                    "application/json",
                    isHealthy ? """{"status":"UP"}""" : """{"status":"DOWN"}""",
                    cancellationToken).ConfigureAwait(false);
            }
        }

        private static async Task WriteResponseAsync(
            NetworkStream stream,
            string status,
            string contentType,
            string body,
            CancellationToken cancellationToken)
        {
            var bodyBytes = Encoding.UTF8.GetBytes(body);
            var headers = $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(headers);
            await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
