using Amazon.Runtime;
using Amazon.Runtime.Endpoints;
using Amazon.S3.Model;
using Aspire.Hosting.LocalStack.Integration.Probe;
using NSubstitute;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// The probe's guard is the only thing between a client that does not reach the emulator and the real cloud, so its
/// decisions are pinned offline. Nothing here sends a request.
/// </summary>
public class EmulatorEndpointGuardTests
{
    private const int EmulatorPort = 45123;
    private const string RegionalHost = "s3.eu-central-1.amazonaws.com";

    private static readonly Uri Emulator = new($"http://{IPAddress.Loopback}:{EmulatorPort}");
    private static readonly ServiceOperationEndpointParameters Operation = new(new PutBucketRequest { BucketName = "probe-bucket" });

    [Test]
    public async Task Proxy_Mode_Through_The_Emulator_Is_Proven()
    {
        // The client LocalStack.Client builds by default: a regional client with the emulator as its proxy.
        var problem = EmulatorEndpointGuard.FindProblem(ProxyMode(EmulatorPort), Operation, Emulator);

        await Assert.That(problem).IsNull();
    }

    [Test]
    public async Task Proxy_Mode_Reports_The_Regional_Host_As_Its_Destination()
    {
        // Pins why the proxy, not the destination, has to be checked: the destination is the real regional host.
        var destination = ProxyMode(EmulatorPort).DetermineServiceOperationEndpoint(Operation).URL;

        await Assert.That(new Uri(destination).Host).IsEqualTo(RegionalHost);
    }

    [Test]
    public async Task Proxy_To_Another_Port_Is_Refused()
    {
        var problem = EmulatorEndpointGuard.FindProblem(ProxyMode(EmulatorPort + 1), Operation, Emulator);

        await Assert.That(problem).Contains($"{IPAddress.Loopback}:{EmulatorPort + 1}").And.Contains($"{IPAddress.Loopback}:{EmulatorPort}");
    }

    [Test]
    public async Task Regional_Client_Without_A_Proxy_Is_Refused()
    {
        var config = new AmazonS3Config
        {
            RegionEndpoint = RegionEndpoint.EUCentral1,
            IgnoreConfiguredEndpointUrls = true,
        };

        var problem = EmulatorEndpointGuard.FindProblem(config, Operation, Emulator);

        await Assert.That(problem).Contains(RegionalHost);
    }

    [Test]
    public async Task Proxy_Host_Without_A_Port_Is_Not_A_Proxy()
    {
        var config = new AmazonS3Config
        {
            RegionEndpoint = RegionEndpoint.EUCentral1,
            ProxyHost = IPAddress.Loopback.ToString(),
            IgnoreConfiguredEndpointUrls = true,
        };

        var problem = EmulatorEndpointGuard.FindProblem(config, Operation, Emulator);

        await Assert.That(config.GetWebProxy()).IsNull();
        await Assert.That(problem).Contains(RegionalHost);
    }

    [Test]
    public async Task Bypassed_Proxy_Is_Refused()
    {
        var proxy = Substitute.For<IWebProxy>();
        proxy.IsBypassed(Arg.Any<Uri>()).Returns(true);
        var config = Described($"https://{RegionalHost}/probe-bucket/", proxy: proxy);

        var problem = EmulatorEndpointGuard.FindProblem(config, Operation, Emulator);

        await Assert.That(problem).Contains("bypassed").And.Contains(RegionalHost);
    }

    [Test]
    public async Task Service_Url_And_Proxy_At_The_Emulator_Are_Proven()
    {
        // Both setting families name the emulator, which is what the package writes.
        var config = Described($"{Emulator}probe-bucket/", serviceUrl: Emulator.ToString(), proxy: ProxyTo(Emulator));

        await Assert.That(EmulatorEndpointGuard.FindProblem(config, Operation, Emulator)).IsNull();
    }

    [Test]
    public async Task Service_Url_Elsewhere_Behind_The_Emulator_Proxy_Is_Refused()
    {
        // The client reports one address and sends to the other: refuse unless both name the emulator.
        var elsewhere = new Uri($"http://{IPAddress.Loopback}:{EmulatorPort + 1}");
        var config = Described($"{elsewhere}probe-bucket/", serviceUrl: elsewhere.ToString(), proxy: ProxyTo(Emulator));

        var problem = EmulatorEndpointGuard.FindProblem(config, Operation, Emulator);

        await Assert.That(problem).Contains("ServiceURL").And.Contains($"{IPAddress.Loopback}:{EmulatorPort + 1}");
    }

    [Test]
    public async Task Service_Url_At_The_Emulator_Without_A_Proxy_Is_Proven()
    {
        var config = new AmazonS3Config
        {
            ServiceURL = Emulator.ToString(),
            ForcePathStyle = true,
            IgnoreConfiguredEndpointUrls = true,
        };

        await Assert.That(EmulatorEndpointGuard.FindProblem(config, Operation, Emulator)).IsNull();
    }

