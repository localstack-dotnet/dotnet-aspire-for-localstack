using Aspire.Hosting.LocalStack.Floci;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Floci;

public class FlociContainerTests
{
    [Test]
    public async Task Default_Image_Is_The_Pinned_Floci_Tag()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var floci = builder.AddFlociForAws();
        var image = floci.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();

        await Assert.That(image.Registry).IsEqualTo(FlociAwsContainerImageTags.Registry);
        await Assert.That(image.Image).IsEqualTo(FlociAwsContainerImageTags.Image);
        await Assert.That(image.Tag).IsEqualTo(FlociAwsContainerImageTags.Tag);
        await Assert.That(image.SHA256).IsNull();
        await Assert.That(floci.Resource.HasAnnotationOfType<ManifestPublishingCallbackAnnotation>()).IsTrue();
    }

    [Test]
    public async Task Native_Image_Overrides_Remain_Effective()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var floci = builder.AddFlociForAws()
            .WithImageRegistry("mirror.example")
            .WithImage("custom/floci", "custom-tag");
        var image = floci.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();

        await Assert.That(image.Registry).IsEqualTo("mirror.example");
        await Assert.That(image.Image).IsEqualTo("custom/floci");
        await Assert.That(image.Tag).IsEqualTo("custom-tag");
    }

    [Test]
    public async Task Floci_Container_Writes_Only_Its_Own_Settings()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "synthetic-token-must-not-leak";
        var floci = builder.AddFlociForAws("floci", options => options.WithRegion("eu-west-3"));
        AllocateEndpoints(floci.Resource, hostPort: 4591);

        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            floci.Resource, builder.ExecutionContext, floci.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables["FLOCI_BASE_URL"]).IsEqualTo("http://localhost:4591");
        await Assert.That(variables["FLOCI_DEFAULT_REGION"]).IsEqualTo("eu-west-3");
        await Assert.That(variables["FLOCI_STORAGE_MODE"]).IsEqualTo("memory");
        await Assert.That(variables).DoesNotContainKey("QUARKUS_LOG_LEVEL");
        foreach (var forbidden in new[]
        {
            "LOCALSTACK_AUTH_TOKEN",
            "SERVICES",
            "EAGER_SERVICE_LOADING",
            "SQS_ENDPOINT_STRATEGY",
            "LOCALSTACK_HOST",
            "LS_LOG",
            "DOCKER_HOST",
        })
        {
            await Assert.That(variables).DoesNotContainKey(forbidden);
        }
    }

    [Test]
    public async Task Default_Region_Follows_Late_AwsSdkConfig_Reference()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(Amazon.RegionEndpoint.APNortheast1);
        var floci = builder.AddFlociForAws("floci").WithReference(awsConfig);
        AllocateEndpoints(floci.Resource, hostPort: 4592);

        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            floci.Resource, builder.ExecutionContext, floci.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables["FLOCI_DEFAULT_REGION"]).IsEqualTo("ap-northeast-1");
    }

    [Test]
    public async Task Floci_Base_Url_Uses_Allocated_Host_Port_And_Native_Override_Wins()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var hostView = builder.AddFlociForAws("floci-host");
        var custom = builder.AddFlociForAws("floci-custom").WithEnvironment("FLOCI_BASE_URL", "http://custom.example:9999");
        var containerView = builder.AddFlociForAws("floci-container");
        containerView.WithEnvironment("FLOCI_BASE_URL", containerView.GetEndpoint("http"));
        AllocateEndpoints(hostView.Resource, hostPort: 51234);
        AllocateEndpoints(custom.Resource, hostPort: 51235);
        AllocateEndpoints(containerView.Resource, hostPort: 51236);

        var hostEnv = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            hostView.Resource, builder.ExecutionContext, hostView.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        var customEnv = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            custom.Resource, builder.ExecutionContext, custom.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        var containerEnv = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            containerView.Resource, builder.ExecutionContext, containerView.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(hostEnv["FLOCI_BASE_URL"]).IsEqualTo("http://localhost:51234");
        await Assert.That(customEnv["FLOCI_BASE_URL"]).IsEqualTo("http://custom.example:9999");
        await Assert.That(containerEnv["FLOCI_BASE_URL"]).IsEqualTo("http://floci-container:4566");
    }

    [Test]
    [Arguments(ContainerLifetime.Session, null)]
    [Arguments(ContainerLifetime.Session, 1234)]
    [Arguments(ContainerLifetime.Persistent, null)]
    [Arguments(ContainerLifetime.Persistent, 1234)]
    public async Task Lifetime_Is_Native_And_Does_Not_Fix_A_Host_Port(ContainerLifetime lifetime, int? port)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var floci = builder.AddFlociForAws().WithLifetime(lifetime);
        if (port is not null)
        {
            floci.WithEndpoint("http", endpoint => endpoint.Port = port);
        }

        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var endpoint = floci.Resource.Annotations.OfType<EndpointAnnotation>().Single();
        await Assert.That(endpoint.Port).IsEqualTo(port);
        await Assert.That(endpoint.TargetPort).IsEqualTo(Constants.DefaultContainerPort);
        await Assert.That(floci.Resource.Annotations.OfType<ContainerLifetimeAnnotation>().Last().Lifetime).IsEqualTo(lifetime);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Docker_Socket_Mounts_Only_The_Socket_Without_Docker_Host_Or_Root(bool mountSocket)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var floci = builder.AddFlociForAws();
        AllocateEndpoints(floci.Resource, hostPort: 4593);
        if (mountSocket)
        {
            floci.WithDockerSocket();
        }

        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            floci.Resource, builder.ExecutionContext, floci.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        var mounts = floci.Resource.Annotations.OfType<ContainerMountAnnotation>().ToArray();
        await Assert.That(variables).DoesNotContainKey("DOCKER_HOST");
        await Assert.That(floci.Resource.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>()).IsEmpty();
        if (mountSocket)
        {
            var mount = mounts.Single();
            await Assert.That(mount.Type).IsEqualTo(ContainerMountType.BindMount);
            await Assert.That(mount.Source).IsEqualTo("/var/run/docker.sock");
            await Assert.That(mount.Target).IsEqualTo("/var/run/docker.sock");
        }
        else
        {
            await Assert.That(mounts).IsEmpty();
        }
    }

    [Test]
    [Arguments(LogLevel.Trace, "TRACE")]
    [Arguments(LogLevel.Debug, "DEBUG")]
    [Arguments(LogLevel.Information, "INFO")]
    [Arguments(LogLevel.Warning, "WARN")]
    [Arguments(LogLevel.Error, "ERROR")]
    [Arguments(LogLevel.Critical, "FATAL")]
    [Arguments(LogLevel.None, "OFF")]
    public async Task Floci_Log_Level_Maps_To_Quarkus(LogLevel level, string expected)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var floci = builder.AddFlociForAws().WithLogLevel(level);
        AllocateEndpoints(floci.Resource, hostPort: 4594);

        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            floci.Resource, builder.ExecutionContext, floci.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables["QUARKUS_LOG_LEVEL"]).IsEqualTo(expected);
        await Assert.That(variables).DoesNotContainKey("LS_LOG");
    }

    [Test]
    [Arguments((LogLevel)999)]
    [Arguments((LogLevel)(-1))]
    public async Task Floci_Log_Level_Rejects_Undefined_Values(LogLevel invalid)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var floci = builder.AddFlociForAws();

        var error = await Assert.That(() => floci.WithLogLevel(invalid)).ThrowsExactly<ArgumentOutOfRangeException>();
        await Assert.That(error!.ParamName).IsEqualTo("level");
    }

    [Test]
    [Arguments(null)]
    [Arguments("custom-floci-data")]
    public async Task WithDataVolume_Configures_Mount_And_Persistent_Mode_Without_Changing_Lifetime(string? customName)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var floci = builder.AddFlociForAws("floci").WithDataVolume(customName);
        AllocateEndpoints(floci.Resource, hostPort: 4595);

        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            floci.Resource, builder.ExecutionContext, floci.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        var mount = floci.Resource.Annotations.OfType<ContainerMountAnnotation>().Single();

        await Assert.That(mount.Type).IsEqualTo(ContainerMountType.Volume);
        await Assert.That(mount.Target).IsEqualTo("/app/data");
        if (customName is not null)
        {
            await Assert.That(mount.Source).IsEqualTo(customName);
        }
        else
        {
            await Assert.That(mount.Source).IsNotNull().And.IsNotEmpty();
        }

        await Assert.That(variables["FLOCI_STORAGE_MODE"]).IsEqualTo("persistent");
        await Assert.That(floci.Resource.Annotations.OfType<ContainerLifetimeAnnotation>().Last().Lifetime)
            .IsEqualTo(ContainerLifetime.Session);
    }

    [Test]
    public async Task Fluent_Methods_Are_No_Ops_On_A_Disabled_Floci()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var floci = builder.AddFlociForAws(configure: options => options.WithEnabled(false));
        var calls = new Func<IResourceBuilder<FlociAwsResource>, IResourceBuilder<FlociAwsResource>>[]
        {
            static b => b.WithDockerSocket(),
            static b => b.WithLogLevel(LogLevel.Debug),
            static b => b.WithLogLevel((LogLevel)999),
            static b => b.WithDataVolume("unused-volume"),
            static b => b.WithEagerServices(null!),
            static b => b.WithEagerServices((AwsEmulatorService)999, AwsEmulatorService.Sts),
            static b => b.WithEagerServices(AwsEmulatorService.Sqs),
        };

        foreach (var call in calls)
        {
            await Assert.That(call(floci)).IsSameReferenceAs(floci);
        }

        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await Assert.That(floci.Resource.Annotations).IsEmpty();
        await Assert.That(floci.Resource.RequiredServices).IsEmpty();
        await Assert.That(builder.Resources).DoesNotContain(floci.Resource);
    }

    [Test]
    [Arguments(AwsEmulatorService.Sts, "Sts", "sts")]
    [Arguments(AwsEmulatorService.Signin, "Signin", "signin")]
    [Arguments(AwsEmulatorService.Ec2InstanceConnect, "Ec2InstanceConnect", "ec2-instance-connect")]
    public async Task Explicit_Hidden_Service_Fails_Before_Start(AwsEmulatorService hiddenService, string serviceName, string statusKey)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddFlociForAws("floci-hidden").WithEagerServices(hiddenService);
        var template = builder.AddAWSCloudFormationTemplate("template", "not-read.template");
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app))
            .ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message)
            .Contains("floci-hidden")
            .And.Contains("Floci")
            .And.Contains(serviceName)
            .And.Contains(statusKey);
        await Assert.That(template.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        await Assert.That(template.Resource.CloudFormationClient).IsNull();

        // Without an explicit requirement on a hidden service, Floci starts cleanly and an ordinary SDK client still constructs.
        var ordinaryBuilder = AwsBridgeTests.CreateRunBuilder();
        ordinaryBuilder.AddFlociForAws("floci-ordinary");
        await using var ordinaryApp = ordinaryBuilder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(ordinaryApp);
        using var stsClient = new Amazon.SecurityToken.AmazonSecurityTokenServiceClient(
            new Amazon.Runtime.BasicAWSCredentials("accessKey", "secretKey"),
            new Amazon.SecurityToken.AmazonSecurityTokenServiceConfig
            {
                ServiceURL = "http://localhost:4566",
                AuthenticationRegion = "us-east-1",
            });
        await Assert.That(stsClient.Config.ServiceURL).IsEqualTo("http://localhost:4566/");
    }

    [Test]
    [Arguments(AwsEmulatorService.Pinpoint, "Pinpoint")]
    [Arguments(AwsEmulatorService.Es, "Es")]
    public async Task Explicit_Unlisted_Service_Fails_Before_Start(AwsEmulatorService unlistedService, string serviceName)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddFlociForAws("floci-unlisted").WithEagerServices(unlistedService);
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app))
            .ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("floci-unlisted").And.Contains("Floci").And.Contains(serviceName);
    }

    [Test]
    public async Task Unmatched_Floci_Image_With_Eager_Services_Fails_Before_Start()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddFlociForAws("floci-custom")
            .WithImageTag("9.9.9")
            .WithEagerServices(AwsEmulatorService.Sqs);
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app))
            .ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("floci-custom").And.Contains("Floci").And.Contains("9.9.9");
    }

    [Test]
    public async Task Shared_Status_Key_Is_Required_Once()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var floci = builder.AddFlociForAws("floci-shared")
            .WithEagerServices(
                AwsEmulatorService.Sqs,
                AwsEmulatorService.Sqs,
                AwsEmulatorService.DynamoDb,
                AwsEmulatorService.DynamoDbStreams,
                AwsEmulatorService.StepFunctions);
        AllocateEndpoints(floci.Resource, hostPort: 4597);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var resolvedKeys = floci.Resource.ResolveRequiredServiceKeys();
        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            floci.Resource, builder.ExecutionContext, floci.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        // DynamoDb and DynamoDbStreams share 'dynamodb'; StepFunctions maps to external status key 'states' (not configKey 'stepfunctions').
        await Assert.That(resolvedKeys)
            .IsEquivalentTo(["sqs", "dynamodb", "states"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        // No LocalStack switches or Floci service-disabling env vars are emitted; unrelated services stay enabled.
        await Assert.That(variables).DoesNotContainKey("SERVICES").And.DoesNotContainKey("EAGER_SERVICE_LOADING");
        await Assert.That(variables.Keys.Where(static k => k.StartsWith("FLOCI_SERVICES_", StringComparison.Ordinal))).IsEmpty();
    }

    [Test]
    public async Task Replacing_Requirements_Updates_The_Effective_Set()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var floci = builder.AddFlociForAws("floci-replace")
            .WithEagerServices(AwsEmulatorService.Sqs)
            .WithEagerServices(AwsEmulatorService.S3)
            .WithEagerServices();
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(floci.Resource.ResolveRequiredServiceKeys())
            .IsEquivalentTo(["s3"], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var disabledBuilder = AwsBridgeTests.CreateRunBuilder();
        var disabled = disabledBuilder.AddFlociForAws("floci-disabled", options => options.WithEnabled(false))
            .WithEagerServices(AwsEmulatorService.Sts)
            .WithEagerServices((AwsEmulatorService)999);
        await using var disabledApp = disabledBuilder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(disabledApp);

        await Assert.That(disabled.Resource.RequiredServices).IsEmpty();
        var healthOptions = disabledApp.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HealthCheckServiceOptions>>().Value;
        await Assert.That(healthOptions.Registrations.Any(r => r.Name == FlociHealthCheck.RegistrationName("floci-disabled"))).IsFalse();
    }

    [Test]
    [Arguments((AwsEmulatorService)999)]
    [Arguments((AwsEmulatorService)(-1))]
    public async Task WithEagerServices_Rejects_Undefined_Enum_Values_At_Call_Site(AwsEmulatorService invalid)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var floci = builder.AddFlociForAws();

        var error = await Assert.That(() => floci.WithEagerServices(AwsEmulatorService.Sqs, invalid))
            .ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(error!.ParamName).IsEqualTo("services");
        await Assert.That(floci.Resource.RequiredServices).IsEmpty();
    }

    [Test]
    public async Task Floci_Entry_Name_In_LocalStack_And_Guard_Messages_Matches_Nameof()
    {
        const string expectedEntry = nameof(FlociAwsResourceBuilderExtensions.AddFlociForAws);

        var activationBuilder = AwsBridgeTests.CreateRunBuilder();
        var localStack = activationBuilder.AddLocalStack("enabled");
        await using var activationApp = activationBuilder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(activationApp);
        await activationApp.Services.GetRequiredService<LocalStackActivationImageCapture>().StartAsync(CancellationToken.None);
        var endpoint = localStack.Resource.Annotations.OfType<EndpointAnnotation>().Single();
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", 4596, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
        await activationApp.Services.GetRequiredService<Aspire.Hosting.Eventing.IDistributedApplicationEventing>()
            .PublishAsync(new BeforeResourceStartedEvent(localStack.Resource, activationApp.Services));
        var context = new EnvironmentCallbackContext(activationBuilder.ExecutionContext, localStack.Resource);
        var activationError = await Assert.That(async () =>
        {
            foreach (var annotation in localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
            {
                await annotation.Callback(context);
            }
        }).ThrowsExactly<DistributedApplicationException>();
        await Assert.That(activationError!.Message).Contains(expectedEntry + "()");

        var guardBuilder = AwsBridgeTests.CreateRunBuilder();
        guardBuilder.AddFlociForAws("ours");
        guardBuilder.AddFlociAws("toolkit");
        await using var guardApp = guardBuilder.Build();
        var guardError = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(guardApp))
            .ThrowsExactly<DistributedApplicationException>();
        await Assert.That(guardError!.Message).Contains(expectedEntry + "(...)");
    }

    private static void AllocateEndpoints(FlociAwsResource resource, int hostPort)
    {
        var endpoint = resource.Annotations.OfType<EndpointAnnotation>().Single(annotation => annotation.Name == "http");
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", hostPort, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
            new AllocatedEndpoint(endpoint, resource.Name, Constants.DefaultContainerPort, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.DefaultAspireContainerNetwork));
    }
}
