using Aspire.Hosting.Eventing;
using Microsoft.Extensions.Configuration;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public class LocalStackActivationTests
{
    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments(" \t")]
    public async Task Missing_Token_On_The_Current_Image_Throws_At_BeforeStart_With_The_Ways_Out(string? token)
    {
        var builder = CreateRunBuilder(token);
        builder.AddLocalStack("enabled");
        await using var app = builder.Build();

        var error = await Assert.That(() => PublishBeforeStart(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("LocalStack resource 'enabled' needs an activation token for image")
            .And.Contains("LOCALSTACK_AUTH_TOKEN").And.Contains("WithAuthToken(").And.Contains("WithLegacyRuntime()");
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    [Test]
    [Arguments(null)]
    [Arguments("synthetic-mixed-token")]
    public async Task Mixed_Composition_Cleans_Disabled_Waits_Before_Enabled_Activation_Validation(string? token)
    {
        var builder = CreateRunBuilder(token);
        var disabled = builder.AddLocalStack("disabled", options => options.WithEnabled(false));
        var enabled = builder.AddLocalStack("enabled");
        var worker = builder.AddContainer("worker", "unused-test-image").WaitFor(disabled).WaitFor(enabled);
        await using var app = builder.Build();

        if (token is null)
        {
            var error = await Assert.That(() => PublishBeforeStart(app)).ThrowsExactly<DistributedApplicationException>();
            await Assert.That(error!.Message).Contains("'enabled'").And.Contains("LOCALSTACK_AUTH_TOKEN")
                .And.DoesNotContain("'disabled'");
            await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
        }
        else
        {
            await PublishBeforeStart(app);
            var parameter = builder.Resources.OfType<ParameterResource>().Single();
            await Assert.That(parameter.Name).IsEqualTo("enabled-auth-token");
            var environment = await EvaluateEnvironment(builder, enabled.Resource);
            await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], parameter)).IsTrue();
            await Assert.That(disabled.Resource.Annotations).IsEmpty();
        }

        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name))
            .IsEquivalentTo(["enabled"], CollectionOrdering.Matching);
        await Assert.That(worker.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Select(relationship => relationship.Resource.Name)).Contains("disabled");
    }

    [Test]
    public async Task Configured_Token_Becomes_A_Secret_Config_Parameter_At_BeforeStart()
    {
        var builder = CreateRunBuilder();
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var localStack = builder.AddLocalStack().WithLegacyRuntime();
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
        await using var app = builder.Build();
        await Assert.That(trap.Reads).IsEqualTo(0);

        await PublishBeforeStart(app);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo("localstack-auth-token");
        await Assert.That(parameter.Secret).IsTrue();
        await Assert.That(parameter.Default is null).IsTrue();
        var isBoundToExpectedParameter = environment.TryGetValue("LOCALSTACK_AUTH_TOKEN", out var binding)
            && ReferenceEquals(binding, parameter);
        await Assert.That(isBoundToExpectedParameter).IsTrue();
        // Selecting the source checks presence once; binding and environment evaluation do not resolve the value.
        await Assert.That(trap.Reads).IsEqualTo(1);
        // Core's initial snapshot records the configuration key, not the value or a published default.
        var initial = parameter.Annotations.OfType<ResourceSnapshotAnnotation>().Single().InitialSnapshot;
        await Assert.That(initial.Properties.Single(property => property.Name == "resource.source").Value as string)
            .IsEqualTo("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(await parameter.GetValueAsync(CancellationToken.None)).IsEqualTo(TokenReadTrapProvider.Value);
        await Assert.That(trap.Reads).IsEqualTo(2);
    }

    [Test]
    public async Task Activation_Parameter_Name_Is_Bounded_For_A_64_Character_Emulator_Name()
    {
        var builder = CreateRunBuilder("synthetic-name-probe");
        var prefix = "a" + new string('b', 51);
        builder.AddLocalStack(prefix + "-abcdefghijk");
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo(prefix + "-auth-token");
        await Assert.That(parameter.Name.Length).IsLessThanOrEqualTo(64);
        await Assert.That(parameter.Secret).IsTrue();
    }

    [Test]
    [Arguments(64, "-auth-token")]
    [Arguments(63, "-auth-token")]
    [Arguments(64, "-AUTH-TOKEN")]
    public async Task Activation_Parameter_Name_Differs_From_An_Emulator_Name_That_Already_Ends_With_The_Suffix(
        int emulatorNameLength, string ending)
    {
        var builder = CreateRunBuilder("synthetic-name-probe");
        var prefix = "a" + new string('b', emulatorNameLength - ending.Length - 1);
        builder.AddLocalStack(prefix + ending);
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        // The bounded name would equal the emulator's own name, so the prefix gives up one more character.
        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo(prefix[..^1] + "-auth-token");
    }

    [Test]
    public async Task Activation_Parameter_Name_Drops_A_Hyphen_That_Shortening_The_Prefix_Exposes()
    {
        var builder = CreateRunBuilder("synthetic-name-probe");
        var prefix = "a" + new string('b', 50);
        builder.AddLocalStack(prefix + "-c-auth-token");
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        // Giving up the "c" leaves a hyphen before the suffix, and Aspire rejects consecutive hyphens.
        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo(prefix + "-auth-token");
    }

    [Test]
    public async Task Configured_Activation_Rejects_The_Parameter_Name_Collision()
    {
        var builder = CreateRunBuilder("synthetic-collision-probe");
        builder.AddParameter("LOCALSTACK-AUTH-TOKEN", () => "synthetic-control", secret: true);
        builder.AddLocalStack();
        await using var app = builder.Build();

        var error = await Assert.That(() => PublishBeforeStart(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("'localstack-auth-token'").And.Contains("WithAuthToken(parameter)");
        await Assert.That(builder.Resources.OfType<ParameterResource>().Single().Name).IsEqualTo("LOCALSTACK-AUTH-TOKEN");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Selected_Parameter_Uses_The_Reserved_Activation_Binding(bool callerOwned)
    {
        var builder = CreateRunBuilder("synthetic-configured");
        var localStack = builder.AddLocalStack();
        if (callerOwned)
        {
            localStack.WithAuthToken(builder.AddParameter("caller-token", () => "synthetic-caller", secret: true));
        }
        localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", " ");
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo(callerOwned ? "caller-token" : "localstack-auth-token");
        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], parameter)).IsTrue();
    }

    [Test]
    public async Task Configured_Activation_Stays_Separate_From_The_Aws_Identity_And_Workload()
    {
        var builder = CreateRunBuilder("synthetic-token");
        var localStack = builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("synthetic-id", "synthetic-key", "synthetic-session"));
        var worker = builder.AddResource(new ExecutableResource("worker", "not-run", ".")).WithReference(localStack);
        var endpoint = localStack.Resource.Annotations.OfType<EndpointAnnotation>().Single();
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", 12345, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await LocalStackConnectionStringAvailableCallback.CreateCallback(builder)(localStack.Resource, null!, CancellationToken.None);
        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(worker.Resource,
            builder.ExecutionContext, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(variables).ContainsKey("ConnectionStrings__localstack");
        await Assert.That(variables.Keys.Count(key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEqualTo(9);
        await Assert.That(variables["LocalStack__Session__RegionName"]).IsEqualTo("eu-central-1");
        await Assert.That(variables["LocalStack__Config__LocalStackHost"]).IsEqualTo("localhost");
        await Assert.That(variables["LocalStack__Config__EdgePort"]).IsEqualTo("12345");
        await Assert.That(variables["LocalStack__Config__UseSsl"]).IsEqualTo("False");
        await Assert.That(variables["LocalStack__Config__UseLegacyPorts"]).IsEqualTo("False");
        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(Equals(variables["LocalStack__Session__AwsAccessKeyId"], "synthetic-id")).IsTrue();
        await Assert.That(Equals(variables["LocalStack__Session__AwsAccessKey"], "synthetic-key")).IsTrue();
        await Assert.That(Equals(variables["LocalStack__Session__AwsSessionToken"], "synthetic-session")).IsTrue();
        await Assert.That(localStack.Resource.Identity.AccessKeyId == "synthetic-id").IsTrue();
        await Assert.That(localStack.Resource.Identity.SecretAccessKey == "synthetic-key").IsTrue();
        await Assert.That(localStack.Resource.Identity.SessionToken == "synthetic-session").IsTrue();
        await Assert.That(localStack.Resource.ConnectionStringExpression.ValueExpression).DoesNotContain("synthetic-token");
    }

    [Test]
    public async Task Caller_Parameter_Is_Bound_Without_Resolution()
    {
        var builder = CreateRunBuilder();
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var reads = 0;
        var parameter = builder.AddParameter("caller-activation", () =>
        {
            reads++;
            throw new InvalidOperationException("The parameter provider was called.");
        }, secret: true);
        var localStack = builder.AddLocalStack().WithAuthToken(parameter);
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await PublishBeforeStart(app);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);
        var dependencies = await localStack.Resource.GetResourceDependenciesAsync(builder.ExecutionContext);

        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], parameter.Resource)).IsTrue();
        await Assert.That(dependencies).Contains(parameter.Resource);
        await Assert.That(builder.Resources.OfType<ParameterResource>().Single()).IsSameReferenceAs(parameter.Resource);
        await Assert.That(reads).IsEqualTo(0);
        await Assert.That(trap.Reads).IsEqualTo(0);

        await Assert.That(async () => { await parameter.Resource.GetValueAsync(CancellationToken.None); })
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(reads).IsEqualTo(1);
        await Assert.That(trap.Reads).IsEqualTo(0);
    }

    [Test]
    public async Task Non_Secret_Parameter_Is_Rejected()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack();
        var parameter = builder.AddParameter("public-activation", () => "synthetic-control");

        var error = await Assert.That(() => localStack.WithAuthToken(parameter)).ThrowsExactly<ArgumentException>();

        await Assert.That(error!.ParamName).IsEqualTo("authToken");
        await Assert.That(await EvaluateEnvironment(builder, localStack.Resource)).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    [Arguments(true, null)]
    [Arguments(false, null)]
    [Arguments(true, "synthetic-configured")]
    [Arguments(false, "synthetic-configured")]
    public async Task Legacy_And_Custom_Images_Start_Without_A_Token_And_Keep_A_Provided_One(bool legacy, string? token)
    {
        var builder = CreateRunBuilder(token);
        var localStack = builder.AddLocalStack();
        if (legacy)
        {
            localStack.WithLegacyRuntime();
        }
        else
        {
            localStack.WithImageRegistry("mirror.example");
        }
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await PublishBeforeStart(app);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);
        var image = localStack.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();

        await Assert.That(image.Tag).IsEqualTo(legacy ? LocalStackContainerImageTags.LegacyTag : LocalStackContainerImageTags.Tag);
        if (token is null)
        {
            await Assert.That(environment).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
            await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
        }
        else
        {
            var parameter = builder.Resources.OfType<ParameterResource>().Single();
            await Assert.That(parameter.Secret).IsTrue();
            await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], parameter)).IsTrue();
        }
    }

    [Test]
    public async Task Effective_Current_Image_Requires_Activation_Even_After_Legacy_Preset()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithLegacyRuntime().WithImageTag(LocalStackContainerImageTags.Tag);
        await using var app = builder.Build();

        var error = await Assert.That(() => PublishBeforeStart(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(localStack.Resource.Name).And.Contains("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    public async Task Publish_Mode_Creates_No_Activation_Parameter()
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--AppHost:Operation=publish"]);
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var input = builder.AddParameter("caller-input", () => throw new InvalidOperationException("Unexpected resolution."), secret: true);
        var localStack = builder.AddLocalStack().WithAuthToken(input).WithEnvironment("KEEP", "synthetic-keep");
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(builder.Resources.OfType<ParameterResource>().Single()).IsSameReferenceAs(input.Resource);
        await Assert.That(trap.Reads).IsEqualTo(0);
        await Assert.That(environment).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(environment["KEEP"]).IsEqualTo("synthetic-keep");
    }

    [Test]
    public async Task Disabled_Does_Not_Read_Token_Or_Create_Parameter()
    {
        var builder = CreateRunBuilder();
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var localStack = builder.AddLocalStack(configure: options => options.WithEnabled(false));
        var returned = localStack.WithAuthToken(null!);
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        await Assert.That(returned).IsSameReferenceAs(localStack);
        await Assert.That(localStack.Resource.IsEnabled).IsFalse();
        await Assert.That(localStack.Resource.Annotations).IsEmpty();
        await Assert.That(trap.Reads).IsEqualTo(0);
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    private static IDistributedApplicationBuilder CreateRunBuilder(string? token = null)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["DcpPublisher:CliPath"] = "model-only-dcp";
        builder.Configuration["DcpPublisher:DashboardPath"] = "model-only-dashboard";
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["LOCALSTACK_AUTH_TOKEN"] = token,
        });
        return builder;
    }

    private static Task PublishBeforeStart(DistributedApplication app) =>
        app.Services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(
            new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()));

    private static async Task<Dictionary<string, object>> EvaluateEnvironment(
        IDistributedApplicationBuilder builder, LocalStackResource resource)
    {
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, resource);
        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return context.EnvironmentVariables;
    }

    private sealed class TokenReadTrapSource(TokenReadTrapProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }

    private sealed class TokenReadTrapProvider : ConfigurationProvider
    {
        internal const string Value = "synthetic-trap-token";

        internal int Reads { get; private set; }

        public override bool TryGet(string key, out string? value)
        {
            if (string.Equals(key, "LOCALSTACK_AUTH_TOKEN", StringComparison.Ordinal))
            {
                Reads++;
                value = Value;
                return true;
            }

            return base.TryGet(key, out value);
        }
    }
}
