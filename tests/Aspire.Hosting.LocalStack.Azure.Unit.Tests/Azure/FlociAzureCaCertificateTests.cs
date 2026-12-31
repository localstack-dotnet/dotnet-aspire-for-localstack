using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

/// <summary>When Floci's per-run CA is fetched, shared and renewed for workloads.</summary>
public sealed class FlociAzureCaCertificateTests
{
    [Test]
    public async Task Floci_BeforeResourceStarted_Stops_Waiting_Before_Ca_Fetch_When_Floci_Fails_To_Start()
    {
        using var cts = HangGuard.After(TimeSpan.FromSeconds(15));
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
    public async Task Floci_BeforeResourceStarted_Completes_With_The_Ca_Once_Floci_Becomes_Healthy()
    {
        // Positive-path verification that the BeforeResourceStarted handler completes with
        // the CA once Floci transitions from Running/Unhealthy to Healthy.
        // Floci_BeforeResourceStarted_Stops_Waiting_Before_Ca_Fetch_When_Floci_Fails_To_Start is the wait-before-fetch oracle.
        using var cts = HangGuard.After(TimeSpan.FromSeconds(30));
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
        }
        finally
        {
            await healthCheckHostedService.StopAsync(CancellationToken.None);
            await serverCts.CancelAsync();
            server.Stop();
            await serverTask;
        }
    }

    [Test]
    public async Task Floci_Ca_Fetch_Is_Shared_Survives_A_Cancelled_First_Caller_And_Is_Renewed_When_Floci_Starts_Again()
    {
        using var cts = HangGuard.After(TimeSpan.FromSeconds(30));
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
        var overtaken = floci.Resource.EnsureCaCertificateAsync(ct);
        await app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new BeforeResourceStartedEvent(floci.Resource, app.Services), ct);

        // Both callers wait for one new fetch.
        using var firstCaller = new CancellationTokenSource();
        var first = floci.Resource.EnsureCaCertificateAsync(firstCaller.Token);
        var second = floci.Resource.EnsureCaCertificateAsync(ct);
        await firstCaller.CancelAsync();
        await first.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await Assert.That(first.IsCanceled).IsTrue();

        var serverTask = server.RunAsync(serverCts.Token);
        try
        {
            await overtaken.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Assert.That(overtaken.Exception?.InnerException).IsTypeOf<InvalidOperationException>();
            await second;
            await Assert.That(server.CaFetchCount).IsEqualTo(2);
            var firstCertificate = floci.Resource.CertificateAuthorityCollection.Certificates.Single();
            await Assert.That(firstCertificate.ExportCertificatePem()).IsEqualTo(firstPem);

            // A restart keeps the host port but creates a new CA.
            var secondPem = CreateSelfSignedPem();
            server.CaPem = secondPem;
            await app.Services.GetRequiredService<IDistributedApplicationEventing>()
                .PublishAsync(new BeforeResourceStartedEvent(floci.Resource, app.Services), ct);
            await floci.Resource.EnsureCaCertificateAsync(ct);

            await Assert.That(server.CaFetchCount).IsEqualTo(3);
            await Assert.That(floci.Resource.CertificateAuthorityCollection.Certificates.Single().ExportCertificatePem()).IsEqualTo(secondPem);
            // Aspire can still hold the replaced certificate for a workload that is starting.
            await Assert.That(firstCertificate.ExportCertificatePem()).IsEqualTo(firstPem);
        }
        finally
        {
            await serverCts.CancelAsync();
            server.Stop();
            await serverTask;
        }
    }

    /// <summary>Without this limit, an AppHost whose Floci never serves HTTPS would start for ever and say nothing.</summary>
    [Test]
    public async Task Floci_That_Never_Serves_Https_Ends_The_Wait_After_Thirty_Seconds()
    {
        using var cts = HangGuard.After(TimeSpan.FromSeconds(60));
        var floci = AzureTestApplicationBuilder.CreateRunBuilder().AddFlociForAzure("floci-silent").Resource;
        var clock = new SlowMachineClock();
        floci.Clock = clock;
        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        using var server = new GateableFlociCaServer(CreateSelfSignedPem());
        var serverTask = server.RunAsync(serverCts.Token);
        var endpoint = floci.Annotations.OfType<EndpointAnnotation>().Single(static e => e.Name == FlociAzureResource.PrimaryEndpointName);
        endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "127.0.0.1", server.Port);
        await floci.EnsureCaCertificateAsync(cts.Token);

        // From here on nobody answers at the port.
        await serverCts.CancelAsync();
        server.Stop();
        await serverTask;

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => ((IAzureEmulatorBackend)floci).EnsureArmReadyAsync(cts.Token));

        await Assert.That(error!.Message).Contains("did not become ready within 30 seconds");
        await Assert.That(clock.Passed).IsEqualTo(TimeSpan.FromSeconds(30));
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

    /// <summary>Each wait of the product is over at once, and ten seconds have passed.</summary>
    private sealed class SlowMachineClock : TimeProvider
    {
        private long _ticks;

        internal TimeSpan Passed => TimeSpan.FromTicks(Interlocked.Read(ref _ticks));

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(10).Ticks);
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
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
