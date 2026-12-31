using Microsoft.Extensions.Logging;
using static Aspire.Hosting.LocalStack.Unit.Tests.Aws.AwsIdentitySentinelTests;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>What counts as an address of real AWS, in the settings of a workload and in the shell of the AppHost.</summary>
public sealed class AwsRealEndpointTests
{
    [Test]
    [Arguments("AWS_ENDPOINT_URL", RealEndpoint, false)]
    [Arguments("AWS_ENDPOINT_URL_SQS", "https://sqs.cn-north-1.amazonaws.com.cn", false)]
    [Arguments("AWS_ENDPOINT_URL_S3", "https://s3.dualstack.us-east-1.api.aws", true)]
    [Arguments("AWS_ENDPOINT_URL_S3", "https://AMAZONAWS.COM", true)]
    [Arguments("AWS_ENDPOINT_URL_S3", "https://s3.amazonaws.com./", true)]
    [Arguments(S3EndpointKey, "s3.amazonaws.com", false)]
    [Arguments(S3EndpointKey, "s3.amazonaws.com:443", false)]
    [Arguments(S3EndpointKey, "https://bücher.amazonaws.com", false)]
    [Arguments(S3EndpointKey, "https://xn--bcher-kva.amazonaws.com", false)]
    public async Task Real_Aws_Endpoint_On_Any_Workload_Fails(string key, string endpoint, bool useProject)
    {
        var builder = CreateEnabledBuilder();
        IResourceWithEnvironment resource = useProject
            ? builder.AddResource(new ProjectResource(WorkloadName)).WithAwsConnectionStyle(AwsConnectionStyle.Contained)
                .WithEnvironment(key, endpoint).Resource
            : builder.AddContainer(WorkloadName, TestImage).WithEnvironment(key, endpoint).Resource;
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => EvaluateCallbacksAsync(builder, resource));

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(key);
        await Assert.That(error.Message.Contains(endpoint, StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    [Arguments("AWS_ENDPOINT_URL", "https://amazonaws.com.example.test")]
    [Arguments("AWS_ENDPOINT_URL", "https://notamazonaws.com")]
    [Arguments("AWS_ENDPOINT_URL_OTHER", "https://notapi.aws")]
    [Arguments("AWS_ENDPOINT_URL_OTHER", "https://example.test/amazonaws.com")]
    [Arguments("AWS_ENDPOINT_URL_OTHER", "not-a-url")]
    [Arguments(S3EndpointKey, "s3.amazonaws.com.example.test:443")]
    [Arguments(S3EndpointKey, "notamazonaws.com:443")]
    [Arguments(S3EndpointKey, "s3.amazonaws.com:")]
    [Arguments(S3EndpointKey, "s3.amazonaws.com/path")]
    [Arguments(S3EndpointKey, "see s3.amazonaws.com")]
    [Arguments(S3EndpointKey, "[2001:db8::1]:443")]
    [Arguments(S3EndpointKey, "https://\u200D.amazonaws.com")]
    [Arguments(S3EndpointKey, "\u200D.amazonaws.com:443")]
    [Arguments("AWS_ENDPOINT_URL_", RealEndpoint)]
    [Arguments("AWS_ENDPOINT_URLISH", RealEndpoint)]
    public async Task Look_Alike_Host_Does_Not_Fail(string key, string endpoint)
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(key, endpoint);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await GetLastCallbackAsync(container.Resource, expectedCount: 2);
        await EvaluateCallbacksAsync(builder, container.Resource);
    }

    [Test]
    [Arguments(RealEndpoint, true)]
    [Arguments(LocalEndpoint, false)]
    public async Task Uri_Environment_Values_Are_Inspected_Before_Aspire_Renders_Them(string endpoint, bool rejects)
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage)
            .WithEnvironment(context => context.EnvironmentVariables[S3EndpointKey] = new Uri(endpoint));
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        if (rejects)
        {
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(app, container.Resource));
            await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.DoesNotContain("synthetic-marker");
        }
        else
        {
            var configuration = await BuildExecutionConfigurationAsync(app, container.Resource);
            await Assert.That(configuration.EnvironmentVariables.ToDictionary(StringComparer.Ordinal)[S3EndpointKey] == new Uri(endpoint).ToString()).IsTrue();
        }
    }

    [Test]
    [Arguments("s3.amazonaws.com", true)]
    [Arguments("s3.amazonaws.com:443", true)]
    [Arguments("s3.amazonaws.com/path", false)]
    public async Task Uri_Without_A_Dns_Host_Is_Checked_As_Aspire_Renders_It(string endpoint, bool rejects)
    {
        var builder = CreateEnabledBuilder();
        var uri = new Uri(endpoint, UriKind.RelativeOrAbsolute);
        var container = builder.AddContainer(WorkloadName, TestImage)
            .WithEnvironment(context => context.EnvironmentVariables[S3EndpointKey] = uri);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        if (rejects)
        {
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(app, container.Resource));
            await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.DoesNotContain(endpoint);
        }
        else
        {
            var configuration = await BuildExecutionConfigurationAsync(app, container.Resource);
            await Assert.That(configuration.EnvironmentVariables.ToDictionary(StringComparer.Ordinal)[S3EndpointKey] == endpoint).IsTrue();
        }
    }

    [Test]
    [Arguments(true, S3EndpointKey)]
    [Arguments(false, AwsSdkSettings.EndpointUrl)]
    public async Task Host_Process_Rejects_An_Inherited_Real_Aws_Endpoint(bool useProject, string key)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        IResourceWithEnvironment resource = useProject
            ? builder.AddResource(new ProjectResource(WorkloadName)).WithEnvironment(AwsSdkSettings.EndpointUrl, LocalEndpoint).Resource
            : builder.AddExecutable(WorkloadName, "unused-command", ".").Resource;
        var sentinel = new AwsIdentitySentinel(() => [new("AWS_ENDPOINT_URL_SNS", PointsToRealAws: false), new(key, PointsToRealAws: true)]);
        sentinel.Attach(resource);
        await using var app = builder.Build();
        await sentinel.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(app, resource));

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(key).And.Contains("AppHost environment")
            .And.Contains("unset").And.Contains("model").And.DoesNotContain("synthetic-marker");
    }

    [Test]
    public async Task Host_Processes_Share_One_AppHost_Endpoint_Snapshot()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var isRealAwsHost = false;
        var reads = 0;
        ImmutableArray<AwsWorkloadInspection.AppHostEndpoint> ReadEndpoints()
        {
            reads++;
            return [new(S3EndpointKey, isRealAwsHost)];
        }

        builder.Services.AddSingleton(new AwsIdentitySentinel(ReadEndpoints));
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var project = builder.AddResource(new ProjectResource("project")).WithAwsConnectionStyle(AwsConnectionStyle.Contained).Resource;
        var executable = builder.AddExecutable(WorkloadName, "unused-command", ".").WithAwsConnectionStyle(AwsConnectionStyle.Contained).Resource;
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        isRealAwsHost = true;
        await ReconcileAsync(app);
        isRealAwsHost = false;

        foreach (var resource in new IResource[] { project, executable })
        {
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(app, resource));
            await Assert.That(error!.Message).Contains(resource.Name).And.Contains(S3EndpointKey).And.Contains("AppHost environment");
        }

        await Assert.That(reads).IsEqualTo(1);
    }

    [Test]
    public async Task Early_Executable_Environment_Gather_Rejects_An_Inherited_Real_Aws_Endpoint()
    {
        var builder = CreateEnabledBuilder();
        builder.Services.AddSingleton(new AwsIdentitySentinel(() => [new(S3EndpointKey, PointsToRealAws: true)]));
        var executable = builder.AddExecutable(WorkloadName, "unused-command", ".")
            .WithAwsConnectionStyle(AwsConnectionStyle.Contained).Resource;
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (start, _) => BuildExecutionConfigurationAsync(start.Services, executable));
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.Contains("AppHost environment");
    }

    [Test]
    public async Task Early_Empty_Snapshot_Is_Reused_At_Host_Start_And_By_Another_Executable()
    {
        var builder = CreateEnabledBuilder();
        var reads = 0;
        builder.Services.AddSingleton(new AwsIdentitySentinel(() => ++reads == 1
            ? []
            : [new(S3EndpointKey, PointsToRealAws: true)]));
        var early = builder.AddExecutable("early", "unused-command", ".")
            .WithAwsConnectionStyle(AwsConnectionStyle.Contained).Resource;
        var later = builder.AddExecutable("later", "unused-command", ".")
            .WithAwsConnectionStyle(AwsConnectionStyle.Contained).Resource;
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (start, _) => BuildExecutionConfigurationAsync(start.Services, early));
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await Assert.That(reads).IsEqualTo(1);
        await ReconcileAsync(app);
        await BuildExecutionConfigurationAsync(app, later);

        await Assert.That(reads).IsEqualTo(1);
    }

    [Test]
    [Arguments(LocalEndpoint)]
    [Arguments("")]
    public async Task Explicit_Model_Endpoint_Overrides_An_Inherited_Real_Aws_Endpoint(string endpoint)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var executable = builder.AddExecutable(WorkloadName, "unused-command", ".").WithEnvironment(S3EndpointKey, endpoint);
        var sentinel = new AwsIdentitySentinel(() => [new(S3EndpointKey, PointsToRealAws: true)]);
        sentinel.Attach(executable.Resource);
        await using var app = builder.Build();
        await sentinel.StartAsync(CancellationToken.None);

        var configuration = await BuildExecutionConfigurationAsync(app, executable.Resource);

        await Assert.That(configuration.EnvironmentVariables.ToDictionary(StringComparer.Ordinal)[S3EndpointKey] == endpoint).IsTrue();
    }

    [Test]
    public async Task Empty_Literal_Expression_Does_Not_Override_An_Inherited_Real_Aws_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var executable = builder.AddExecutable(WorkloadName, "unused-command", ".")
            .WithEnvironment(S3EndpointKey, ReferenceExpression.Empty);
        var control = builder.AddExecutable("control", "unused-command", ".")
            .WithEnvironment(S3EndpointKey, ReferenceExpression.Empty);
        var sentinel = new AwsIdentitySentinel(() => [new(S3EndpointKey, PointsToRealAws: true)]);
        sentinel.Attach(executable.Resource);
        await using var app = builder.Build();
        await sentinel.StartAsync(CancellationToken.None);
        var withoutSentinel = await BuildExecutionConfigurationAsync(app, control.Resource);
        await Assert.That(withoutSentinel.EnvironmentVariables.Select(variable => variable.Key)).DoesNotContain(S3EndpointKey);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(app, executable.Resource));

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.Contains("AppHost environment");
    }

    [Test]
    public async Task Container_Does_Not_Read_AppHost_Endpoints()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage);
        var sentinel = new AwsIdentitySentinel(
            () => throw new InvalidOperationException("A container must not read the AppHost environment."));
        sentinel.Attach(container.Resource);
        await using var app = builder.Build();
        await sentinel.StartAsync(CancellationToken.None);

        var configuration = await BuildExecutionConfigurationAsync(app, container.Resource);

        await Assert.That(configuration.EnvironmentVariables.Select(variable => variable.Key)).DoesNotContain(S3EndpointKey);
    }

    [Test]
    public async Task Later_Execution_Configuration_Gatherer_Can_Write_An_Endpoint()
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var configuration = await ExecutionConfigurationBuilder.Create(container.Resource)
            .WithEnvironmentVariablesConfig()
            .AddExecutionConfigurationGatherer(new EndpointGatherer())
            .BuildAsync(builder.ExecutionContext);

        await Assert.That(configuration.EnvironmentVariables.ToDictionary(StringComparer.Ordinal)[S3EndpointKey] == RealEndpoint).IsTrue();
    }

    [Test]
    public async Task Literal_Reference_Expression_With_A_Real_Aws_Endpoint_Fails()
    {
        var builder = CreateEnabledBuilder();
        var endpoint = new ReferenceExpressionBuilder();
        endpoint.AppendLiteral(RealEndpoint);
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(AwsSdkSettings.EndpointUrl, endpoint.Build());
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => EvaluateCallbacksAsync(builder, container.Resource));

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(AwsSdkSettings.EndpointUrl).And.DoesNotContain("synthetic-marker");
    }

    [Test]
    public async Task Parameter_Valued_Real_Endpoint_Is_Not_Inspected()
    {
        var builder = CreateEnabledBuilder();
        var reads = 0;
        var endpoint = builder.AddParameter("endpoint", () =>
        {
            reads++;
            return RealEndpoint;
        }, secret: true);
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(AwsSdkSettings.EndpointUrl, endpoint);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var readsBeforeCallbacks = reads;

        await GetLastCallbackAsync(container.Resource, expectedCount: 2);
        var context = await EvaluateCallbacksAsync(builder, container.Resource);

        await Assert.That(reads).IsEqualTo(readsBeforeCallbacks);
        await Assert.That(ReferenceEquals(context.EnvironmentVariables[AwsSdkSettings.EndpointUrl], endpoint.Resource)).IsTrue();
    }

    private sealed class EndpointGatherer : IExecutionConfigurationGatherer
    {
        public ValueTask GatherAsync(IExecutionConfigurationGathererContext context, IResource resource, ILogger resourceLogger,
            DistributedApplicationExecutionContext executionContext, CancellationToken cancellationToken = default)
        {
            context.EnvironmentVariables[S3EndpointKey] = RealEndpoint;
            return ValueTask.CompletedTask;
        }
    }
}
