using System.Runtime.InteropServices;
using Aspire.Hosting.AWS.Lambda;
using Aspire.Hosting.Lifecycle;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Aws.AutoWire;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class AwsIdentitySentinelTests
{
    private const string WorkloadName = "worker";
    private const string TestImage = "unused-test-image";
    private const string RealEndpoint = "https://s3.eu-central-1.amazonaws.com/synthetic-marker";
    private const string LocalEndpoint = "http://localhost:4566";
    private const string S3EndpointKey = "AWS_ENDPOINT_URL_S3";
    private const string SyntheticCredential = "AKIASYNTHETIC0000000";

    [Test]
    [Arguments("AWS_ACCESS_KEY_ID", false)]
    [Arguments("AWS_SECRET_ACCESS_KEY", false)]
    [Arguments("AWS_SESSION_TOKEN", false)]
    [Arguments("AWS_PROFILE", false)]
    [Arguments("AWS__Profile", false)]
    [Arguments("AWS__PROFILE", false)]
    [Arguments("AWS__AWSProfileName", false)]
    [Arguments("aws__awsprofilename", false)]
    [Arguments("AWS:Profile", false)]
    [Arguments("AWS_ACCESS_KEY_ID", true)]
    public async Task Container_That_Is_Not_Auto_Wired_With_Credential_Keys_Fails_Its_Start(string key, bool empty)
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(key, empty ? string.Empty : SyntheticCredential);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => EvaluateCallbacksAsync(builder, container.Resource));

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(key).And.DoesNotContain(SyntheticCredential);
    }

    [Test]
    public async Task Native_Credential_Keys_Follow_The_Host_Environment_Casing()
    {
        const string key = "aws_access_key_id";
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(key, SyntheticCredential);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        if (OperatingSystem.IsWindows())
        {
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => EvaluateCallbacksAsync(builder, container.Resource));
            await Assert.That(error!.Message).Contains(key);
        }
        else
        {
            await EvaluateCallbacksAsync(builder, container.Resource);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Container_That_Is_Not_Auto_Wired_With_An_Aws_Bind_Mount_Fails_Before_Start(bool matchSource)
    {
        var builder = CreateEnabledBuilder();
        var source = Path.GetFullPath(matchSource ? Path.Combine("home", ".aws", "config") : "data");
        var target = matchSource ? "/container/data" : "/root/.aws";
        builder.AddContainer(WorkloadName, TestImage)
            .WithAnnotation(new ContainerMountAnnotation(source, target, ContainerMountType.BindMount, isReadOnly: true));
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(".aws").And.DoesNotContain(source);
    }

    [Test]
    [Arguments(".aws", "/container/data")]
    [Arguments(null, "/root/.aws")]
    public async Task Container_That_Is_Not_Auto_Wired_With_An_Aws_Volume_Fails_Before_Start(string? source, string target)
    {
        var builder = CreateEnabledBuilder();
        builder.AddContainer(WorkloadName, TestImage)
            .WithAnnotation(new ContainerMountAnnotation(source, target, ContainerMountType.Volume, isReadOnly: false));
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(".aws");
    }

    [Test]
    public async Task Mount_Without_An_Aws_Path_Segment_Does_Not_Fail()
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage)
            .WithAnnotation(new ContainerMountAnnotation(Path.GetFullPath("cache.aws"), "/data/.awsome", ContainerMountType.BindMount, isReadOnly: true));
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await GetLastCallbackAsync(container.Resource, expectedCount: 1);
    }

    [Test]
    [Arguments("WINDOWS", "/home/.AWS/config", ContainerMountType.BindMount, "/data", true)]
    [Arguments("OSX", "/home/.AWS/config", ContainerMountType.BindMount, "/data", true)]
    [Arguments("LINUX", "/home/.AWS/config", ContainerMountType.BindMount, "/data", false)]
    [Arguments("WINDOWS", ".AWS", ContainerMountType.Volume, "/root/.AWS", false)]
    [Arguments("OSX", ".AWS", ContainerMountType.Volume, "/root/.AWS", false)]
    public async Task Mount_Casing_Depends_On_Host_Platform_Only_For_Bind_Sources(
        string platform, string source, ContainerMountType type, string target, bool rejects)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddContainer(WorkloadName, TestImage)
            .WithAnnotation(new ContainerMountAnnotation(source, target, type, isReadOnly: true));
        await using var app = builder.Build();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();

        if (rejects)
        {
            var error = await Assert.That(() => AwsIdentitySentinel.ValidateMounts(model, OSPlatform.Create(platform)))
                .ThrowsExactly<DistributedApplicationException>();
            await Assert.That(error!.Message).Contains(WorkloadName).And.DoesNotContain(source);
        }
        else
        {
            await Assert.That(() => AwsIdentitySentinel.ValidateMounts(model, OSPlatform.Create(platform))).ThrowsNothing();
        }
    }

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
        var sentinel = new AwsIdentitySentinel(() => [new(key, PointsToRealAws: true)]);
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
        ImmutableArray<AwsIdentitySentinel.AppHostEndpoint> ReadEndpoints()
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
        var sentinel = app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>().Single();
        await sentinel.StartAsync(CancellationToken.None);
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
        var sentinel = app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>().Single();
        await sentinel.StartAsync(CancellationToken.None);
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

    [Test]
    public async Task Sentinel_Never_Changes_The_Environment()
    {
        var builder = CreateEnabledBuilder();
        var resource = builder.AddContainer(WorkloadName, TestImage).Resource;
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var sentinel = await GetLastCallbackAsync(resource, expectedCount: 1);
        var variables = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["AWS_ENDPOINT_URL"] = "https://service.example.test",
            ["AWS_ENDPOINT_URL_S3"] = "https://storage.example.test",
            ["AWS_REGION"] = "eu-central-1",
            ["LOCAL_SETTING"] = "synthetic-marker",
        };
        var before = variables.ToArray();

        var callbackTask = sentinel.Callback(new EnvironmentCallbackContext(builder.ExecutionContext, resource, variables));
        await Assert.That(callbackTask.IsCompletedSuccessfully).IsTrue();
        await callbackTask;

        await Assert.That(variables.SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task Sentinel_Is_Last_After_The_Sweep_And_Attached_Once()
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage)
            .WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk)
            .WithEnvironment(S3EndpointKey, LocalEndpoint);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var last = await GetLastCallbackAsync(container.Resource, expectedCount: 3);
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(ReferenceEquals(last, await GetLastCallbackAsync(container.Resource, expectedCount: 3))).IsTrue();
        var context = await EvaluateCallbacksAsync(builder, container.Resource);
        await Assert.That(context.EnvironmentVariables[AwsSdkSettings.EndpointUrl] is ReferenceExpression).IsTrue();
        await Assert.That(context.EnvironmentVariables.ContainsKey(AwsSdkSettings.AccessKeyId)).IsTrue();
        await Assert.That(context.EnvironmentVariables[S3EndpointKey]).IsEqualTo(LocalEndpoint);
    }

    [Test]
    public async Task Project_Added_By_Later_Di_Subscriber_Gets_The_Client_Style_And_One_Final_Sentinel()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsIdentitySentinel(() => []));
        var localStack = builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("local-id", "local-key")).WithLegacyRuntime();
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            builder.AddResource(new ProjectResource(WorkloadName));
            return Task.CompletedTask;
        });
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var project = app.GetResource<ProjectResource>(WorkloadName);
        await Assert.That(project.Annotations.OfType<EnvironmentCallbackAnnotation>()).IsEmpty();

        await ReconcileAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);

        var callbacks = project.Annotations.OfType<EnvironmentCallbackAnnotation>().ToArray();
        await Assert.That(callbacks.Length).IsEqualTo(2).Because("the late project needs one wiring callback and one sentinel");
        var variables = await AutoWireTestHost.EvaluateAsync(builder, project, KnownNetworkIdentifiers.LocalhostNetwork);
        await Assert.That(variables).ContainsKey(AwsSdkSettings.AccessKeyId);
        await Assert.That(variables[AwsSdkSettings.AccessKeyId]).IsEqualTo("local-id");
        await Assert.That(variables).ContainsKey(AwsSdkSettings.SecretAccessKey);
        await Assert.That(variables[AwsSdkSettings.SecretAccessKey]).IsEqualTo("local-key");
        await Assert.That(variables).ContainsKey(AwsSdkSettings.Region);
        await Assert.That(variables[AwsSdkSettings.Region]).IsEqualTo("eu-central-1");
        await Assert.That(variables).ContainsKey(AwsSdkSettings.SessionToken);
        await Assert.That(variables[AwsSdkSettings.SessionToken]).IsEqualTo(string.Empty);
        await Assert.That(variables).ContainsKey(AwsSdkSettings.EndpointUrl);
        await Assert.That(variables[AwsSdkSettings.EndpointUrl]).IsEqualTo($"http://{AutoWireTestHost.HostName}:{AutoWireTestHost.HostPort}");
        await Assert.That(variables).ContainsKey("LocalStack__UseLocalStack");
        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("True");

        var context = new EnvironmentCallbackContext(builder.ExecutionContext, project,
            new Dictionary<string, object>(StringComparer.Ordinal) { [S3EndpointKey] = RealEndpoint });
        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => callbacks[^1].Callback(context));
        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.Contains("to a real AWS endpoint");
    }

    [Test]
    public async Task Terminal_Host_Added_By_WithTerminal_Gets_The_Host_Process_Style_In_The_Workload_Sweep()
    {
        var directory = Directory.CreateTempSubdirectory("ls-term-");
        try
        {
            var builder = AwsBridgeTests.CreateRunBuilder();
            // Aspire creates the terminal socket directory with owner-only access and rejects an existing
            // directory without it, which a temporary directory on Windows lacks.
            builder.Configuration["AppHost:TerminalHostDirectory"] = Path.Combine(directory.FullName, "terminal-hosts");
            builder.Configuration["AppHost:FilePath"] = TestDataBuilders.GetTestProjectPath();
            builder.Services.AddSingleton(new AwsIdentitySentinel(() => []));
            var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
            var shell = builder.AddExecutable("shell", "unused-command", ".").WithTerminal();
            const string terminalHostName = "shell-terminalhost-0";
            await using var app = builder.Build();
            await Assert.That(app.HasResource<ExecutableResource>(terminalHostName)).IsFalse();

            await AwsBridgeTests.PublishBeforeStartAsync(app);
            var terminal = app.GetResource<ExecutableResource>(terminalHostName);
            await Assert.That(terminal.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue();
            await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);

            foreach (var executable in new[] { terminal, shell.Resource })
            {
                var variables = await AutoWireTestHost.EvaluateAsync(builder, executable, KnownNetworkIdentifiers.LocalhostNetwork);
                await Assert.That(variables).ContainsKey(AwsSdkSettings.EndpointUrl).And.ContainsKey("LocalStack__UseLocalStack")
                    .Because(executable.Name);
                await Assert.That(variables[AwsSdkSettings.EndpointUrl])
                    .IsEqualTo($"http://{AutoWireTestHost.HostName}:{AutoWireTestHost.HostPort}").Because(executable.Name);
                await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("False").Because(executable.Name);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Container_Added_By_Later_BeforeStart_Subscriber_With_An_Emulator_Reference_Is_Auto_Wired_Before_Mount_Inspection()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            builder.AddContainer(WorkloadName, TestImage).WithReference(localStack)
                .WithAnnotation(new ContainerMountAnnotation(null, "/root/.aws", ContainerMountType.Volume, isReadOnly: false));
            return Task.CompletedTask;
        });
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await ReconcileAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, app.GetResource<ContainerResource>(WorkloadName),
            KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        await Assert.That(variables).ContainsKey(AwsSdkSettings.EndpointUrl);
        await Assert.That(variables[AwsSdkSettings.EndpointUrl]).IsEqualTo($"http://{AutoWireTestHost.ContainerAlias}:{AutoWireTestHost.ContainerPort}");
    }

    [Test]
    public async Task Local_Tool_Added_By_Later_BeforeStart_Subscriber_Gets_Identity_Without_An_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsIdentitySentinel(() => []));
        builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("local-id", "local-key")).WithLegacyRuntime();
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            builder.AddResource(new LambdaEmulatorResource(WorkloadName)).WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
            return Task.CompletedTask;
        });
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await ReconcileAsync(app);

        var configuration = await BuildExecutionConfigurationAsync(app, app.GetResource<LambdaEmulatorResource>(WorkloadName));
        var variables = configuration.EnvironmentVariables.ToDictionary(StringComparer.Ordinal);
        await Assert.That(variables).DoesNotContainKey(AwsSdkSettings.EndpointUrl);
        await Assert.That(variables).ContainsKey(AwsSdkSettings.AccessKeyId);
        await Assert.That(variables[AwsSdkSettings.AccessKeyId]).IsEqualTo("local-id");
        await Assert.That(variables).ContainsKey(AwsSdkSettings.SecretAccessKey);
        await Assert.That(variables[AwsSdkSettings.SecretAccessKey]).IsEqualTo("local-key");
        await Assert.That(variables).ContainsKey(AwsSdkSettings.Region);
        await Assert.That(variables[AwsSdkSettings.Region]).IsEqualTo("eu-central-1");
    }

    [Test]
    public async Task StartAsync_Does_Not_Auto_Wire_A_Swept_Container_That_Gains_A_Signal()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var container = builder.AddContainer(WorkloadName, TestImage);
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            container.WithReference(localStack);
            return Task.CompletedTask;
        });
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var callback = await GetLastCallbackAsync(container.Resource, expectedCount: 1);

        await ReconcileAsync(app);

        await Assert.That(container.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
        await Assert.That(await GetLastCallbackAsync(container.Resource, expectedCount: 1)).IsSameReferenceAs(callback);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Stack_Added_After_The_Sweep_Stops_Startup_Before_Aws_Can_Provision_It(bool awsDeclaredFirst)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        if (awsDeclaredFirst)
        {
            builder.AddAWSCloudFormationTemplate("declared", "unused-template.json");
        }

        builder.AddLocalStack("emulator").WithLegacyRuntime();
        if (!awsDeclaredFirst)
        {
            builder.AddAWSCloudFormationTemplate("declared", "unused-template.json");
        }

        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            builder.AddResource(TestResourceFactory.CreateStackResource("late-stack"));
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        // Aspire runs the subscribers in this order, and AWS starts to provision in its own.
        var subscribers = app.Services.GetServices<IDistributedApplicationEventingSubscriber>().ToList();
        await Assert.That(subscribers.FindIndex(subscriber => subscriber is AwsWorkloadAutoWireSubscriber))
            .IsLessThan(subscribers.FindIndex(subscriber => subscriber.GetType().Assembly == typeof(IAWSResource).Assembly));
        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains("'late-stack'").And.Contains("'emulator'").And.Contains("before the AppHost is built");
    }

    [Test]
    public async Task Sentinel_Starts_Before_The_Real_Aspire_Orchestrator()
    {
        var builder = CreateEnabledBuilder();
        await using var app = builder.Build();
        var hostedServices = app.Services.GetServices<IHostedService>().ToList();
        var sentinel = hostedServices.OfType<AwsIdentitySentinel>().Single();
        var orchestrator = hostedServices.Single(service => service.GetType().FullName == AwsUpstreamTypes.AspireOrchestratorHostService);

        await Assert.That(hostedServices.IndexOf(sentinel)).IsLessThan(hostedServices.IndexOf(orchestrator));
    }

    [Test]
    public async Task Executable_Added_In_A_Later_StartingAsync_Is_Wired_And_Inspected_Before_Dcp()
    {
        var builder = CreateEnabledBuilder();
        builder.Services.AddSingleton(new AwsIdentitySentinel(() => []));
        builder.Services.AddHostedService(_ => new StartupProbe(() =>
        {
            builder.AddExecutable(WorkloadName, "unused-command", ".")
                .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
                .WithEnvironment(S3EndpointKey, RealEndpoint);
            return Task.CompletedTask;
        }));
        var stopBeforeDcp = new InvalidOperationException("The late-workload probe completed.");
        BeforeOrchestratorStart(builder, async services =>
        {
            var model = services.GetRequiredService<DistributedApplicationModel>();
            var late = model.Resources.OfType<ExecutableResource>().Single(resource => resource.Name == WorkloadName);
            await Assert.That(late.Annotations.OfType<AwsAutoWiredAnnotation>()).HasSingleItem();
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(services, late));
            await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.Contains("to a real AWS endpoint");
            throw stopBeforeDcp;
        });
        await using var app = builder.Build();

        var startupError = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(startupError).IsSameReferenceAs(stopBeforeDcp);
    }

    [Test]
    public async Task Fallback_Endpoint_Capture_Sees_Changes_From_A_Later_StartingAsync()
    {
        var builder = CreateEnabledBuilder();
        var pointsToRealAws = false;
        var reads = 0;
        builder.Services.AddSingleton(new AwsIdentitySentinel(() =>
        {
            reads++;
            return [new(S3EndpointKey, pointsToRealAws)];
        }));
        var executable = builder.AddExecutable(WorkloadName, "unused-command", ".")
            .WithAwsConnectionStyle(AwsConnectionStyle.Contained).Resource;
        builder.Services.AddHostedService(_ => new StartupProbe(() =>
        {
            pointsToRealAws = true;
            return Task.CompletedTask;
        }));
        var stopBeforeDcp = new InvalidOperationException("The inherited-endpoint probe completed.");
        BeforeOrchestratorStart(builder, async services =>
        {
            await Assert.That(reads).IsEqualTo(1).Because("the fallback must capture before the first environment gather");
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(services, executable));
            await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.Contains("AppHost environment");
            throw stopBeforeDcp;
        });
        await using var app = builder.Build();

        var startupError = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(startupError).IsSameReferenceAs(stopBeforeDcp);
    }

    [Test]
    public async Task Late_Workload_Reconciliation_Precedes_The_First_Environment_Gather()
    {
        const string appSetting = "APP_SETTING";
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsIdentitySentinel(() => []));
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var evaluations = 0;
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            builder.AddExecutable(WorkloadName, "unused-command", ".")
                .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
                .WithEnvironment(context =>
                {
                    evaluations++;
                    context.EnvironmentVariables[appSetting] = "synthetic";
                });
            return Task.CompletedTask;
        });
        var stopBeforeDcp = new InvalidOperationException("The first environment gather completed.");
        BeforeOrchestratorStart(builder, async services =>
        {
            await Assert.That(evaluations).IsEqualTo(0).Because("reconciliation must not gather workload environments");
            var model = services.GetRequiredService<DistributedApplicationModel>();
            var late = model.Resources.OfType<ExecutableResource>().Single(resource => resource.Name == WorkloadName);
            var result = await BuildExecutionConfigurationAsync(services, late);
            await Assert.That(result.EnvironmentVariables.Select(variable => variable.Key)).Contains(appSetting).And.Contains(AwsSdkSettings.AccessKeyId);
            await Assert.That(evaluations).IsEqualTo(1);
            throw stopBeforeDcp;
        });
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(stopBeforeDcp);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Workload_Gathered_Before_Wiring_Loses_Its_Original_Setting(bool addedByBuilderSubscriber)
    {
        const string appSetting = "APP_SETTING";
        var builder = CreateEnabledBuilder();
        if (addedByBuilderSubscriber)
        {
            builder.Eventing.Subscribe<BeforeStartEvent>(AddAndGatherAsync);
        }
        else
        {
            AwsBridgeTests.AddBeforeStartSubscriber(builder, AddAndGatherAsync);
        }

        var stopBeforeDcp = new InvalidOperationException("The second environment gather completed.");
        BeforeOrchestratorStart(builder, async services =>
        {
            var model = services.GetRequiredService<DistributedApplicationModel>();
            var workload = model.Resources.Single(resource => resource.Name == WorkloadName);
            var second = await BuildExecutionConfigurationAsync(services, workload);
            var keys = second.EnvironmentVariables.Select(variable => variable.Key);
            await Assert.That(keys).DoesNotContain(appSetting).And.Contains(AwsSdkSettings.AccessKeyId);
            throw stopBeforeDcp;
        });
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(stopBeforeDcp);

        async Task AddAndGatherAsync(BeforeStartEvent start, CancellationToken cancellationToken)
        {
            var workload = builder.AddContainer(WorkloadName, TestImage)
                .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
                .WithEnvironment(appSetting, "synthetic");
            var first = await ExecutionConfigurationBuilder.Create(workload.Resource).WithEnvironmentVariablesConfig()
                .BuildAsync(start.Services.GetRequiredService<DistributedApplicationExecutionContext>(), cancellationToken: cancellationToken);
            await Assert.That(first.EnvironmentVariables.Select(variable => variable.Key)).IsEquivalentTo([appSetting]);
        }
    }

    [Test]
    public async Task Aspire_Dashboard_Is_Not_Auto_Wired_By_Either_Workload_Pass()
    {
        var builder = CreateEnabledBuilder();
        builder.Services.AddSingleton(new AwsIdentitySentinel(() => []));
        var stopBeforeDcp = new InvalidOperationException("The dashboard probe completed.");
        BeforeOrchestratorStart(builder, async services =>
        {
            var model = services.GetRequiredService<DistributedApplicationModel>();
            var dashboard = model.Resources.OfType<ExecutableResource>().Single();
            await Assert.That(AwsUpstreamTypes.AspireDashboardName).IsEqualTo(dashboard.Name);
            await Assert.That(dashboard.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
            throw stopBeforeDcp;
        });
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(stopBeforeDcp);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Container_Added_By_Later_BeforeStart_Subscriber_Is_Inspected(bool useEndpoint)
    {
        var key = useEndpoint ? S3EndpointKey : AwsSdkSettings.AccessKeyId;
        var value = useEndpoint ? RealEndpoint : SyntheticCredential;
        var reason = useEndpoint ? "to a real AWS endpoint" : "without an AWS connection style";
        var builder = CreateEnabledBuilder();
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            builder.AddContainer(WorkloadName, TestImage).WithEnvironment(key, value);
            return Task.CompletedTask;
        });
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var sentinel = app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>().Single();
        await sentinel.StartAsync(CancellationToken.None);
        var container = app.GetResource<ContainerResource>(WorkloadName);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(app, container));

        await Assert.That(error!.Message).Contains($"'{WorkloadName}' sets '{key}'").And.Contains(reason).And.DoesNotContain(value);
    }

    [Test]
    public async Task Container_With_An_Aws_Mount_Added_By_Later_BeforeStart_Subscriber_Stops_AppHost_Start()
    {
        // This builder points at a nonexistent DCP binary, so a missed rejection cannot launch anything.
        var builder = CreateEnabledBuilder();
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            builder.AddContainer(WorkloadName, TestImage)
                .WithAnnotation(new ContainerMountAnnotation(null, "/root/.aws", ContainerMountType.Volume, isReadOnly: false));
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains($"Container '{WorkloadName}' mounts a '.aws' path without an AWS connection style");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task StartAsync_Preserves_The_Swept_Container_Callback_Order(bool appendAfterSweep)
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage).WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk)
            .WithEnvironment("APP_SETTING", "original");
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var last = await GetLastCallbackAsync(container.Resource, expectedCount: 3);
        if (appendAfterSweep)
        {
            container.WithEnvironment("APP_SETTING", "late");
        }

        var sentinel = app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>().Single();
        await sentinel.StartAsync(CancellationToken.None);

        var callbacks = container.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().ToArray();
        await Assert.That(callbacks.Length).IsEqualTo(appendAfterSweep ? 4 : 3);
        await Assert.That(ReferenceEquals(callbacks[2], last)).IsTrue();
    }

    [Test]
    public async Task Callback_Appended_After_The_Sentinel_Is_Not_Observed()
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await GetLastCallbackAsync(container.Resource, expectedCount: 1);
        container.WithEnvironment(AwsSdkSettings.EndpointUrl, RealEndpoint);

        var context = await EvaluateCallbacksAsync(builder, container.Resource);

        await Assert.That(context.EnvironmentVariables.ContainsKey(AwsSdkSettings.EndpointUrl)).IsTrue();
    }

    [Test]
    public async Task Disabled_Emulator_Attaches_No_Sentinel()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = "false";
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(AwsSdkSettings.Profile, SyntheticCredential)
            .WithAnnotation(new ContainerMountAnnotation(null, "/root/.aws", ContainerMountType.Volume, isReadOnly: false));
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await GetLastCallbackAsync(container.Resource, expectedCount: 1);
        await EvaluateCallbacksAsync(builder, container.Resource);
        await AssertEnabledControlAsync();
    }

    [Test]
    public async Task Publish_Mode_Attaches_No_Sentinel()
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--AppHost:Operation=publish"]);
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(AwsSdkSettings.Profile, SyntheticCredential);
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await GetLastCallbackAsync(container.Resource, expectedCount: 1);
        await EvaluateCallbacksAsync(builder, container.Resource);
        await AssertEnabledControlAsync();
    }

    [Test]
    public async Task Emulator_Itself_Does_Not_Get_The_Sentinel()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var emulator = builder.AddLocalStack("localstack").WithLegacyRuntime()
            .WithEnvironment(AwsSdkSettings.Profile, SyntheticCredential);
        var container = builder.AddContainer(WorkloadName, TestImage);
        var before = emulator.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().ToArray();
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(emulator.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().SequenceEqual(before)).IsTrue();
        await GetLastCallbackAsync(container.Resource, expectedCount: 1);
    }

    [Test]
    public async Task Auto_Wired_Container_Can_Hold_The_Emulator_Identity_And_An_Aws_Mount()
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage).WithAwsConnectionStyle(AwsConnectionStyle.Contained)
            .WithAnnotation(new ContainerMountAnnotation(null, "/root/.aws", ContainerMountType.Volume, isReadOnly: false));
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await GetLastCallbackAsync(container.Resource, expectedCount: 2);
        var context = await EvaluateCallbacksAsync(builder, container.Resource);

        await Assert.That(container.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue();
        await Assert.That(context.EnvironmentVariables.ContainsKey(AwsSdkSettings.AccessKeyId)).IsTrue();
    }

    private static IDistributedApplicationBuilder CreateEnabledBuilder()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        return builder;
    }

    private static async Task AssertEnabledControlAsync()
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await GetLastCallbackAsync(container.Resource, expectedCount: 1);
    }

    private static async Task<EnvironmentCallbackAnnotation> GetLastCallbackAsync(ContainerResource resource, int expectedCount)
    {
        var callbacks = resource.Annotations.OfType<EnvironmentCallbackAnnotation>().ToArray();
        await Assert.That(callbacks.Length).IsEqualTo(expectedCount);
        return callbacks[^1];
    }

    private static async Task<EnvironmentCallbackContext> EvaluateCallbacksAsync(IDistributedApplicationBuilder builder, IResource resource)
    {
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, resource);
        foreach (var callback in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await callback.Callback(context);
        }

        return context;
    }

    private static Task<IExecutionConfigurationResult> BuildExecutionConfigurationAsync(DistributedApplication app, IResource resource) =>
        BuildExecutionConfigurationAsync(app.Services, resource);

    private static Task<IExecutionConfigurationResult> BuildExecutionConfigurationAsync(IServiceProvider services, IResource resource) =>
        ExecutionConfigurationBuilder.Create(resource).WithEnvironmentVariablesConfig()
            .BuildAsync(services.GetRequiredService<DistributedApplicationExecutionContext>());

    private static Task ReconcileAsync(DistributedApplication app) =>
        app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>().Single().StartAsync(CancellationToken.None);

    private static void BeforeOrchestratorStart(IDistributedApplicationBuilder builder, Func<IServiceProvider, Task> probe)
    {
        var orchestrator = builder.Services.Single(service => service.ServiceType == typeof(IHostedService) &&
            service.ImplementationType?.FullName == AwsUpstreamTypes.AspireOrchestratorHostService);
        builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = false);
        builder.Services.Insert(builder.Services.IndexOf(orchestrator),
            ServiceDescriptor.Singleton<IHostedService>(services => new PreOrchestratorProbe(() => probe(services))));
    }

    private sealed class PreOrchestratorProbe(Func<Task> probe) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => probe();
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StartupProbe(Func<Task> probe) : IHostedLifecycleService
    {
        public Task StartingAsync(CancellationToken cancellationToken) => probe();
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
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