    [Test]
    public async Task Service_Url_Elsewhere_Without_A_Proxy_Is_Refused()
    {
        var elsewhere = new Uri($"http://{IPAddress.Loopback}:{EmulatorPort + 1}");
        var config = new AmazonS3Config
        {
            ServiceURL = elsewhere.ToString(),
            ForcePathStyle = true,
            IgnoreConfiguredEndpointUrls = true,
        };

        var problem = EmulatorEndpointGuard.FindProblem(config, Operation, Emulator);

        await Assert.That(problem).Contains($"{IPAddress.Loopback}:{EmulatorPort + 1}");
    }

    [Test]
    public async Task Custom_Http_Client_Factory_Is_Refused()
    {
        var config = Described($"{Emulator}probe-bucket/", serviceUrl: Emulator.ToString(), factory: Substitute.For<HttpClientFactory>());

        var problem = EmulatorEndpointGuard.FindProblem(config, Operation, Emulator);

        await Assert.That(problem).Contains("HttpClientFactory");
    }

    [Test]
    public async Task Service_Url_Mode_Through_The_Emulator_Is_Proven()
    {
        // The client LocalStack.Client builds with useServiceUrl: a service URL, and the emulator as its proxy.
        var problem = EmulatorEndpointGuard.FindProblem(ServiceUrlMode(EmulatorPort), Operation, Emulator);

        await Assert.That(problem).IsNull();
    }

    [Test]
    public async Task A_Client_Is_Refused_When_The_Scenario_Names_Another_Endpoint()
    {
        // The named endpoint decides: each client shape is proven for the endpoint it targets and refused for any other.
        var other = new Uri($"http://{IPAddress.Loopback}:{EmulatorPort + 1}");
        (string Shape, AmazonS3Config Config)[] clients =
        [
            ("proxy mode", ProxyMode(EmulatorPort)),
            ("service URL mode", ServiceUrlMode(EmulatorPort)),
            ("plain client with a service URL", new AmazonS3Config
            {
                ServiceURL = Emulator.ToString(),
                ForcePathStyle = true,
                IgnoreConfiguredEndpointUrls = true,
            }),
        ];
        foreach (var (shape, config) in clients)
        {
            await Assert.That(EmulatorEndpointGuard.FindProblem(config, Operation, Emulator)).IsNull().Because($"The {shape} targets the emulator.");
            await Assert.That(EmulatorEndpointGuard.FindProblem(config, Operation, other)).IsNotNull().Because($"The {shape} does not target {other}.");
        }
    }

    [Test]
    public async Task Missing_Emulator_Endpoint_Is_Refused()
    {
        var problem = EmulatorEndpointGuard.FindProblem(ProxyMode(EmulatorPort), Operation, emulator: null);

        await Assert.That(problem).Contains("No emulator endpoint was named");
    }

    [Test]
    [Arguments("http://127.0.0.1:45123", "http://127.0.0.1:45123/")]
    [Arguments("http://localhost:45123/", "http://localhost:45123/")]
    [Arguments("https://localstack-alias:4566", "https://localstack-alias:4566/")]
    public async Task The_Emulator_Is_The_Absolute_Http_Endpoint_The_Scenario_Names(string endpoint, string expected)
    {
        await Assert.That(EmulatorEndpointGuard.ExpectedEmulator(endpoint)?.ToString()).IsEqualTo(expected);
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    [Arguments("not a url")]
    [Arguments("localhost:45123")]
    [Arguments("/relative/path")]
    [Arguments("ftp://127.0.0.1:45123")]
    public async Task An_Endpoint_That_Is_Not_Absolute_Http_Names_No_Emulator(string? endpoint)
    {
        await Assert.That(EmulatorEndpointGuard.ExpectedEmulator(endpoint)).IsNull();
    }

    private static AmazonS3Config ProxyMode(int proxyPort) => new()
    {
        RegionEndpoint = RegionEndpoint.EUCentral1,
        ProxyHost = IPAddress.Loopback.ToString(),
        ProxyPort = proxyPort,
        UseHttp = true,
        ForcePathStyle = true,
        IgnoreConfiguredEndpointUrls = true,
    };

    private static AmazonS3Config ServiceUrlMode(int port) => new()
    {
        ServiceURL = $"http://{IPAddress.Loopback}:{port}",
        ProxyHost = IPAddress.Loopback.ToString(),
        ProxyPort = port,
        UseHttp = true,
        ForcePathStyle = true,
        IgnoreConfiguredEndpointUrls = true,
    };

    private static IWebProxy ProxyTo(Uri hop)
    {
        var proxy = Substitute.For<IWebProxy>();
        proxy.IsBypassed(Arg.Any<Uri>()).Returns(false);
        proxy.GetProxy(Arg.Any<Uri>()).Returns(hop);
        return proxy;
    }

    /// <summary>A client configuration that resolves a fixed destination, for the rows a real configuration cannot express.</summary>
    private static IClientConfig Described(string destination, string? serviceUrl = null, IWebProxy? proxy = null, HttpClientFactory? factory = null)
    {
        var config = Substitute.For<IClientConfig>();
        config.DetermineServiceOperationEndpoint(Arg.Any<ServiceOperationEndpointParameters>()).Returns(new Endpoint(destination));
        config.ServiceURL.Returns(serviceUrl);
        config.GetWebProxy().Returns(proxy);
        config.HttpClientFactory.Returns(factory);
        return config;
    }
}
