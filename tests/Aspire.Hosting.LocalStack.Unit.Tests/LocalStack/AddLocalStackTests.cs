using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public class AddLocalStackTests
{
    [Test]
    public async Task AddLocalStack_Returns_A_Builder_When_Disabled_And_Adds_No_Resource()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = "false";
        builder.Configuration["Aspire:Hosting:LocalStack:Region"] = " ";
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = "";
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = " ";

        var localStack = builder.AddLocalStack();

        await Assert.That(localStack).IsNotNull();
        await Assert.That(localStack.Resource.IsEnabled).IsFalse();
        await Assert.That(builder.Resources.OfType<LocalStackResource>()).IsEmpty();
        await Assert.That(localStack.Resource.Annotations).IsEmpty();
        await using var app = builder.Build();
        var healthChecks = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        await Assert.That(healthChecks.Registrations.Select(static registration => registration.Name))
            .DoesNotContain("localstack_health_localstack");
    }

    [Test]
    public async Task AddLocalStack_Is_Enabled_By_Default()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var localStack = builder.AddLocalStack();

        await Assert.That(localStack.Resource.IsEnabled).IsTrue();
        await Assert.That(localStack.Resource.Name).IsEqualTo("localstack");
        await Assert.That(builder.Resources).Contains(localStack.Resource);
    }

    [Test]
    public async Task Explicit_Region_Beats_The_Referenced_AwsSdkConfig()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(Amazon.RegionEndpoint.APSouth1);

        var localStack = builder.AddLocalStack(configure: options => options.WithRegion("eu-north-1")).WithReference(awsConfig);

        await Assert.That(localStack.Resource.Identity.Region).IsEqualTo("eu-north-1");
    }

    [Test]
    public async Task Referenced_AwsSdkConfig_Supplies_The_Region_When_None_Is_Set()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(Amazon.RegionEndpoint.APSouth1);

        var localStack = builder.AddLocalStack().WithReference(awsConfig);

        await Assert.That(localStack.Resource.Identity.Region).IsEqualTo("ap-south-1");
    }

    [Test]
    public async Task Session_Token_Is_Optional()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var localStack = builder.AddLocalStack();

        await Assert.That(localStack.Resource.Identity.SessionToken).IsNull();
    }

    [Test]
    public async Task Container_Setup_Is_A_No_Op_On_A_Disabled_Resource()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack(configure: options => options.WithEnabled(false));

        var result = localStack.WithAuthToken(null!).WithLegacyRuntime().WithEagerServices(LocalStackServices.Sqs)
            .WithDockerSocket().WithLogLevel(LocalStackLogLevel.Debug);

        await Assert.That(result).IsSameReferenceAs(localStack);
        await Assert.That(result.Resource.Annotations).IsEmpty();
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    [Test]
    [Arguments("", "valid-secret", "AccessKeyId")]
    [Arguments("valid-access", " ", "SecretAccessKey")]
    [Arguments(" ", "", "AccessKeyId, SecretAccessKey")]
    public async Task Enabled_With_Blank_Credentials_Throws_Naming_Properties_Not_Values(
        string accessKey, string secretKey, string invalidProperties)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = accessKey;
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = secretKey;
        builder.Configuration["Aspire:Hosting:LocalStack:SessionToken"] = "private-token-probe";

        var exception = await Assert.That(() => builder.AddLocalStack()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(exception!.Message).Contains(invalidProperties);
        await Assert.That(exception.Message).DoesNotContain("valid-access");
        await Assert.That(exception.Message).DoesNotContain("valid-secret");
        await Assert.That(exception.Message).DoesNotContain("private-token-probe");
    }

    [Test]
    [Arguments("Region")]
    [Arguments("SessionToken")]
    public async Task Enabled_Options_Reject_Blank_Explicit_Values(string property)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration[$"Aspire:Hosting:LocalStack:{property}"] = " ";
        var exception = await Assert.That(() => builder.AddLocalStack()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(exception!.Message).Contains(property);
    }

    [Test]
    public async Task Legacy_Section_Is_Ignored_With_A_Warning_Naming_The_Canonical_Key()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["LocalStack:UseLocalStack"] = "false";
        builder.Configuration["LocalStack:Session:RegionName"] = "sa-east-1";
        builder.Configuration["DcpPublisher:CliPath"] = "model-only-dcp";
        builder.Configuration["DcpPublisher:DashboardPath"] = "model-only-dashboard";
        var logger = Substitute.For<ILogger<DistributedApplication>>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        builder.Services.AddSingleton(logger);

        var localStack = builder.AddLocalStack();
        builder.AddLocalStack("second-localstack", options => options.WithEnabled(false));
        await using var app = builder.Build();
        await Assert.That(logger.ReceivedCalls().Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log))).IsEmpty();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();
        foreach (var subscriber in app.Services.GetServices<IDistributedApplicationEventingSubscriber>())
        {
            await subscriber.SubscribeAsync(eventing, builder.ExecutionContext, CancellationToken.None);
        }

        await eventing.PublishAsync(new BeforeStartEvent(app.Services, model));

        await Assert.That(localStack.Resource.IsEnabled).IsTrue();
        await Assert.That(localStack.Resource.Identity.Region).IsEqualTo("us-east-1");
        var warnings = logger.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log) && call.GetArguments()[0] is LogLevel.Warning)
            .Select(static call => call.GetArguments()[2]?.ToString())
            .ToArray();
        await Assert.That(warnings).HasSingleItem();
        await Assert.That(warnings[0]).Contains("Aspire:Hosting:LocalStack:Enabled");
        await Assert.That(warnings[0]).Contains("UPGRADING.md");
        await Assert.That(warnings[0]).DoesNotContain("sa-east-1");
    }

    [Test]
    public async Task Configure_Runs_After_The_Canonical_Section()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        AddCanonicalLocalStackConfiguration(builder, enabled: true, region: "eu-west-1");
        var callbackObservedCanonicalValues = false;

        var result = builder.AddLocalStack(
            "localstack",
            configure: options =>
            {
                callbackObservedCanonicalValues = options is
                {
                    Enabled: true,
                    Region: "eu-west-1",
                    AccessKeyId: "canonical-key",
                    SecretAccessKey: "canonical-secret",
                    SessionToken: "canonical-token",
                };

                options.Region = "eu-central-1";
            });

        await Assert.That(result).IsNotNull();
        await Assert.That(callbackObservedCanonicalValues).IsTrue();
        await Assert.That(result.Resource.Identity.Region).IsEqualTo("eu-central-1");
    }

    [Test]
    public async Task Configure_Can_Enable_A_Disabled_Section_And_Override_Credentials()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        AddCanonicalLocalStackConfiguration(builder, enabled: false, region: "eu-west-1");

        var localStack = builder.AddLocalStack(configure: options =>
            options.WithEnabled(true).WithCredentials("override-key", "override-secret", "override-token"));

        await Assert.That(localStack.Resource.IsEnabled).IsTrue();
        var identity = localStack.Resource.Identity;
        await Assert.That(identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(identity.AccessKeyId).IsEqualTo("override-key");
        await Assert.That(identity.SecretAccessKey).IsEqualTo("override-secret");
        await Assert.That(identity.SessionToken).IsEqualTo("override-token");
    }

    [Test]
    public async Task AddLocalStack_Should_Create_LocalStack_Resource_When_UseLocalStack_Is_True()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack("localstack", options => options.WithEnabled(true));

        await Assert.That(result).IsNotNull();
        await Assert.That(result.Resource).IsNotNull();
        await Assert.That(result.Resource).IsTypeOf<LocalStackResource>();
    }

    [Test]
    public async Task AddLocalStack_Should_Use_Default_Name_When_Not_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack(configure: options => options.WithEnabled(true));

        await Assert.That(result).IsNotNull();
        await Assert.That(result.Resource.Name).IsEqualTo("localstack");
    }

    [Test]
    public async Task AddLocalStack_Should_Use_Custom_Name_When_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        const string customName = "my-localstack";

        var result = builder.AddLocalStack(customName, options => options.WithEnabled(true));

        await Assert.That(result).IsNotNull();
        await Assert.That(result.Resource.Name).IsEqualTo(customName);
    }

    [Test]
    public async Task Native_Container_Settings_Apply_To_The_Added_Resource()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var result = builder.AddLocalStack("localstack", options => options.WithEnabled(true))
            .WithEnvironment("DEBUG", "1").WithLogLevel(LocalStackLogLevel.Debug);

        await Assert.That(result).IsNotNull();
        var env = await EvaluateContainerEnvironment(result);
        await Assert.That(env["DEBUG"]).IsEqualTo("1");
        await Assert.That(env["LS_LOG"]).IsEqualTo("debug");
    }

    [Test]
    public async Task AddLocalStack_Should_Throw_ArgumentNullException_When_Builder_Is_Null()
    {
        IDistributedApplicationBuilder builder = null!;

        await Assert.That(() => builder.AddLocalStack("localstack", options => options.WithEnabled(true))).ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    [Arguments("")]
    [Arguments("   ")]
    public async Task AddLocalStack_Should_Throw_ArgumentException_When_Name_Is_Invalid(string invalidName)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        await Assert.That(() => builder.AddLocalStack(invalidName, options => options.WithEnabled(true))).ThrowsExactly<ArgumentException>();
    }

    [Test]
    public async Task AddLocalStack_Should_Set_EAGER_SERVICE_LOADING_When_EagerLoadedServices_Configured()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack().WithEagerServices(LocalStackServices.Sqs);

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;

        // Verify the resource was created
        await Assert.That(resource).IsNotNull();

        // Verify eager loading environment variable would be set
        var envAnnotations = resource.Annotations.OfType<EnvironmentCallbackAnnotation>();
        await Assert.That(envAnnotations).IsNotEmpty();
        var env = await EvaluateContainerEnvironment(result);
        await Assert.That(env["EAGER_SERVICE_LOADING"]).IsEqualTo("1");
    }

    [Test]
    public async Task AddLocalStack_Should_Set_SERVICES_Environment_Variable_With_Comma_Separated_Services()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack().WithEagerServices(LocalStackServices.Sqs, LocalStackServices.DynamoDb, LocalStackServices.S3);

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        // Environment variables are set through annotations
        var envAnnotations = resource.Annotations.OfType<EnvironmentCallbackAnnotation>();
        await Assert.That(envAnnotations).IsNotEmpty();
        var env = await EvaluateContainerEnvironment(result);
        await Assert.That(env["SERVICES"]).IsEqualTo("sqs,dynamodb,s3");
    }

    [Test]
    public async Task AddLocalStack_Should_Not_Set_EAGER_SERVICE_LOADING_When_EagerLoadedServices_Empty()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack().WithEagerServices();

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();
        var env = await EvaluateContainerEnvironment(result);
        await Assert.That(env.ContainsKey("EAGER_SERVICE_LOADING")).IsFalse();
    }

    [Test]
    public async Task AddLocalStack_Should_Throw_When_EagerLoadedServices_Conflicts_With_AdditionalEnvVars_SERVICES()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack().WithEnvironment("SERVICES", "lambda").WithEagerServices(LocalStackServices.Sqs);
        var exception = await Assert.That(async () => await EvaluateContainerEnvironment(result))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(exception!.Message).Contains("Cannot set 'SERVICES'", StringComparison.OrdinalIgnoreCase);
        await Assert.That(exception.Message).Contains("WithEagerServices", StringComparison.OrdinalIgnoreCase);
    }

    [Test]
    public async Task AddLocalStack_Should_Throw_When_EagerLoadedServices_Conflicts_With_AdditionalEnvVars_EAGER_SERVICE_LOADING()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack().WithEnvironment("EAGER_SERVICE_LOADING", "1").WithEagerServices(LocalStackServices.Sqs);
        var exception = await Assert.That(async () => await EvaluateContainerEnvironment(result))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(exception!.Message).Contains("Cannot set", StringComparison.OrdinalIgnoreCase);
        await Assert.That(exception.Message).Contains("EAGER_SERVICE_LOADING", StringComparison.OrdinalIgnoreCase);
    }

    [Test]
    [Arguments("")]
    [Arguments(" ")]
    [Arguments("sqs,sns")]
    public async Task Eager_Services_Reject_Blank_Or_Comma_Names(string service)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var exception = await Assert.That(() => builder.AddLocalStack().WithEagerServices(service))
            .ThrowsExactly<ArgumentException>();

        await Assert.That(exception!.ParamName).IsEqualTo("services");
    }

    [Test]
    public async Task AddLocalStack_Should_Mount_Docker_Socket_When_EnableDockerSocket_Is_True()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack().WithDockerSocket();

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        // Verify the Docker socket bind mount annotation exists
        var mountAnnotations = resource.Annotations.OfType<ContainerMountAnnotation>();
        var dockerSocketMount = mountAnnotations.FirstOrDefault
            (m => m is { Source: "/var/run/docker.sock", Target: "/var/run/docker.sock", Type: ContainerMountType.BindMount });

        await Assert.That(dockerSocketMount).IsNotNull();
    }

    [Test]
    public async Task AddLocalStack_Should_Not_Mount_Docker_Socket_By_Default()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack();

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        // Verify no Docker socket bind mount annotation exists when not configured
        var mountAnnotations = resource.Annotations.OfType<ContainerMountAnnotation>();
        var dockerSocketMount = mountAnnotations.FirstOrDefault
            (m => m is { Source: "/var/run/docker.sock", Target: "/var/run/docker.sock" });

        await Assert.That(dockerSocketMount).IsNull();
    }

    [Test]
    [Arguments(ContainerLifetime.Session, null, null)]
    [Arguments(ContainerLifetime.Session, 1234, 1234)]
    [Arguments(ContainerLifetime.Persistent, null, Constants.DefaultContainerPort)]
    [Arguments(ContainerLifetime.Persistent, 1234, 1234)]
    public async Task AddLocalStack_Should_Set_Endpoint_Port(ContainerLifetime lifetime, int? port, int? expectedPort)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        builder.Configuration["DcpPublisher:CliPath"] = "model-only-dcp";
        builder.Configuration["DcpPublisher:DashboardPath"] = "model-only-dashboard";
        var result = builder.AddLocalStack().WithLifetime(lifetime);
        if (port.HasValue)
        {
            result.WithEndpoint("http", endpoint => endpoint.Port = port);
        }

        await using var app = builder.Build();
        await app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()));

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        // Verify endpoint port configuration
        var endpointAnnotations = resource.Annotations.OfType<EndpointAnnotation>();
        var httpEndpoint = endpointAnnotations.FirstOrDefault(e => e is { Name: "http" });

        await Assert.That(httpEndpoint).IsNotNull();
        await Assert.That(httpEndpoint!.Port).IsEqualTo(expectedPort);
    }

    [Test]
    public async Task AddLocalStack_Should_Use_Default_Container_Image_Values_When_Not_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack();

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        // Verify default image annotations
        var imageAnnotation = resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        await Assert.That(imageAnnotation.Registry).IsEqualTo("docker.io");
        await Assert.That(imageAnnotation.Image).IsEqualTo("localstack/localstack");
        await Assert.That(imageAnnotation.Tag).IsEqualTo("2026.10.6");
    }

    [Test]
    public async Task AddLocalStack_Should_Use_Custom_Container_Registry_When_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        const string customRegistry = "artifactory.company.com";

        var result = builder.AddLocalStack().WithImageRegistry(customRegistry);

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        var imageAnnotation = resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        await Assert.That(imageAnnotation.Registry).IsEqualTo(customRegistry);
        await Assert.That(imageAnnotation.Image).IsEqualTo("localstack/localstack"); // Default image
        await Assert.That(imageAnnotation.Tag).IsEqualTo("2026.10.6"); // Default tag
    }

    [Test]
    public async Task AddLocalStack_Should_Use_Custom_Container_Image_When_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        const string customImage = "custom/localstack";

        var result = builder.AddLocalStack().WithImage(customImage, LocalStackContainerImageTags.Tag);

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        var imageAnnotation = resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        await Assert.That(imageAnnotation.Registry).IsEqualTo("docker.io"); // Default registry
        await Assert.That(imageAnnotation.Image).IsEqualTo(customImage);
        await Assert.That(imageAnnotation.Tag).IsEqualTo("2026.10.6"); // Default tag
    }

    [Test]
    public async Task AddLocalStack_Should_Use_Custom_Container_ImageTag_When_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        const string customTag = "4.9.2";

        var result = builder.AddLocalStack().WithImageTag(customTag);

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        var imageAnnotation = resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        await Assert.That(imageAnnotation.Registry).IsEqualTo("docker.io"); // Default registry
        await Assert.That(imageAnnotation.Image).IsEqualTo("localstack/localstack"); // Default image
        await Assert.That(imageAnnotation.Tag).IsEqualTo(customTag);
    }

    [Test]
    public async Task AddLocalStack_Should_Use_All_Custom_Container_Image_Values_When_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        const string customRegistry = "artifactory.company.com";
        const string customImage = "docker-mirrors/localstack/localstack";
        const string customTag = "4.9.2";

        var result = builder.AddLocalStack().WithImage(customImage, customTag).WithImageRegistry(customRegistry);

        await Assert.That(result).IsNotNull();
        var resource = result.Resource;
        await Assert.That(resource).IsNotNull();

        var imageAnnotation = resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        await Assert.That(imageAnnotation.Registry).IsEqualTo(customRegistry);
        await Assert.That(imageAnnotation.Image).IsEqualTo(customImage);
        await Assert.That(imageAnnotation.Tag).IsEqualTo(customTag);
    }

    private static void AddCanonicalLocalStackConfiguration(
        IDistributedApplicationBuilder builder,
        bool enabled,
        string region)
    {
        builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = enabled.ToString();
        builder.Configuration["Aspire:Hosting:LocalStack:Region"] = region;
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = "canonical-key";
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = "canonical-secret";
        builder.Configuration["Aspire:Hosting:LocalStack:SessionToken"] = "canonical-token";
    }

    private static async Task<IDictionary<string, object>> EvaluateContainerEnvironment(IResourceBuilder<LocalStackResource> builder)
    {
        var context = new EnvironmentCallbackContext(builder.ApplicationBuilder.ExecutionContext, builder.Resource);
        foreach (var annotation in builder.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return context.EnvironmentVariables;
    }
}
