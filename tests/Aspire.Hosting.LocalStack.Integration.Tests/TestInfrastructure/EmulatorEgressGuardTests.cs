using System.Net.Sockets;
using System.Text;
using Amazon.Runtime;
using Amazon.Runtime.Endpoints;
using Amazon.Runtime.Internal;
using Amazon.SimpleNotificationService.Model;
using NSubstitute;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Proves the egress guard offline. A request goes to a stub transport that records it and fails at once, or to a loopback stub
/// server, so no test here opens a connection outside this machine even when the guard is missing. The class shares the
/// integration constraint, because its tests change the process-wide proxy settings.
/// </summary>
[NotInParallel("IntegrationTests")]
public class EmulatorEgressGuardTests
{
    private const string AccessKeyId = "AKIAEGRESSGUARD0001";
    private const string SecretAccessKey = "synthetic-egress-guard-secret";
    private const string RegionalSnsHost = "sns.ap-southeast-1.amazonaws.com";
    private const string RegisteredEmulator = "http://emulator-a:4566/";
    private const string RedirectHost = "egress-redirect.localhost";
    private const string UnusedLoopbackUrl = "http://127.0.0.1:9/";

    private IWebProxy? _previousProxy;

    [Before(Test)]
    public void UseDirectTransportByDefault()
    {
        _previousProxy = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new WebProxy();
    }

    [After(Test)]
    public void RestoreDefaultProxy()
    {
        if (_previousProxy is { } proxy)
        {
            HttpClient.DefaultProxy = proxy;
        }
    }

    [Test]
    public async Task RegionEndpoint_Assignment_Should_Move_A_Service_Url_Client_To_The_Regional_Aws_Host()
    {
        // The premise of the guard: a region assigned after a service URL clears the URL, so without the guard the request
        // would leave the emulator. Only the endpoint is resolved; nothing is sent.
        using var client = CreateSnsClient(ServiceUrlConfig(UnusedLoopbackUrl));
        var config = (ClientConfig)client.Config;
        config.RegionEndpoint = RegionEndpoint.APSoutheast1;

        var endpoint = config.DetermineServiceOperationEndpoint(new ServiceOperationEndpointParameters(new CreateTopicRequest { Name = "egress" }));

        await Assert.That(config.ServiceURL).IsNull();
        await Assert.That(new Uri(endpoint.URL).Host).IsEqualTo(RegionalSnsHost);
    }

    [Test]
    public async Task Guard_Should_Stop_A_Request_To_A_Non_Emulator_Host_Before_Sending(CancellationToken cancellationToken)
    {
        using var transport = new RecordingHttpClientFactory();
        EmulatorEgressGuard.AllowOfflineStub(transport);
        using var client = CreateSnsClient(ServiceUrlConfig(UnusedLoopbackUrl, transport));
        ((ClientConfig)client.Config).RegionEndpoint = RegionEndpoint.APSoutheast1;

        var blocked = await Assert.That(async () => await client.CreateTopicAsync("egress", cancellationToken))
            .ThrowsExactly<EgressBlockedException>();

        await Assert.That(transport.Requests).IsEqualTo(0);
        await Assert.That(blocked?.Message).Contains("the SNS client's");
        await Assert.That(blocked?.Message).Contains("CreateTopic");
        await Assert.That(blocked?.Message).Contains($"{RegionalSnsHost}:443");
    }

    [Test]
    public async Task Blocked_Message_Should_Name_No_Credential(CancellationToken cancellationToken)
    {
        using var transport = new RecordingHttpClientFactory();
        EmulatorEgressGuard.AllowOfflineStub(transport);
        using var client = CreateSnsClient(new AmazonSimpleNotificationServiceConfig { RegionEndpoint = RegionEndpoint.APSoutheast1, HttpClientFactory = transport });

        var blocked = await Assert.That(async () => await client.CreateTopicAsync("egress", cancellationToken))
            .ThrowsExactly<EgressBlockedException>();

        await Assert.That(blocked?.Message).DoesNotContain(AccessKeyId);
        await Assert.That(blocked?.Message).DoesNotContain(SecretAccessKey);
    }

