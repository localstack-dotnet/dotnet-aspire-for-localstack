using Aspire.Hosting.AWS.Lambda;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Microsoft.Extensions.Hosting;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public sealed class AwsIdentitySentinelTests
{
    internal const string WorkloadName = "worker";
    internal const string TestImage = "unused-test-image";
    internal const string RealEndpoint = "https://s3.eu-central-1.amazonaws.com/synthetic-marker";
    internal const string LocalEndpoint = "http://localhost:4566";
    internal const string S3EndpointKey = "AWS_ENDPOINT_URL_S3";
    internal const string SyntheticCredential = "AKIASYNTHETIC0000000";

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

        var lastAfterSecondSweep = await GetLastCallbackAsync(container.Resource, expectedCount: 3);
        await Assert.That(ReferenceEquals(last, lastAfterSecondSweep)).IsTrue();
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
        var callbackAfterReconciliation = await GetLastCallbackAsync(container.Resource, expectedCount: 1);
        await Assert.That(callbackAfterReconciliation).IsSameReferenceAs(callback);
    }

    [Test]
    public async Task Sentinel_Starts_Before_The_Real_Aspire_Orchestrator()
    {
        var builder = CreateEnabledBuilder();
        await using var app = builder.Build();
        var hostedServices = app.Services.GetServices<IHostedService>().ToList();
        var sentinel = hostedServices.OfType<AwsIdentitySentinel>().Single();
        var orchestrator = hostedServices.Single(service => service.GetType().FullName == PreOrchestratorHostedService.AspireOrchestratorHostService);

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
        await StartUntilOrchestratorAsync(builder, async services =>
        {
            var model = services.GetRequiredService<DistributedApplicationModel>();
            var late = model.Resources.OfType<ExecutableResource>().Single(resource => resource.Name == WorkloadName);
            await Assert.That(late.Annotations.OfType<AwsAutoWiredAnnotation>()).HasSingleItem();
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(services, late));
            await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.Contains("to a real AWS endpoint");
        });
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
        await StartUntilOrchestratorAsync(builder, async services =>
        {
            await Assert.That(reads).IsEqualTo(1).Because("the fallback must capture before the first environment gather");
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(services, executable));
            await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(S3EndpointKey).And.Contains("AppHost environment");
        });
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
        await StartUntilOrchestratorAsync(builder, async services =>
        {
            await Assert.That(evaluations).IsEqualTo(0).Because("reconciliation must not gather workload environments");
            var model = services.GetRequiredService<DistributedApplicationModel>();
            var late = model.Resources.OfType<ExecutableResource>().Single(resource => resource.Name == WorkloadName);
            var result = await BuildExecutionConfigurationAsync(services, late);
            await Assert.That(result.EnvironmentVariables.Select(variable => variable.Key)).Contains(appSetting).And.Contains(AwsSdkSettings.AccessKeyId);
            await Assert.That(evaluations).IsEqualTo(1);
        });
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

        await StartUntilOrchestratorAsync(builder, async services =>
        {
            var model = services.GetRequiredService<DistributedApplicationModel>();
            var workload = model.Resources.Single(resource => resource.Name == WorkloadName);
            var second = await BuildExecutionConfigurationAsync(services, workload);
            var keys = second.EnvironmentVariables.Select(variable => variable.Key);
            await Assert.That(keys).DoesNotContain(appSetting).And.Contains(AwsSdkSettings.AccessKeyId);
        });

        async Task AddAndGatherAsync(BeforeStartEvent start, CancellationToken cancellationToken)
        {
            var workload = builder.AddContainer(WorkloadName, TestImage)
                .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
                .WithEnvironment(appSetting, "synthetic");
            var first = await ExecutionConfigurationBuilder.Create(workload.Resource).WithEnvironmentVariablesConfig()
                .BuildAsync(start.Services.GetRequiredService<DistributedApplicationExecutionContext>(), cancellationToken: cancellationToken);
            await Assert.That(first.EnvironmentVariables.Select(variable => variable.Key)).IsEquivalentTo([appSetting], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task Aspire_Dashboard_Is_Not_Auto_Wired_By_Either_Workload_Pass()
    {
        var builder = CreateEnabledBuilder();
        builder.Services.AddSingleton(new AwsIdentitySentinel(() => []));
        await StartUntilOrchestratorAsync(builder, async services =>
        {
            var model = services.GetRequiredService<DistributedApplicationModel>();
            var dashboard = model.Resources.OfType<ExecutableResource>().Single();
            await Assert.That(AwsUpstreamTypes.AspireDashboardName).IsEqualTo(dashboard.Name);
            await Assert.That(dashboard.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
        });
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
        await ReconcileAsync(app);
        var container = app.GetResource<ContainerResource>(WorkloadName);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => BuildExecutionConfigurationAsync(app, container));

        await Assert.That(error!.Message).Contains($"'{WorkloadName}' sets '{key}'").And.Contains(reason).And.DoesNotContain(value);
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

        await ReconcileAsync(app);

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

    internal static IDistributedApplicationBuilder CreateEnabledBuilder()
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

    internal static async Task<EnvironmentCallbackAnnotation> GetLastCallbackAsync(ContainerResource resource, int expectedCount)
    {
        var callbacks = resource.Annotations.OfType<EnvironmentCallbackAnnotation>().ToArray();
        await Assert.That(callbacks.Length).IsEqualTo(expectedCount);
        return callbacks[^1];
    }

    internal static async Task<EnvironmentCallbackContext> EvaluateCallbacksAsync(IDistributedApplicationBuilder builder, IResource resource)
    {
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, resource);
        foreach (var callback in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await callback.Callback(context);
        }

        return context;
    }

    internal static Task<IExecutionConfigurationResult> BuildExecutionConfigurationAsync(DistributedApplication app, IResource resource) =>
        BuildExecutionConfigurationAsync(app.Services, resource);

    internal static Task<IExecutionConfigurationResult> BuildExecutionConfigurationAsync(IServiceProvider services, IResource resource) =>
        ExecutionConfigurationBuilder.Create(resource).WithEnvironmentVariablesConfig()
            .BuildAsync(services.GetRequiredService<DistributedApplicationExecutionContext>());

    internal static Task ReconcileAsync(DistributedApplication app) =>
        app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>().Single().StartAsync(CancellationToken.None);

    /// <summary>Starts the AppHost, runs the probe as the last service before the orchestrator, and stops there.</summary>
    private static async Task StartUntilOrchestratorAsync(IDistributedApplicationBuilder builder, Func<IServiceProvider, Task> probe)
    {
        var stop = new InvalidOperationException("The probe completed.");
        var orchestrator = builder.Services.Single(service => service.ServiceType == typeof(IHostedService) &&
            service.ImplementationType?.FullName == PreOrchestratorHostedService.AspireOrchestratorHostService);
        builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = false);
        builder.Services.Insert(builder.Services.IndexOf(orchestrator),
            ServiceDescriptor.Singleton<IHostedService>(services => new PreOrchestratorProbe(async () =>
            {
                await probe(services);
                throw stop;
            })));
        await AssertStopsWithAsync(builder, stop);
    }

    internal static async Task AssertStopsWithAsync(IDistributedApplicationBuilder builder, InvalidOperationException stop)
    {
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(stop);
    }

    private sealed class PreOrchestratorProbe(Func<Task> probe) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => probe();
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class StartupProbe(Func<Task> probe) : IHostedLifecycleService
    {
        public Task StartingAsync(CancellationToken cancellationToken) => probe();
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
