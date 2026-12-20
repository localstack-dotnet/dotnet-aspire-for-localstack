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
        };

        foreach (var call in calls)
        {
            await Assert.That(call(floci)).IsSameReferenceAs(floci);
        }

        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await Assert.That(floci.Resource.Annotations).IsEmpty();
        await Assert.That(builder.Resources).DoesNotContain(floci.Resource);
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
