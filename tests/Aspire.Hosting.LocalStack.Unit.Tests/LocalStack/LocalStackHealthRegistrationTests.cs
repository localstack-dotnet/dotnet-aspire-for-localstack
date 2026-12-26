using System.Collections.Concurrent;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public sealed class LocalStackHealthRegistrationTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Health_Registration_Names_Are_Per_Resource_And_The_Http_Client_Is_Registered_Once(bool detachFirst)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var first = builder.AddLocalStack("first");

        if (detachFirst)
        {
            builder.Resources.Remove(first.Resource);
        }
        builder.AddLocalStack("second");
        await using var app = builder.Build();

        var health = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        await Assert.That(health.Registrations.Select(registration => registration.Name))
            .IsEquivalentTo(["localstack_health_first", "localstack_health_second"], CollectionOrdering.Matching);
        var clients = app.Services.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>();
        var clientOptions = clients.Get(Constants.LocalStackHealthClientName);
        await Assert.That(clientOptions.HttpClientActions).HasSingleItem();
        var filters = app.Services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value.Rules;
        foreach (var handler in new[] { "ClientHandler", "LogicalHandler" })
        {
            var category = $"System.Net.Http.HttpClient.{Constants.LocalStackHealthClientName}.{handler}";
            var rule = filters.Single(filter => filter.CategoryName == category);
            await Assert.That(rule.LogLevel).IsEqualTo(LogLevel.Warning);
        }
    }

    [Test]
    [Arguments("alpha-beta", "alphabeta")]
    [Arguments("prod-a", "prod-a1")]
    public async Task Distinct_Literal_Names_Do_Not_Collide(string first, string second)
    {
        var firstKey = LocalStackResourceBuilderExtensions.GetHealthCheckName(first);
        var secondKey = LocalStackResourceBuilderExtensions.GetHealthCheckName(second);

        await Assert.That(firstKey).IsEqualTo("localstack_health_" + first);
        await Assert.That(secondKey).IsEqualTo("localstack_health_" + second);
        await Assert.That(firstKey).IsNotEqualTo(secondKey);
    }

    [Test]
    public async Task Two_Resources_Resolve_HealthCheckService_And_Probe_Independent_Endpoints()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var first = builder.AddLocalStack("first", options => options.WithEnabled(true));
        var second = builder.AddLocalStack("second", options => options.WithEnabled(true));
        await Assert.That(first).IsNotNull();
        await Assert.That(second).IsNotNull();
        Allocate(first.Resource, 12345);
        Allocate(second.Resource, 12346);
        using var handler = new EndpointRoutingHandler();
        using var client = new HttpClient(handler);
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Constants.LocalStackHealthClientName).Returns(client);
        builder.Services.AddSingleton(factory);
        await using var app = builder.Build();

        var service = app.Services.GetRequiredService<HealthCheckService>();
        var report = await service.CheckHealthAsync(registration => registration.Tags.Contains("localstack"));
        var names = report.Entries.Keys.Order(StringComparer.Ordinal).ToArray();

        await Assert.That(names).IsEquivalentTo(["localstack_health_first", "localstack_health_second"]);
        await Assert.That(report.Entries["localstack_health_first"].Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(report.Entries["localstack_health_second"].Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(handler.Requests.ToArray()).IsEquivalentTo([
            "http://localhost:12345/_localstack/health",
            "http://localhost:12346/_localstack/health",
            "http://localhost:12346/_localstack/init/ready"]);
        var registrations = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        foreach (var resource in new[] { first.Resource, second.Resource })
        {
            var key = resource.Annotations.OfType<HealthCheckAnnotation>().Single().Key;
            await Assert.That(key).IsEqualTo("localstack_health_" + resource.Name);
            await Assert.That(registrations.Count(registration => registration.Name == key)).IsEqualTo(1);
        }
    }

    [Test]
    public async Task Eager_Services_Are_Required_By_The_Existing_Health_Check()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var eager = builder.AddLocalStack("eager").WithEagerServices(AwsEmulatorService.Sqs);
        var lazy = builder.AddLocalStack("lazy");
        Allocate(eager.Resource, 12346);
        Allocate(lazy.Resource, 12346);
        using var handler = new EndpointRoutingHandler();
        using var client = new HttpClient(handler);
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Constants.LocalStackHealthClientName).Returns(client);
        builder.Services.AddSingleton(factory);
        await using var app = builder.Build();

        var service = app.Services.GetRequiredService<HealthCheckService>();
        var report = await service.CheckHealthAsync(registration => registration.Tags.Contains("localstack"));

        await Assert.That(report.Entries["localstack_health_lazy"].Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(report.Entries["localstack_health_eager"].Status).IsEqualTo(HealthStatus.Unhealthy);
    }

    [Test]
    [Arguments("LocalStack")]
    [Arguments("Floci")]
    public async Task An_AppHost_That_Asks_Too_Early_For_The_Address_Does_Not_Stop_The_Health_Check(string vendor)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var address = vendor is "Floci" ? builder.AddFlociForAws("aws").Resource.PrimaryEndpoint : builder.AddLocalStack("aws").Resource.PrimaryEndpoint;
        await Assert.That(address.IsAllocated).IsFalse();
        address.EndpointAnnotation.AllocatedEndpoint = new AllocatedEndpoint(address.EndpointAnnotation, "localhost", 12346);
        await using var app = builder.Build();

        var registration = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Single();

        await Assert.That(() => registration.Factory(app.Services)).ThrowsNothing();
    }

    private static void Allocate(LocalStackResource resource, int port)
    {
        var endpoint = resource.Annotations.OfType<EndpointAnnotation>().Single(annotation => annotation.Name == "http");
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", port, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
    }

    private sealed class EndpointRoutingHandler : HttpMessageHandler
    {
        internal ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri ?? throw new InvalidOperationException("Health request has no URI.");
            Requests.Enqueue(uri.AbsoluteUri);
            var (status, content) = uri.AbsoluteUri switch
            {
                "http://localhost:12345/_localstack/health" => (HttpStatusCode.ServiceUnavailable, "{}"),
                "http://localhost:12346/_localstack/health" => (HttpStatusCode.OK, "{}"),
                "http://localhost:12346/_localstack/init/ready" => (HttpStatusCode.OK, """{"completed":true,"scripts":[]}"""),
                _ => throw new InvalidOperationException("Health request used an unexpected endpoint."),
            };
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json"),
            });
        }
    }
}
