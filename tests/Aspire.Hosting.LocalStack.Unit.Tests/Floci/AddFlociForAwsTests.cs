using Amazon;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Floci;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Floci;

public sealed class AddFlociForAwsTests
{
    [Test]
    public async Task AddFlociForAws_Is_Enabled_By_Default()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var floci = builder.AddFlociForAws();

        await Assert.That(floci.Resource.IsEnabled).IsTrue();
        await Assert.That(floci.Resource.Name).IsEqualTo("floci");
        await Assert.That(builder.Resources).Contains(floci.Resource);
        await Assert.That(floci.Resource.Identity.Region).IsEqualTo("us-east-1");
        await Assert.That(floci.Resource.Identity.AccessKeyId).IsEqualTo("accessKey");
        await Assert.That(floci.Resource.Identity.SecretAccessKey).IsEqualTo("secretKey");
        await Assert.That(floci.Resource.Identity.SessionToken).IsNull();
    }

    [Test]
    public async Task AddFlociForAws_Returns_A_Builder_When_Disabled_And_Adds_No_Resource()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:Floci:Aws:Enabled"] = "false";
        builder.Configuration["Aspire:Hosting:Floci:Aws:Region"] = " ";
        builder.Configuration["Aspire:Hosting:Floci:Aws:AccessKeyId"] = "";
        builder.Configuration["Aspire:Hosting:Floci:Aws:SecretAccessKey"] = " ";

        var floci = builder.AddFlociForAws();

        await Assert.That(floci).IsNotNull();
        await Assert.That(floci.Resource.IsEnabled).IsFalse();
        await Assert.That(builder.Resources.OfType<FlociAwsResource>()).IsEmpty();
        await Assert.That(floci.Resource.Annotations).IsEmpty();
        await using var app = builder.Build();
        var healthChecks = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        await Assert.That(healthChecks.Registrations.Select(static registration => registration.Name))
            .DoesNotContain(FlociHealthCheck.RegistrationName("floci"));
    }

    [Test]
    public async Task Configure_Runs_After_The_Floci_Section()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:LocalStack:Region"] = "sa-east-1";
        builder.Configuration["Aspire:Hosting:Floci:Aws:Enabled"] = "true";
        builder.Configuration["Aspire:Hosting:Floci:Aws:Region"] = "eu-west-1";
        builder.Configuration["Aspire:Hosting:Floci:Aws:AccessKeyId"] = "floci-key";
        builder.Configuration["Aspire:Hosting:Floci:Aws:SecretAccessKey"] = "floci-secret";
        builder.Configuration["Aspire:Hosting:Floci:Aws:SessionToken"] = "floci-token";
        builder.Configuration["Aspire:Hosting:Floci:Aws:ConnectionStyle"] = "AwsSdk";
        var callbackObservedSectionValues = false;

        var floci = builder.AddFlociForAws(
            "floci-custom",
            configure: options =>
            {
                callbackObservedSectionValues = options is
                {
                    Enabled: true,
                    Region: "eu-west-1",
                    AccessKeyId: "floci-key",
                    SecretAccessKey: "floci-secret",
                    SessionToken: "floci-token",
                    ConnectionStyle: AwsConnectionStyle.AwsSdk,
                };

                options.WithRegion("eu-central-1");
            });

        await Assert.That(callbackObservedSectionValues).IsTrue();
        await Assert.That(floci.Resource.Name).IsEqualTo("floci-custom");
        await Assert.That(floci.Resource.Identity.Region).IsEqualTo("eu-central-1");
        await Assert.That(floci.Resource.Identity.AccessKeyId).IsEqualTo("floci-key");
        await Assert.That(floci.Resource.Identity.SecretAccessKey).IsEqualTo("floci-secret");
        await Assert.That(floci.Resource.Identity.SessionToken).IsEqualTo("floci-token");
    }

    [Test]
    public async Task Configure_Can_Enable_A_Disabled_Section_And_Override_Credentials()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:Floci:Aws:Enabled"] = "false";
        builder.Configuration["Aspire:Hosting:Floci:Aws:Region"] = "eu-west-1";

        var floci = builder.AddFlociForAws(configure: options =>
            options.WithEnabled(true).WithCredentials("override-key", "override-secret", "override-token"));

        await Assert.That(floci.Resource.IsEnabled).IsTrue();
        await Assert.That(floci.Resource.Identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(floci.Resource.Identity.AccessKeyId).IsEqualTo("override-key");
        await Assert.That(floci.Resource.Identity.SecretAccessKey).IsEqualTo("override-secret");
        await Assert.That(floci.Resource.Identity.SessionToken).IsEqualTo("override-token");
    }

    [Test]
    public async Task Explicit_Region_Beats_The_Referenced_AwsSdkConfig()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.APSouth1);

        var floci = builder.AddFlociForAws(configure: options => options.WithRegion("eu-north-1")).WithReference(awsConfig);

        await Assert.That(floci.Resource.Identity.Region).IsEqualTo("eu-north-1");
    }

    [Test]
    public async Task Referenced_AwsSdkConfig_Supplies_The_Region_When_None_Is_Set()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.APSouth1);

        var floci = builder.AddFlociForAws().WithReference(awsConfig);

        await Assert.That(floci.Resource.Identity.Region).IsEqualTo("ap-south-1");
    }

    [Test]
    [Arguments("", "valid-secret", "AccessKeyId")]
    [Arguments("valid-access", " ", "SecretAccessKey")]
    [Arguments(" ", "", "AccessKeyId, SecretAccessKey")]
    public async Task Enabled_With_Blank_Credentials_Throws_Naming_Floci_And_Properties_Not_Values(
        string accessKey, string secretKey, string invalidProperties)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:Floci:Aws:AccessKeyId"] = accessKey;
        builder.Configuration["Aspire:Hosting:Floci:Aws:SecretAccessKey"] = secretKey;
        builder.Configuration["Aspire:Hosting:Floci:Aws:SessionToken"] = "private-token-probe";

        var exception = await Assert.That(() => builder.AddFlociForAws()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(exception!.Message).Contains("Floci").And.Contains(invalidProperties);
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
        builder.Configuration[$"Aspire:Hosting:Floci:Aws:{property}"] = " ";

        var exception = await Assert.That(() => builder.AddFlociForAws()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(exception!.Message).Contains("Floci").And.Contains(property);
    }

    [Test]
    public async Task No_Activation_Token_Is_Read_Or_Bound_When_Configured()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var floci = builder.AddFlociForAws("floci");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var env = await EvaluateContainerEnvironment(floci);

        await Assert.That(trap.Reads).IsEqualTo(0);
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
        await Assert.That(env).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Disabled_Reference_Does_Not_Select_The_Enabled_Sibling(bool flociEnabled)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var logger = Substitute.For<ILogger<DistributedApplication>>();
        logger.IsEnabled(LogLevel.Information).Returns(true);
        builder.Services.AddSingleton(logger);

        var floci = builder.AddFlociForAws("floci", options => options
            .WithEnabled(flociEnabled)
            .WithRegion("eu-west-2")
            .WithCredentials("floci-key", "floci-secret"));
        var localStack = builder.AddLocalStack("localstack", options => options
                .WithEnabled(!flociEnabled)
                .WithRegion("eu-central-1")
                .WithCredentials("ls-key", "ls-secret"))
            .WithLegacyRuntime();

        IResourceBuilder<IResourceWithEndpoints> enabled = flociEnabled ? floci : localStack;
        var expectedName = flociEnabled ? "floci" : "localstack";
        var expectedRegion = flociEnabled ? "eu-west-2" : "eu-central-1";
        var expectedPort = flociEnabled ? 4611 : 4612;
        AllocateHostEndpoint(enabled.Resource, expectedPort);

        var disabledOnly = builder.AddContainer("third-party-disabled-only", "example/app");
        var badIdentity = builder.AddContainer("bad-identity", "example/app")
            .WithEnvironment("AWS_ACCESS_KEY_ID", "synthetic-foreign-key");
        var bothReferenced = builder.AddContainer("third-party-both", "example/app");

        if (flociEnabled)
        {
            disabledOnly.WithReference(localStack);
            badIdentity.WithReference(localStack);
            bothReferenced.WithReference(localStack).WithReference(floci);
        }
        else
        {
            disabledOnly.WithReference(floci);
            badIdentity.WithReference(floci);
            bothReferenced.WithReference(floci).WithReference(localStack);
        }

        var stack = builder.AddAWSCloudFormationStack("independent-stack", "physical-stack");
        var stackConsumer = builder.AddContainer("stack-consumer", "example/app").WithReference(stack);
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(disabledOnly.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        await Assert.That(disabledOnly.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()).IsEmpty();
        await Assert.That(disabledOnly.Resource.Annotations.OfType<AwsAutoWiredAnnotation>()).IsEmpty();
        var disabledOnlyEnv = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            disabledOnly.Resource, builder.ExecutionContext, disabledOnly.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        await Assert.That(disabledOnlyEnv.Keys.Where(key =>
            key.StartsWith("AWS_", StringComparison.Ordinal) || key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEmpty();

        // Identity inspection still runs on the container that only referenced the disabled handle.
        var sentinelError = await Assert.That(async () =>
            await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
                badIdentity.Resource, builder.ExecutionContext, badIdentity.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork))
            .ThrowsExactly<DistributedApplicationException>();
        await Assert.That(sentinelError!.Message).Contains("bad-identity").And.Contains("AWS_ACCESS_KEY_ID");

        await Assert.That(bothReferenced.Resource.Annotations.OfType<AwsAutoWiredAnnotation>().Select(annotation => annotation.Emulator.Name))
            .IsEquivalentTo([expectedName], CollectionOrdering.Matching);
        await Assert.That(bothReferenced.Resource.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name))
            .IsEquivalentTo([expectedName], CollectionOrdering.Matching);
        await Assert.That(bothReferenced.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Select(rel => (rel.Resource.Name, rel.Type)))
            .IsEquivalentTo([(expectedName, "WaitFor"), (expectedName, "Reference")], CollectionOrdering.Matching);
        var bothEnv = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            bothReferenced.Resource, builder.ExecutionContext, bothReferenced.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        await Assert.That(bothEnv["AWS_ENDPOINT_URL"]).IsEqualTo($"http://localhost:{expectedPort}");
        await Assert.That(bothEnv["AWS_REGION"]).IsEqualTo(expectedRegion);

        await Assert.That(stack.Resource.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name))
            .IsEquivalentTo([expectedName], CollectionOrdering.Matching);
        await Assert.That(stackConsumer.Resource.Annotations.OfType<AwsAutoWiredAnnotation>().Select(annotation => annotation.Emulator.Name))
            .IsEquivalentTo([expectedName], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Toolkit_And_Floci_Backend_Compile_Together()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var ours = builder.AddFlociForAws("ours")
            .WithDockerSocket()
            .WithDataVolume("ours-data")
            .WithLogLevel(LogLevel.Warning);
        var toolkit = builder.AddFlociAws("toolkit")
            .WithDockerSocket()
            .WithDataVolume("toolkit-data");
        var azure = builder.AddFlociAzure("toolkit-azure");
        var worker = builder.AddContainer("worker", "example/app")
            .WithReference(ours)
            .WithReference(toolkit)
            .WithReference(azure);

        await Assert.That(ours.Resource).IsTypeOf<FlociAwsResource>();
        await Assert.That(toolkit.Resource).IsTypeOf<FlociAwsContainerResource>();
        await Assert.That(azure.Resource).IsTypeOf<FlociAzureContainerResource>();
        await Assert.That(worker.Resource.Name).IsEqualTo("worker");
    }

    [Test]
    public async Task AddFlociForAws_Throws_On_Null_Builder()
    {
        IDistributedApplicationBuilder nullBuilder = null!;
        await Assert.That(() => nullBuilder.AddFlociForAws()).ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    [Arguments("")]
    [Arguments("   ")]
    public async Task AddFlociForAws_Throws_On_Invalid_Name(string invalidName)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        await Assert.That(() => builder.AddFlociForAws(invalidName)).ThrowsExactly<ArgumentException>();
    }

    private static void AllocateHostEndpoint(IResourceWithEndpoints resource, int port)
    {
        var endpoint = resource.Annotations.OfType<EndpointAnnotation>().Single(annotation => annotation.Name == "http");
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", port, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
            new AllocatedEndpoint(endpoint, resource.Name, 4566, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.DefaultAspireContainerNetwork));
    }

    private static async Task<IDictionary<string, object>> EvaluateContainerEnvironment(IResourceBuilder<FlociAwsResource> builder)
    {
        var context = new EnvironmentCallbackContext(builder.ApplicationBuilder.ExecutionContext, builder.Resource);
        foreach (var annotation in builder.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return context.EnvironmentVariables;
    }

    private sealed class TokenReadTrapSource(TokenReadTrapProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }

    private sealed class TokenReadTrapProvider : IConfigurationProvider
    {
        internal int Reads { get; private set; }

        public bool TryGet(string key, out string? value)
        {
            if (string.Equals(key, "LOCALSTACK_AUTH_TOKEN", StringComparison.OrdinalIgnoreCase))
            {
                Reads++;
                value = "synthetic-localstack-token";
                return true;
            }

            value = null;
            return false;
        }

        public void Set(string key, string? value) => throw new NotSupportedException();

        public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);

        public void Load()
        {
        }

        public IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath) => earlierKeys;
    }
}