    [Test]
    public async Task Guard_Should_Let_A_Loopback_Request_Reach_The_Transport(CancellationToken cancellationToken)
    {
        using var transport = new RecordingHttpClientFactory();
        EmulatorEgressGuard.AllowOfflineStub(transport);
        using var client = CreateSnsClient(ServiceUrlConfig(UnusedLoopbackUrl, transport));

        var reached = await Assert.That(async () => await client.CreateTopicAsync("egress", cancellationToken))
            .ThrowsExactly<NotSupportedException>();

        await Assert.That(reached?.Message).IsEqualTo(StubHandler.ReachedMessage);
        await Assert.That(transport.Requests).IsEqualTo(1);
    }

    [Test]
    public async Task Guard_Should_Let_A_Request_Through_A_Registered_Emulator_Proxy_Reach_It(CancellationToken cancellationToken)
    {
        // The real SDK transport sends the request for the AWS host to the proxy, here a loopback stub registered as the emulator.
        await LoopbackServer.RunAsync(_ => new Reply(404, null), async emulator =>
        {
            using var registration = EmulatorEgressGuard.Allow(emulator.Endpoint);
            using var client = CreateSnsClient(ProxiedConfig(emulator.Endpoint.Port));

            var failure = await Assert.That(async () => await client.CreateTopicAsync("egress", cancellationToken)).Throws<Exception>();

            await Assert.That(failure).IsNotTypeOf<EgressBlockedException>();
            await Assert.That(emulator.RequestLines.Distinct(StringComparer.Ordinal).ToArray())
                .IsEquivalentTo(["POST http://sns.eu-central-1.amazonaws.com/ HTTP/1.1"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        });
    }

    [Test]
    public async Task Guard_Should_Keep_Allowing_Both_Clients_That_Share_A_Config_And_Default_Proxy()
    {
        var config = new AmazonSimpleNotificationServiceConfig();
        var target = new Uri(UnusedLoopbackUrl);
        var first = new EmulatorEgressGuard();
        var second = new EmulatorEgressGuard();
        using var starting = new Barrier(2);
        using var pinning = new Barrier(2);
        var proxy = Substitute.For<IWebProxy>();
        proxy.IsBypassed(target).Returns(true);
        // Let competing wrapper constructors meet here after both read the unset proxy. If installation
        // is serialized, only the first check constructs a wrapper, and the bounded wait lets it finish.
        proxy.Credentials.Returns(_ =>
        {
            pinning.SignalAndWait(TimeSpan.FromSeconds(2));
            return null;
        });
        HttpClient.DefaultProxy = proxy;

        await Task.WhenAll(CheckFirstRequestAsync(first), CheckFirstRequestAsync(second));

        await Assert.That(() => Decide(config, target, guard: first)).ThrowsNothing();
        await Assert.That(() => Decide(config, target, guard: second)).ThrowsNothing();

        Task CheckFirstRequestAsync(EmulatorEgressGuard guard) =>
            Task.Factory.StartNew(() =>
            {
                starting.SignalAndWait();
                Decide(config, target, guard: guard);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    [Test]
    public async Task Guard_Should_Refuse_A_Replacement_Proxy_On_A_Reused_Client(CancellationToken cancellationToken)
    {
        await LoopbackServer.RunAsync(_ => new Reply(404, null), firstProxy =>
            LoopbackServer.RunAsync(_ => new Reply(404, null), async replacement =>
            {
                using var firstRegistration = EmulatorEgressGuard.Allow(firstProxy.Endpoint);
                using var replacementRegistration = EmulatorEgressGuard.Allow(replacement.Endpoint);
                var config = ServiceUrlConfig(UnusedLoopbackUrl);
                config.ProxyHost = firstProxy.Endpoint.Host;
                config.ProxyPort = firstProxy.Endpoint.Port;
                using var client = CreateSnsClient(config);

                await Assert.That(() => client.CreateTopicAsync("egress", cancellationToken)).Throws<Exception>();
                await Assert.That(firstProxy.RequestLines.Count).IsEqualTo(1);

                firstRegistration.Dispose();
                config.ProxyPort = replacement.Endpoint.Port;

                var failure = await Assert.That(() => client.CreateTopicAsync("egress", cancellationToken)).Throws<Exception>();
                await Assert.That(firstProxy.RequestLines.Count).IsEqualTo(1);
                await Assert.That(replacement.RequestLines).IsEmpty();
                await Assert.That(failure).IsTypeOf<EgressBlockedException>();
                await Assert.That(failure?.Message).Contains("proxy changed");
            }));
    }

    [Test]
    public async Task Guard_Should_Require_Registration_Of_The_Sdk_Proxy_Even_For_A_Registered_Target(CancellationToken cancellationToken)
    {
        await LoopbackServer.RunAsync(_ => new Reply(404, null), async proxy =>
        {
            var target = new Uri("http://sdk-proxy-target.localhost:9876/");
            using var targetRegistration = EmulatorEgressGuard.Allow(target);
            var config = ServiceUrlConfig(target.AbsoluteUri);
            config.ProxyHost = proxy.Endpoint.Host;
            config.ProxyPort = proxy.Endpoint.Port;
            using var client = CreateSnsClient(config);

            var failure = await Assert.That(() => client.CreateTopicAsync("egress", cancellationToken)).Throws<Exception>();
            await Assert.That(proxy.RequestLines).IsEmpty();
            await Assert.That(failure).IsTypeOf<EgressBlockedException>();
            await Assert.That(failure?.Message).Contains("proxy that is not a registered emulator");
        });
    }

    [Test]
    public async Task Guard_Should_Require_Registration_Of_The_Default_Proxy_Even_For_A_Registered_Target(CancellationToken cancellationToken)
    {
        await LoopbackServer.RunAsync(_ => new Reply(404, null), async proxy =>
        {
            var target = new Uri("http://proxy-target.localhost:9876/");
            using var targetRegistration = EmulatorEgressGuard.Allow(target);
            var previousProxy = HttpClient.DefaultProxy;
            HttpClient.DefaultProxy = new WebProxy(proxy.Endpoint);
            try
            {
                using var client = CreateSnsClient(ServiceUrlConfig(target.AbsoluteUri));

                await Assert.That(() => client.CreateTopicAsync("egress", cancellationToken)).ThrowsExactly<EgressBlockedException>();
                await Assert.That(proxy.RequestLines).IsEmpty();

                using var proxyRegistration = EmulatorEgressGuard.Allow(proxy.Endpoint);
                var reached = await Assert.That(() => client.CreateTopicAsync("egress", cancellationToken)).Throws<Exception>();

                await Assert.That(reached).IsNotTypeOf<EgressBlockedException>();
                await Assert.That(proxy.RequestLines)
                    .IsEquivalentTo(["POST http://proxy-target.localhost:9876/ HTTP/1.1"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
            }
            finally
            {
                HttpClient.DefaultProxy = previousProxy;
            }
        });
    }

    [Test]
    public async Task Bound_Client_Should_Keep_Its_Pinned_Default_Proxy_After_The_Default_Changes(CancellationToken cancellationToken)
    {
        await LoopbackServer.RunAsync(_ => new Reply(404, null), pinned =>
            LoopbackServer.RunAsync(_ => new Reply(404, null), async replacement =>
            {
                var target = new Uri("http://pinned-proxy-target.localhost:9876/");
                using var targetRegistration = EmulatorEgressGuard.Allow(target);
                using var pinnedRegistration = EmulatorEgressGuard.Allow(pinned.Endpoint);
                HttpClient.DefaultProxy = new WebProxy(pinned.Endpoint);
                using var client = CreateSnsClient(ServiceUrlConfig(target.AbsoluteUri));

                var first = await Assert.That(() => client.CreateTopicAsync("egress", cancellationToken)).Throws<Exception>();
                await Assert.That(first).IsNotTypeOf<EgressBlockedException>();

                // The replacement is not a registered emulator, so it must never become the bound client's first hop.
                HttpClient.DefaultProxy = new WebProxy(replacement.Endpoint);

                var second = await Assert.That(() => client.CreateTopicAsync("egress", cancellationToken)).Throws<Exception>();
                await Assert.That(second).IsNotTypeOf<EgressBlockedException>();
                await Assert.That(replacement.RequestLines).IsEmpty();
                await Assert.That(pinned.RequestLines).IsEquivalentTo(
                    ["POST http://pinned-proxy-target.localhost:9876/ HTTP/1.1", "POST http://pinned-proxy-target.localhost:9876/ HTTP/1.1"],
                    TUnit.Assertions.Enums.CollectionOrdering.Matching);
            }));
    }

    [Test]
    public async Task Guard_Should_Check_The_Composed_Request_Uri_Against_The_Default_Proxy()
    {
        var proxy = Substitute.For<IWebProxy>();
        proxy.GetProxy(Arg.Is<Uri>(uri => uri.OriginalString.EndsWith("/operation", StringComparison.Ordinal)))
            .Returns(new Uri("http://127.0.0.1:10/"));
        HttpClient.DefaultProxy = proxy;

        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig(), new Uri(UnusedLoopbackUrl), "/operation"))
            .ThrowsExactly<EgressBlockedException>();
    }

    [Test]
    public async Task Guard_Should_Refuse_An_Unknown_Factory_Even_For_Loopback(CancellationToken cancellationToken)
    {
        using var transport = new RecordingHttpClientFactory();
        using var client = CreateSnsClient(ServiceUrlConfig(UnusedLoopbackUrl, transport));

        var blocked = await Assert.That(() => client.CreateTopicAsync("egress", cancellationToken)).ThrowsExactly<EgressBlockedException>();

        await Assert.That(blocked?.Message).Contains("HttpClientFactory");
        await Assert.That(transport.Requests).IsEqualTo(0);
    }

    [Test]
    public async Task Registered_Emulator_Should_Require_The_Same_Scheme()
    {
        using var registration = EmulatorEgressGuard.Allow(new Uri("http://scheme-check.localhost:4566/"));

        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig(), new Uri("https://scheme-check.localhost:4566/")))
            .ThrowsExactly<EgressBlockedException>();
    }

    [Test]
    public async Task Disposed_Registration_Should_No_Longer_Allow_The_Endpoint()
    {
        var endpoint = new Uri("http://release-check.localhost:4566/");
        using (EmulatorEgressGuard.Allow(endpoint))
        {
            await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig(), endpoint)).ThrowsNothing();
        }

        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig(), endpoint)).ThrowsExactly<EgressBlockedException>();
    }

    [Test]
    public async Task Shared_Endpoint_Should_Stay_Allowed_Until_The_Last_Owner_Disposes()
    {
        var endpoint = new Uri("http://shared-check.localhost/");
        using var first = EmulatorEgressGuard.Allow(endpoint);
        using var second = EmulatorEgressGuard.Allow(new Uri("http://SHARED-CHECK.LOCALHOST:80/"));

        first.Dispose();
        first.Dispose();
        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig(), endpoint)).ThrowsNothing();

        second.Dispose();
        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig(), endpoint)).ThrowsExactly<EgressBlockedException>();
    }

    [Test]
    public async Task Guard_Should_Not_Let_The_Transport_Follow_A_Redirect_To_A_Rejected_Host(CancellationToken cancellationToken)
    {
        // The guard rejects a *.localhost name, which .NET resolves to loopback without DNS, so a followed redirect would show up
        // here as a second request instead of leaving the machine.
        await LoopbackServer.RunAsync(
            request => string.Equals(request.Path, "/redirected", StringComparison.Ordinal)
                ? new Reply(200, null)
                : new Reply(307, $"http://{RedirectHost}:{request.ServerPort.ToString(CultureInfo.InvariantCulture)}/redirected"),
            async stub =>
            {
                await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig(), new Uri($"http://{RedirectHost}:{stub.Endpoint.Port}/")))
                    .ThrowsExactly<EgressBlockedException>();
                using var client = CreateSnsClient(ServiceUrlConfig(stub.Endpoint.AbsoluteUri));

                await Assert.That(async () => await client.CreateTopicAsync("egress", cancellationToken)).Throws<Exception>();

                await Assert.That(stub.RequestLines).IsEquivalentTo(["POST / HTTP/1.1"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
            });
    }

    [Test]
    public async Task Proxy_Rule_Should_Use_The_Proxy_The_Transport_Uses()
    {
        var target = new Uri("http://" + RegionalSnsHost + "/");
        using var registration = EmulatorEgressGuard.Allow(new Uri(RegisteredEmulator));

        // A proxy host without a port: the SDK builds no proxy, so the transport would connect to AWS directly.
        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig { ProxyHost = "127.0.0.1" }, target)).ThrowsExactly<EgressBlockedException>();
        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig { ProxyHost = "emulator-a" }, target)).ThrowsExactly<EgressBlockedException>();
        // A loopback proxy that is not a registered emulator could forward anywhere.
        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig { ProxyHost = "127.0.0.1", ProxyPort = 9 }, target)).ThrowsExactly<EgressBlockedException>();
        // A custom factory builds its own transport, so the guard cannot see its proxy.
        using var factory = new RecordingHttpClientFactory();
        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig { ProxyHost = "emulator-a", ProxyPort = 4566, HttpClientFactory = factory }, target))
            .ThrowsExactly<EgressBlockedException>();

        // The registered emulator as the transport's own proxy is the one allowance.
        await Assert.That(() => Decide(new AmazonSimpleNotificationServiceConfig { ProxyHost = "emulator-a", ProxyPort = 4566 }, target)).ThrowsNothing();
    }

    [Test]
    public async Task Registered_Emulator_Should_Be_Allowed_Only_At_Its_Host_And_Port()
    {
        using var registration = EmulatorEgressGuard.Allow(new Uri(RegisteredEmulator));
        var config = new AmazonSimpleNotificationServiceConfig();

        await Assert.That(() => Decide(config, new Uri(RegisteredEmulator))).ThrowsNothing();
        await Assert.That(() => Decide(config, new Uri("http://EMULATOR-A:4566/"))).ThrowsNothing();
        await Assert.That(() => Decide(config, new Uri("http://emulator-a:4575/"))).ThrowsExactly<EgressBlockedException>();
        await Assert.That(() => Decide(config, new Uri("http://sub.emulator-a:4566/"))).ThrowsExactly<EgressBlockedException>();
        await Assert.That(() => Decide(config, new Uri("http://emulator-a.example:4566/"))).ThrowsExactly<EgressBlockedException>();
    }

    [Test]
    public async Task Global_Proxy_Settings_Should_Not_Count_As_The_Transport_Proxy()
    {
        // They change what ProxyHost and ProxyPort read for every client but give the transport no proxy.
        using var registration = EmulatorEgressGuard.Allow(new Uri(RegisteredEmulator));
        var host = AWSConfigs.ProxyConfig.Host;
        var port = AWSConfigs.ProxyConfig.Port;
        try
        {
            AWSConfigs.ProxyConfig.Host = "emulator-a";
            AWSConfigs.ProxyConfig.Port = 4566;
            var config = new AmazonSimpleNotificationServiceConfig();

            await Assert.That(config.ProxyHost).IsEqualTo("emulator-a");
            await Assert.That(config.GetWebProxy()).IsNull();
            await Assert.That(() => Decide(config, new Uri("http://" + RegionalSnsHost + "/"))).ThrowsExactly<EgressBlockedException>();
        }
        finally
        {
            AWSConfigs.ProxyConfig.Host = host;
            AWSConfigs.ProxyConfig.Port = port;
        }
    }

    /// <summary>Runs the guard's decision for one request without sending anything; it throws when the guard would block.</summary>
    private static void Decide(IClientConfig config, Uri target, string resourcePath = "/", EmulatorEgressGuard? guard = null)
    {
        var request = new DefaultRequest(new CreateTopicRequest(), "SNS") { Endpoint = target, ResourcePath = resourcePath };
        var context = new RequestContext(enableMetric: false) { ClientConfig = config, Request = request, OriginalRequest = request.OriginalRequest };
        (guard ?? new EmulatorEgressGuard()).Check(context);
    }

    /// <summary>A client that targets a service URL, with the region that it signs for, so the SDK never probes for one.</summary>
    private static AmazonSimpleNotificationServiceConfig ServiceUrlConfig(string serviceUrl, HttpClientFactory? transport = null) =>
        new() { ServiceURL = serviceUrl, AuthenticationRegion = "eu-central-1", HttpClientFactory = transport };

    /// <summary>The configuration of a LocalStack.Client proxy-mode client: plain HTTP to the regional host, through a proxy.</summary>
    private static AmazonSimpleNotificationServiceConfig ProxiedConfig(int proxyPort) =>
        new() { RegionEndpoint = RegionEndpoint.EUCentral1, UseHttp = true, ProxyHost = "127.0.0.1", ProxyPort = proxyPort };

    private static AmazonSimpleNotificationServiceClient CreateSnsClient(AmazonSimpleNotificationServiceConfig config)
    {
        config.MaxErrorRetry = 0;
        return new AmazonSimpleNotificationServiceClient(new BasicAWSCredentials(AccessKeyId, SecretAccessKey), config);
    }

    private sealed class RecordingHttpClientFactory : HttpClientFactory, IDisposable
    {
        private readonly StubHandler _handler = new();

        public int Requests => _handler.Requests;

        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(_handler, disposeHandler: false);

        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => true;

        public void Dispose() => _handler.Dispose();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public const string ReachedMessage = "The request reached the stub transport.";

        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            throw new NotSupportedException(ReachedMessage);
        }
    }

    private sealed record Request(string Path, int ServerPort);

    private sealed record Reply(int Status, string? Location);

    /// <summary>
    /// Answers each HTTP request on loopback with the status and <c>Location</c> that its path maps to, and records the request
    /// line. <see cref="RunAsync"/> owns the accept loop: it stops the listener and waits for the loop when the scenario ends.
    /// </summary>
    private sealed class LoopbackServer
    {
        private readonly TcpListener _listener;
        private readonly Func<Request, Reply> _respond;
        private readonly CancellationToken _stop;
        private readonly List<string> _requestLines = [];

        private LoopbackServer(TcpListener listener, Func<Request, Reply> respond, CancellationToken stop)
        {
            _listener = listener;
            _respond = respond;
            _stop = stop;
        }

        public Uri Endpoint => new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port).Uri;

        public IReadOnlyList<string> RequestLines
        {
            get
            {
                lock (_requestLines)
                {
                    return [.. _requestLines];
                }
            }
        }

        public static async Task RunAsync(Func<Request, Reply> respond, Func<LoopbackServer, Task> scenario)
        {
            using var stop = new CancellationTokenSource();
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var server = new LoopbackServer(listener, respond, stop.Token);
            var accepting = server.AcceptAsync();
            try
            {
                await scenario(server);
            }
            finally
            {
                await stop.CancelAsync();
                listener.Stop();
                await accepting;
            }
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var connection = await _listener.AcceptTcpClientAsync(_stop);
                    await AnswerAsync(connection.GetStream());
                }
                catch (Exception exception) when (exception is SocketException or ObjectDisposedException or OperationCanceledException or IOException)
                {
                    // The scenario is over and the listener closed, or the client closed first: nothing is left to serve.
                    return;
                }
            }
        }

        private async Task AnswerAsync(NetworkStream stream)
        {
            var buffer = new byte[8192];

            // Read until the request line is complete: TCP may deliver it in more than one segment.
            var read = 0;
            int end;
            while ((end = Encoding.ASCII.GetString(buffer, 0, read).IndexOf("\r\n", StringComparison.Ordinal)) < 0 && read < buffer.Length)
            {
                var received = await stream.ReadAsync(buffer.AsMemory(read), _stop);

                if (received == 0)
                {
                    break;
                }

                read += received;
            }

            var requestLine = Encoding.ASCII.GetString(buffer, 0, end < 0 ? read : end);
            lock (_requestLines)
            {
                _requestLines.Add(requestLine);
            }

            var parts = requestLine.Split(' ');
            var path = parts.Length > 1 && Uri.TryCreate(parts[1], UriKind.Absolute, out var absolute) ? absolute.AbsolutePath : parts.ElementAtOrDefault(1) ?? "/";
            var reply = _respond(new Request(path, ((IPEndPoint)_listener.LocalEndpoint).Port));
            var response = $"HTTP/1.1 {reply.Status.ToString(CultureInfo.InvariantCulture)} Stub\r\n"
                + (reply.Location is null ? string.Empty : $"Location: {reply.Location}\r\n")
                + "Content-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response).AsMemory(), _stop);
        }
    }
}
