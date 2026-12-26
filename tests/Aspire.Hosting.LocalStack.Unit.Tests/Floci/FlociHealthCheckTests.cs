using Aspire.Hosting.LocalStack.Floci;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Floci;

public sealed class FlociHealthCheckTests
{
    private static readonly Uri InitUri = new("http://localhost:4566/_floci/init");

    [Test]
    public async Task Registration_Name_Uses_Owner_Prefix()
    {
        await Assert.That(FlociHealthCheck.RegistrationName("floci"))
            .IsEqualTo($"{FlociHealthCheck.RegistrationNamePrefix}_floci");
    }

    [Test]
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":true}}""", HealthStatus.Healthy)]
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":true},"scripts":{"boot":[],"start":[],"ready":[],"shutdown":[]}}""", HealthStatus.Healthy)]
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":true},"scripts":{"ready":[{"script":"01-seed.sh","state":"successful","return_code":0}]}}""", HealthStatus.Healthy)]
    // Spec predicate requires completed.ready == true and no failed hooks; a running hook is not a failed hook.
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":true},"scripts":{"ready":[{"script":"01-seed.sh","state":"running"}]}}""", HealthStatus.Healthy)]
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":false}}""", HealthStatus.Unhealthy)]
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":false},"scripts":{"ready":[{"script":"01-seed.sh","state":"running"}]}}""", HealthStatus.Unhealthy)]
    [Arguments("""{"completed":{"boot":true,"start":true}}""", HealthStatus.Unhealthy)]
    [Arguments("""{"status":"ok"}""", HealthStatus.Unhealthy)]
    [Arguments("""not-json""", HealthStatus.Unhealthy)]
    [Arguments("""[]""", HealthStatus.Unhealthy)]
    public async Task Init_Payload_Controls_Readiness(string body, HealthStatus expected)
    {
        using var handler = new RoutingHandler(
            initResponse: () => JsonResponse(HttpStatusCode.OK, body),
            healthResponse: () => throw new InvalidOperationException("Default health should not query /_floci/health."));
        using var client = new HttpClient(handler);
        var check = CreateCheck(client);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(expected);
        await Assert.That(handler.RequestedPaths).IsEquivalentTo(["/_floci/init"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":false},"scripts":{"ready":[{"script":"01-fail.sh","state":"error","return_code":1}]}}""")]
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":true},"scripts":{"ready":[{"script":"01-ok.sh","state":"successful","return_code":0},{"script":"02-fail.sh","state":"error","return_code":1}]}}""")]
    public async Task Failed_Init_Hook_Is_Unhealthy_And_Names_Hook(string body)
    {
        using var handler = new RoutingHandler(
            initResponse: () => JsonResponse(HttpStatusCode.OK, body),
            healthResponse: () => throw new InvalidOperationException("Failed init should not query /_floci/health."));
        using var client = new HttpClient(handler);
        var check = CreateCheck(client, ["sqs"]);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("fail.sh");
        await Assert.That(handler.RequestedPaths).IsEquivalentTo(["/_floci/init"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Required_Services_Check_Init_Then_Enabled_Status_In_Health()
    {
        using var handler = new RoutingHandler(
            initResponse: () => JsonResponse(HttpStatusCode.OK, """{"completed":{"boot":true,"start":true,"ready":true}}"""),
            healthResponse: () => JsonResponse(HttpStatusCode.OK, """{"services":{"sqs":"running","dynamodb":"running","states":"running"}}"""));
        using var client = new HttpClient(handler);
        var check = CreateCheck(client, ["sqs", "dynamodb", "states"]);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(handler.RequestedPaths).IsEquivalentTo(["/_floci/init", "/_floci/health"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("""{"services":{"sqs":"running","states":"available"}}""", "states")]
    [Arguments("""{"services":{"sqs":"running","states":"disabled"}}""", "states")]
    [Arguments("""{"services":{"sqs":"running"}}""", "states")]
    public async Task Disabled_Or_Missing_Required_Service_Is_Never_Healthy(string healthBody, string failingKey)
    {
        using var handler = new RoutingHandler(
            initResponse: () => JsonResponse(HttpStatusCode.OK, """{"completed":{"boot":true,"start":true,"ready":true}}"""),
            healthResponse: () => JsonResponse(HttpStatusCode.OK, healthBody));
        using var client = new HttpClient(handler);
        var check = CreateCheck(client, ["sqs", "states"]);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains(failingKey);
        await Assert.That(handler.RequestedPaths).IsEquivalentTo(["/_floci/init", "/_floci/health"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(HttpStatusCode.ServiceUnavailable, "{}")]
    [Arguments(HttpStatusCode.OK, "not-json")]
    [Arguments(HttpStatusCode.OK, """{"version":"2.5.0"}""")]
    public async Task Malformed_Or_Error_Health_Response_Is_Unhealthy(HttpStatusCode statusCode, string body)
    {
        using var handler = new RoutingHandler(
            initResponse: () => JsonResponse(HttpStatusCode.OK, """{"completed":{"boot":true,"start":true,"ready":true}}"""),
            healthResponse: () => JsonResponse(statusCode, body));
        using var client = new HttpClient(handler);
        var check = CreateCheck(client, ["sqs"]);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
    }

    [Test]
    public async Task Non_Success_Status_Is_Unhealthy()
    {
        using var handler = new RoutingHandler(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = new HttpClient(handler);
        var check = CreateCheck(client);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
    }

    [Test]
    public async Task Stopped_Emulator_And_Transient_Errors_Are_Unhealthy_While_Cancellation_Propagates()
    {
        using var refusedHandler = new RoutingHandler(() => throw new HttpRequestException("connection refused"));
        using var refusedClient = new HttpClient(refusedHandler);
        var refused = await CreateCheck(refusedClient).CheckHealthAsync(new HealthCheckContext());
        await Assert.That(refused.Status).IsEqualTo(HealthStatus.Unhealthy);

        using var ioHandler = new RoutingHandler(() => throw new IOException("connection reset"));
        using var ioClient = new HttpClient(ioHandler);
        var io = await CreateCheck(ioClient).CheckHealthAsync(new HealthCheckContext());
        await Assert.That(io.Status).IsEqualTo(HealthStatus.Unhealthy);

        using var timeoutHandler = new RoutingHandler(() => throw new TaskCanceledException("timeout", new TimeoutException()));
        using var timeoutClient = new HttpClient(timeoutHandler);
        var timeout = await CreateCheck(timeoutClient).CheckHealthAsync(new HealthCheckContext());
        await Assert.That(timeout.Status).IsEqualTo(HealthStatus.Unhealthy);

        using var cancelHandler = new RoutingHandler(() => throw new OperationCanceledException("cancelled"));
        using var cancelClient = new HttpClient(cancelHandler);
        await Assert.That(() => CreateCheck(cancelClient).CheckHealthAsync(new HealthCheckContext()))
            .ThrowsExactly<OperationCanceledException>();
    }

    private static FlociHealthCheck CreateCheck(HttpClient client, ImmutableArray<string> requiredServices = default)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Constants.LocalStackHealthClientName).Returns(client);
        return new FlociHealthCheck(factory, InitUri, requiredServices);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string body) =>
        new(statusCode) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class RoutingHandler(
        Func<HttpResponseMessage> initResponse,
        Func<HttpResponseMessage>? healthResponse = null) : HttpMessageHandler
    {
        internal List<string> RequestedPaths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            RequestedPaths.Add(path);
            var response = string.Equals(path, FlociHealthCheck.HealthPath, StringComparison.Ordinal) && healthResponse is not null
                ? healthResponse()
                : initResponse();
            return Task.FromResult(response);
        }
    }
}
