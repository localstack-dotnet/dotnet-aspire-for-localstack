using Amazon.Runtime;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using Aspire.Hosting.LocalStack.Floci;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Integration.Tests.Floci;

[NotInParallel(TestLocks.Emulators)]
public sealed class FlociReadinessTests
{
    [Test]
    [Timeout(300_000)]
    public async Task Shared_Status_Key_Is_Required_Once_And_Unrelated_Services_Stay_Enabled(CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
            ["--environment=Testing", "DcpPublisher:EnableDashboard=false"], cancellationToken);
        builder.AddFlociForAws("floci")
            .WithEagerServices(
                AwsEmulatorService.Sqs,
                AwsEmulatorService.Sqs,
                AwsEmulatorService.DynamoDb,
                AwsEmulatorService.DynamoDbStreams,
                AwsEmulatorService.StepFunctions);

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        await app.ResourceNotifications.WaitForResourceHealthyAsync("floci", cancellationToken);

        using var httpClient = app.CreateHttpClient("floci", "http");
        var initJson = await httpClient.GetFromJsonAsync<JsonNode>("/_floci/init", cancellationToken);
        await Assert.That(initJson?["completed"]?["ready"]?.GetValue<bool>()).IsTrue();

        var healthJson = await httpClient.GetFromJsonAsync<JsonNode>("/_floci/health", cancellationToken);
        var services = healthJson?["services"]?.AsObject();
        await Assert.That(services).IsNotNull();
        await Assert.That(services!["sqs"]?.GetValue<string>()).IsEqualTo("running");
        await Assert.That(services["dynamodb"]?.GetValue<string>()).IsEqualTo("running");
        await Assert.That(services["states"]?.GetValue<string>()).IsEqualTo("running");
        // Unrelated services stay enabled; WithEagerServices never disables them.
        await Assert.That(services["s3"]?.GetValue<string>()).IsEqualTo("running");

        // Sts is hidden from /_floci/health and cannot be required, yet ordinary STS calls still succeed.
        var endpoint = app.GetEndpoint("floci", "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        using var sts = new AmazonSecurityTokenServiceClient(
            new BasicAWSCredentials("accessKey", "secretKey"),
            new AmazonSecurityTokenServiceConfig
            {
                ServiceURL = endpoint.ToString(),
                AuthenticationRegion = "us-east-1",
            });
        var caller = await sts.GetCallerIdentityAsync(new GetCallerIdentityRequest(), cancellationToken);
        await Assert.That(caller.Account).IsNotNull().And.IsNotEmpty();
    }

    [Test]
    [Timeout(300_000)]
    public async Task Disabled_Required_Service_Via_Differing_Config_Switch_Is_Never_Healthy(CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
            ["--environment=Testing", "DcpPublisher:EnableDashboard=false"], cancellationToken);
        var floci = builder.AddFlociForAws("floci")
            .WithEagerServices(AwsEmulatorService.StepFunctions)
            .WithEnvironment("FLOCI_SERVICES_STEPFUNCTIONS_ENABLED", "false");
        var waiting = builder.AddProbeProject("waiting-app").WaitFor(floci);
        var control = builder.AddProbeProject("control-app");

        await using var app = await builder.BuildAsync(cancellationToken);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Aspire starts apps inside StartAsync, so the call cannot return while one of them is held back.
        var startup = app.StartAsync(stop.Token);
        try
        {
            // A start that fails shows its own error here instead of a timeout.
            await Task.WhenAny(startup, app.ResourceNotifications.WaitForResourceAsync("floci", KnownResourceStates.Running, cancellationToken)).Unwrap();

            using var httpClient = new HttpClient { BaseAddress = new Uri(floci.GetEndpoint("http").Url) };
            var services = await WaitForFlociReadyAndReadServicesAsync(httpClient, cancellationToken);
            await Assert.That(services["states"]?.GetValue<string>()).IsEqualTo("available");

            var healthCheckService = app.Services.GetRequiredService<HealthCheckService>();
            var registrationName = FlociHealthCheck.RegistrationName("floci");
            var report = await healthCheckService.CheckHealthAsync(
                registration => string.Equals(registration.Name, registrationName, StringComparison.Ordinal),
                cancellationToken);

            await Assert.That(report.Entries).ContainsKey(registrationName);
            var entry = report.Entries[registrationName];
            await Assert.That(entry.Status).IsEqualTo(HealthStatus.Unhealthy);
            await Assert.That(entry.Description).Contains("states");

            // Floci runs and answers, and the same app without the wait has started. Only the health of Floci holds this one back.
            await app.ResourceNotifications.WaitForResourceHealthyAsync(control.Resource.Name, cancellationToken);
            var held = await app.ResourceNotifications.WaitForResourceAsync(waiting.Resource.Name, static _ => true, cancellationToken);
            await Assert.That(held.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.Waiting);
            await Assert.That(held.Snapshot.StartTimeStamp).IsNull();
        }
        finally
        {
            await stop.CancelAsync();
            try
            {
                await startup;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                await Assert.That(startup.Status).IsEqualTo(TaskStatus.Canceled);
            }
        }
    }

    [Test]
    [Timeout(300_000)]
    public async Task Replacing_Requirements_Updates_The_Effective_Set_Against_Live_Floci(CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
            ["--environment=Testing", "DcpPublisher:EnableDashboard=false"], cancellationToken);
        builder.AddFlociForAws("floci")
            .WithEagerServices(AwsEmulatorService.Sqs)
            .WithEagerServices(AwsEmulatorService.S3)
            .WithEagerServices()
            .WithEnvironment("FLOCI_SERVICES_SQS_ENABLED", "false");

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        // SQS is disabled ('available'), but S3 replaced SQS and the empty call kept S3, so Floci becomes healthy.
        await app.ResourceNotifications.WaitForResourceHealthyAsync("floci", cancellationToken);

        using var httpClient = app.CreateHttpClient("floci", "http");
        var healthJson = await httpClient.GetFromJsonAsync<JsonNode>("/_floci/health", cancellationToken);
        var services = healthJson?["services"]?.AsObject();
        await Assert.That(services).IsNotNull();
        await Assert.That(services!["sqs"]?.GetValue<string>()).IsEqualTo("available");
        await Assert.That(services["s3"]?.GetValue<string>()).IsEqualTo("running");
    }

    private static async Task<JsonObject> WaitForFlociReadyAndReadServicesAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            try
            {
                using var initResponse = await httpClient.GetAsync(new Uri("/_floci/init", UriKind.Relative), cancellationToken);

                if (!initResponse.IsSuccessStatusCode)
                {
                    continue;
                }

                var initJson = await initResponse.Content.ReadFromJsonAsync<JsonNode>(cancellationToken);

                if (initJson?["completed"]?["ready"]?.GetValue<bool>() != true)
                {
                    continue;
                }

                var healthJson = await httpClient.GetFromJsonAsync<JsonNode>("/_floci/health", cancellationToken);

                if (healthJson?["services"] is JsonObject services)
                {
                    return services;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                lastError = ex;
            }
        }

        throw new InvalidOperationException("Timed out waiting for Floci /_floci/init and /_floci/health.", lastError);
    }
}
