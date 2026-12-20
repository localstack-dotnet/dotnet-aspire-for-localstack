using Aspire.Hosting.LocalStack.Floci;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Floci;

public class FlociHealthCheckTests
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
    [Arguments("""{"completed":{"boot":true,"start":true,"ready":false}}""", HealthStatus.Unhealthy)]
    [Arguments("""{"completed":{"boot":true,"start":true}}""", HealthStatus.Unhealthy)]
    [Arguments("""{"status":"ok"}""", HealthStatus.Unhealthy)]
    [Arguments("""not-json""", HealthStatus.Unhealthy)]
    public async Task Init_Payload_Controls_Readiness(string body, HealthStatus expected)
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        });
        using var client = new HttpClient(handler);
        var check = CreateCheck(client);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(expected);
        await Assert.That(handler.RequestedUri).IsEqualTo(InitUri);
    }

    [Test]
    public async Task Non_Success_Status_Is_Unhealthy()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = new HttpClient(handler);
        var check = CreateCheck(client);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
    }

    [Test]
    public async Task Network_Error_Is_Unhealthy()
    {
        using var handler = new StubHandler(_ => throw new HttpRequestException("connection refused"));
        using var client = new HttpClient(handler);
        var check = CreateCheck(client);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
    }

    private static FlociHealthCheck CreateCheck(HttpClient client)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(AwsEmulatorHealthClient.ClientName).Returns(client);
        return new FlociHealthCheck(factory, InitUri);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal Uri? RequestedUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUri = request.RequestUri;
            return Task.FromResult(respond(request));
        }
    }
}
