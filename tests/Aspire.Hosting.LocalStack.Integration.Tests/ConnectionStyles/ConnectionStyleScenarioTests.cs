using Aspire.Hosting.AWS.Lambda;
using static Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure.ProbeScenario;

namespace Aspire.Hosting.LocalStack.Integration.Tests.ConnectionStyles;

/// <summary>
/// Connection styles at the real callers. Scenarios without AWS provisioning run under a competing ambient identity;
/// the stack and Lambda scenarios run without it, because the AWS integration validates a visible profile against
/// real STS once AWS provisioning is registered.
/// </summary>
[NotInParallel(["IntegrationTests", "ambient-identity"])]
public class ConnectionStyleScenarioTests
{
    /// <summary>Lists buckets only through the emulator's container-network endpoint; exits 64 before any request otherwise.</summary>
    private const string ContainerListBuckets = """
        case "$AWS_ENDPOINT_URL" in
          http://localstack.dev.internal:*) ;;
          *) exit 64 ;;
        esac
        aws s3api list-buckets --query 'Buckets[].Name' --output text | tr '\t' '\n' | grep -Fx "$EXPECTED_BUCKET"
        """;

    [Test]
    [Timeout(300_000)]
    public async Task Unreferenced_Project_Resolves_The_Dummy_Key(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        var (builder, _) = await CreateAppHostAsync(cancellationToken);
        var probe = builder.AddProbeProject("probe");
        await using var app = await builder.BuildAsync(cancellationToken);
        await StartAndRecordImageAsync(app, "connection-style-project", cancellationToken);

        var identity = await GetIdentityAsync(app, probe.Resource, cancellationToken);
        var environment = await GetStartedEnvironmentAsync(app, probe.Resource, cancellationToken);

        await Assert.That(identity.AccessKeyId).IsEqualTo(EmulatorAccessKeyId);
        await Assert.That(identity.HasSessionToken).IsFalse();
        await Assert.That(identity.Region).IsEqualTo(Region);
        await Assert.That(environment["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(environment["AWS_PROFILE"]).IsEqualTo("default");
        await Assert.That(environment["AWS__Profile"]).IsEmpty();
    }

    [Test]
    [Timeout(300_000)]
    [Arguments(LocalStackName)]
    [Arguments(FlociName)]
    public async Task Unreferenced_Executable_Reaches_The_Emulator(string emulatorName, CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        var (builder, expected) = await CreateAppHostAsync(emulatorName, cancellationToken);
        var probe = builder.AddProbeExecutable("probe-exe");
        await using var app = await builder.BuildAsync(cancellationToken);
        await StartAndRecordImageAsync(app, "connection-style-executable", cancellationToken);

        var identity = await GetIdentityAsync(app, probe.Resource, cancellationToken);

        // Check the endpoint before asking for a request, so a regression never sends one to the real cloud.
        await Assert.That(identity.AccessKeyId).IsEqualTo(expected.AccessKeyId);
        await Assert.That(identity.HasSessionToken).IsFalse();
        await Assert.That(identity.ServiceUrl?.TrimEnd('/')).IsEqualTo(GetEmulatorEndpoint(app).ToString().TrimEnd('/'));
        var roundTrip = await GetRoundTripAsync(app, probe.Resource, ProbeWorkload.RoundTripPath, cancellationToken);
        await Assert.That(roundTrip.Content).IsEqualTo(ProbeWorkload.RoundTripContent);
        await AssertBucketIsInTheEmulatorAsync(app, roundTrip.Bucket, cancellationToken);
    }

    [Test]
    [Timeout(300_000)]
    public async Task Profile_Referencing_Workload_Lands_In_The_Emulator_Account(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        var (builder, _) = await CreateAppHostAsync(cancellationToken);
        var awsConfig = builder.AddAWSSDKConfig().WithProfile(AmbientIdentity.ProfileName)
            .WithRegion(RegionEndpoint.GetBySystemName(Region)).WithSdkValidation(false);
        var probe = builder.AddProbeExecutable("profile-probe").WithReference(awsConfig);
        await using var app = await builder.BuildAsync(cancellationToken);
        await StartAndRecordImageAsync(app, "connection-style-profile", cancellationToken);

        var identity = await GetIdentityAsync(app, probe.Resource, cancellationToken);
        var environment = await GetStartedEnvironmentAsync(app, probe.Resource, cancellationToken);

        await Assert.That(identity.AccessKeyId).IsEqualTo(EmulatorAccessKeyId);
        await Assert.That(identity.ServiceUrl?.TrimEnd('/')).IsEqualTo(app.GetEndpoint("localstack", "http").ToString().TrimEnd('/'));
        await Assert.That(environment["AWS_PROFILE"]).IsEqualTo("default");
        await Assert.That(environment["AWS__Profile"]).IsEmpty();
        var roundTrip = await GetRoundTripAsync(app, probe.Resource, ProbeWorkload.RoundTripPath, cancellationToken);
        await AssertBucketIsInTheEmulatorAsync(app, roundTrip.Bucket, cancellationToken);
    }

    [Test]
    [Timeout(300_000)]
    public async Task Contained_Host_Process_Resolves_The_Dummy_Key_And_No_Endpoint(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        var (builder, _) = await CreateAppHostAsync(cancellationToken);
        var probe = builder.AddProbeProject("contained-probe").WithAwsConnectionStyle(AwsConnectionStyle.Contained);
        await using var app = await builder.BuildAsync(cancellationToken);
        await StartAndRecordImageAsync(app, "connection-style-contained", cancellationToken);

        // Never call the round trip here: without an endpoint it would go to the real cloud.
        var identity = await GetIdentityAsync(app, probe.Resource, cancellationToken);
        var environment = await GetStartedEnvironmentAsync(app, probe.Resource, cancellationToken);

        await Assert.That(identity.AccessKeyId).IsEqualTo(EmulatorAccessKeyId);
        await Assert.That(identity.HasSessionToken).IsFalse();
        await Assert.That(identity.ServiceUrl).IsNull();
        await Assert.That(environment["LocalStack__UseLocalStack"]).IsEqualTo("False");
        await Assert.That(environment.Keys.Where(AwsEndpointKey)).IsEmpty();
    }

    [Test]
    [Timeout(300_000)]
    public async Task Unreferenced_Project_Starts_When_The_Emulator_Is_Unhealthy(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        var (builder, localStack) = await CreateAppHostAsync(cancellationToken);
        // The emulator is never healthy: an attached health check keeps it unhealthy.
        builder.Services.AddHealthChecks().AddCheck("always-unhealthy",
            () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy("forced unhealthy for test"));
        localStack.WithHealthCheck("always-unhealthy");
        var probe = builder.AddProbeProject("probe");
        await using var app = await builder.BuildAsync(cancellationToken);
        await StartAndRecordImageAsync(app, "connection-style-unhealthy-emulator", cancellationToken);

        var identity = await GetIdentityAsync(app, probe.Resource, cancellationToken);
        var emulator = app.ResourceNotifications.TryGetCurrentState(localStack.Resource.Name, out var state) ? state : null;

        await Assert.That(identity.AccessKeyId).IsEqualTo(EmulatorAccessKeyId);
        await Assert.That(emulator?.Snapshot.HealthStatus).IsNotEqualTo(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);
    }

    [Test]
    [Timeout(300_000)]
    public async Task AwsCli_Container_With_A_Stack_Reference_Lists_Buckets(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("aws-cli-");
        try
        {
            var (builder, _) = await CreateAppHostAsync(cancellationToken);
            var template = Path.Combine(directory.FullName, "bucket.json");
            await File.WriteAllTextAsync(template, """
                {"Resources":{"Marker":{"Type":"AWS::S3::Bucket"}},"Outputs":{"BucketName":{"Value":{"Ref":"Marker"}}}}
                """, cancellationToken);
            var stack = builder.AddAWSCloudFormationTemplate("bucket-stack", template);
            // The container sets no endpoint, credentials or region: its stack reference auto-wires it.
            var cli = builder.AddContainer("aws-cli", TestImages.AwsCliImage, TestImages.AwsCliTag).WithImageSHA256(TestImages.AwsCliDigest)
                .WithEntrypoint("/bin/sh")
                .WithArgs("-c", ContainerListBuckets)
                .WithReference(stack)
                .WithEnvironment("EXPECTED_BUCKET", stack.GetOutput("BucketName"));
            await using var app = await builder.BuildAsync(cancellationToken);
            await StartAndRecordImageAsync(app, "connection-style-aws-cli", cancellationToken);

            var result = await app.ResourceNotifications.WaitForResourceAsync(cli.Resource.Name,
                update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal),
                cancellationToken);
            var environment = result.Snapshot.EnvironmentVariables.ToDictionary(entry => entry.Name, entry => entry.Value ?? string.Empty, StringComparer.Ordinal);

            await Assert.That(result.Snapshot.ExitCode).IsEqualTo(0);
            await Assert.That(environment["AWS_ENDPOINT_URL"]).IsEqualTo("http://localstack.dev.internal:4566");
            await Assert.That(environment["AWS_REGION"]).IsEqualTo(Region);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    [Timeout(600_000)]
    [ClassDataSource<LocalStackLambdaFixture>(Shared = SharedType.PerTestSession)]
    public async Task Lambda_Playground_Emulators_Carry_No_Endpoint(LocalStackLambdaFixture fixture, CancellationToken cancellationToken)
    {
        var model = fixture.App.Services.GetRequiredService<DistributedApplicationModel>();
        var tools = model.Resources.Where(resource => resource is LambdaEmulatorResource or APIGatewayEmulatorResource).ToArray();

        var defaults = new LocalStackHostingOptions();
        await Assert.That(tools.Length).IsEqualTo(2);
        foreach (var tool in tools)
        {
            var environment = await GetStartedEnvironmentAsync(fixture.App, tool, cancellationToken);
            await Assert.That(environment.Keys.Where(AwsEndpointKey)).IsEmpty().Because($"'{tool.Name}' must not get an endpoint.");
            await Assert.That(environment.Keys.Where(key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEmpty();
            await Assert.That(environment["AWS_ACCESS_KEY_ID"]).IsEqualTo(defaults.AccessKeyId);
            await Assert.That(environment["AWS_SECRET_ACCESS_KEY"]).IsEqualTo(defaults.SecretAccessKey);
            await Assert.That(environment["AWS_REGION"]).IsEqualTo(fixture.RegionName);
            await Assert.That(environment["AWS_EC2_METADATA_DISABLED"]).IsEqualTo("true");
        }
    }

    private static bool AwsEndpointKey(string key) => key.StartsWith("AWS_ENDPOINT_URL", StringComparison.Ordinal);
}
