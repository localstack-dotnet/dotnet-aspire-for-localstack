using Amazon.CDK.AWS.SQS;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.Runtime;
using Aspire.Hosting.LocalStack.LocalStack;
using Aspire.Hosting.Pipelines;
using Constructs;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using InvalidOperationException = System.InvalidOperationException;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

[NotInParallel("IntegrationTests")]
public class PersistentLifetimeTests
{
    [Test]
    [Timeout(120_000)]
    public async Task Legacy_Selected_In_A_Later_StartingAsync_Runs_Without_A_Token(CancellationToken cancellationToken)
    {
        var runtime = RuntimeTestConfiguration.Read("legacy", LocalStackRuntimeCatalog.Production);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        builder.Configuration[LocalStackConfigurationKeys.AuthToken] = "";
        var localStack = builder.AddLocalStack("late-legacy", options => options.WithEnabled(true));
        var selector = Substitute.For<IHostedLifecycleService>();
        selector.StartingAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await Task.Yield();
            localStack.WithLegacyRuntime();
        });
        builder.Services.AddSingleton<IHostedService>(selector);
        await using var app = await builder.BuildAsync(cancellationToken);

        await app.StartAsync(cancellationToken);
        var started = await app.ResourceNotifications.WaitForResourceAsync(localStack.Resource.Name,
            update => update.Snapshot.HealthStatus == Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy
                || update.Snapshot.State?.Text == KnownResourceStates.FailedToStart, cancellationToken);
        await Assert.That(started.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.Running);
        await Assert.That(ContainerProperty(started, DcpContainerSnapshotProperties.Image))
            .IsEqualTo($"{LocalStackContainerImageTags.Registry}/{LocalStackContainerImageTags.Image}:{LocalStackContainerImageTags.LegacyTag}");
        await Assert.That(ContainerProperty(started, DcpContainerSnapshotProperties.Id)).IsNotNull();
    }

    [Test]
    [Timeout(120_000)]
    public async Task Allocation_Edits_Do_Not_Require_A_Token_For_The_Prepared_Legacy_Image_Even_On_Restart(CancellationToken cancellationToken)
    {
        var runtime = RuntimeTestConfiguration.Read("legacy", LocalStackRuntimeCatalog.Production);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        builder.Configuration[LocalStackConfigurationKeys.AuthToken] = "";
        var localStack = builder.AddLocalStack("allocation-edit", options => options.WithEnabled(true));
        builder.Pipeline.WithFinalAction(WellKnownPipelineSteps.BeforeStart, _ =>
        {
            localStack.WithLegacyRuntime();
            return Task.CompletedTask;
        });
        builder.Eventing.Subscribe<ResourceEndpointsAllocatedEvent>(localStack.Resource, (_, _) =>
        {
            localStack.WithImageTag(LocalStackContainerImageTags.Tag);
            return Task.CompletedTask;
        });
        await using var app = await builder.BuildAsync(cancellationToken);

        await app.StartAsync(cancellationToken);
        var name = localStack.Resource.Name;
        var legacyReference = $"{LocalStackContainerImageTags.Registry}/{LocalStackContainerImageTags.Image}:{LocalStackContainerImageTags.LegacyTag}";
        var started = await app.ResourceNotifications.WaitForResourceAsync(name,
            update => update.Snapshot.HealthStatus == Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy
                || update.Snapshot.State?.Text == KnownResourceStates.FailedToStart, cancellationToken);
        await Assert.That(started.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.Running);
        await Assert.That(ContainerProperty(started, DcpContainerSnapshotProperties.Image)).IsEqualTo(legacyReference);
        var firstId = ContainerProperty(started, DcpContainerSnapshotProperties.Id);
        await Assert.That(firstId).IsNotNull();

        var restarted = await app.ResourceCommands.ExecuteCommandAsync(started.ResourceId, KnownResourceCommands.RestartCommand, cancellationToken);
        await Assert.That(restarted.Success).IsTrue();
        var replacement = await app.ResourceNotifications.WaitForResourceAsync(name,
            update => (update.Snapshot.HealthStatus == Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy
                    && ContainerProperty(update, DcpContainerSnapshotProperties.Id) is { } id && id != firstId)
                || update.Snapshot.State?.Text == KnownResourceStates.FailedToStart, cancellationToken);
        await Assert.That(replacement.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.Running);
        await Assert.That(ContainerProperty(replacement, DcpContainerSnapshotProperties.Image)).IsEqualTo(legacyReference);
    }

    private static string? ContainerProperty(ResourceEvent update, string propertyName) =>
        update.Snapshot.Properties.SingleOrDefault(property => property.Name == propertyName)?.Value as string;

    [Test]
    [Timeout(120_000)]
    public async Task Persistent_Explicit_Start_With_A_Late_Legacy_Selection_Reaches_Healthy_Without_A_Token(CancellationToken cancellationToken)
    {
        var name = "explicit-legacy-" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
            builder.Configuration[LocalStackConfigurationKeys.AuthToken] = "";
            var localStack = builder.AddLocalStack(name, options => options.WithEnabled(true))
                .WithContainerName(name).WithLifetime(ContainerLifetime.Persistent).WithExplicitStart();
            builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
            {
                localStack.WithLegacyRuntime();
                return Task.CompletedTask;
            });
            await using var app = await builder.BuildAsync(cancellationToken);

            await app.StartAsync(cancellationToken);
            var readyToStart = await app.ResourceNotifications.WaitForResourceAsync(name,
                update => update.Snapshot.State?.Text == KnownResourceStates.FailedToStart
                    || update.Snapshot.State?.Text == KnownResourceStates.NotStarted, cancellationToken);
            await Assert.That(readyToStart.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.NotStarted);

            var started = await app.ResourceCommands.ExecuteCommandAsync(readyToStart.ResourceId, KnownResourceCommands.StartCommand, cancellationToken);
            await Assert.That(started.Success).IsTrue();
            var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(name, cancellationToken);
            var image = healthy.Snapshot.Properties.Single(property => property.Name == DcpContainerSnapshotProperties.Image).Value as string;
            await Assert.That(image).IsEqualTo(
                $"{LocalStackContainerImageTags.Registry}/{LocalStackContainerImageTags.Image}:{LocalStackContainerImageTags.LegacyTag}");
        }
        finally
        {
            await DockerCli.RemoveContainerAsync(name);
        }
    }

    [Test]
    [Timeout(240_000)]
    public async Task Persistent_Emulator_Keeps_Its_Host_Port_Across_Two_AppHost_Runs(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("localstack-restart-");
        var name = "restart-" + Guid.NewGuid().ToString("N");
        try
        {
            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            var secrets = Path.Combine(directory.FullName, "secrets.json");
            var first = await RunAppHostAsync(runtime, name, secrets, createStack: true, cancellationToken);
            await Assert.That(first.Port).IsNotEqualTo(4566);
            await Assert.That(File.Exists(secrets)).IsTrue();
            var persistedPort = await ReadPersistedPortAsync(secrets, name, cancellationToken);
            await Assert.That(persistedPort).IsEqualTo(first.Port);

            var second = await RunAppHostAsync(runtime, name, secrets, createStack: false, cancellationToken);

            await Assert.That(second.Port).IsEqualTo(first.Port);
            await Assert.That(second.ContainerId).IsEqualTo(first.ContainerId);
            await Assert.That(second.StackId).IsEqualTo(first.StackId);
        }
        finally
        {
            try
            {
                await DockerCli.RemoveContainerAsync(name);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }

    [Test]
    [Timeout(420_000)]
    public async Task Persistent_Emulator_Reuses_The_Cdk_Bootstrap_When_The_Digest_Matches(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("localstack-cdk-restart-");
        var name = "cdk-restart-" + Guid.NewGuid().ToString("N");
        try
        {
            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            var secrets = Path.Combine(directory.FullName, "secrets.json");
            var first = await RunCdkAppHostAsync(runtime, name, secrets, writeReceipt: true, cancellationToken);
            var second = await RunCdkAppHostAsync(runtime, name, secrets, writeReceipt: false, cancellationToken);

            await Assert.That(second.ContainerId).IsEqualTo(first.ContainerId);
            await Assert.That(second.Bootstrap.StackId).IsEqualTo(first.Bootstrap.StackId);
            await Assert.That(second.Bootstrap.StackStatus.Value).IsEqualTo("CREATE_COMPLETE");
            await Assert.That(second.Bootstrap.LastUpdatedTime).IsEqualTo(first.Bootstrap.LastUpdatedTime);
            var version = first.Bootstrap.Outputs.Single(output => output.OutputKey == "BootstrapVersion").OutputValue;
            await Assert.That(int.Parse(version, CultureInfo.InvariantCulture)).IsGreaterThan(0);
            var digest = first.Bootstrap.Tags.Single(tag => tag.Key == "AspireAppHost_SHA256").Value;
            await Assert.That(digest).IsNotEmpty();
            await Assert.That(second.Bootstrap.Tags.Single(tag => tag.Key == "AspireAppHost_SHA256").Value).IsEqualTo(digest);
            await Assert.That(second.BootstrapLog).Contains("CloudFormation Template for CloudFormation stack CDKBootstrap has not changed");
            await Assert.That(second.BootstrapLog).DoesNotContain("Creating CloudFormation change set");
        }
        finally
        {
            try
            {
                await DockerCli.RemoveContainerAsync(name);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }

    [Test]
    [Timeout(300_000)]
    public async Task Data_Volume_Survives_Container_Replacement(CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        if (runtime.Profile == RuntimeTestProfile.Current)
        {
            await DataVolumePersistenceCheck.RunAsync(
                runtime.CreateTestAppHostAsync,
                (builder, name, volume) => runtime.ConfigureContainer(
                        builder.AddLocalStack(name, options => options.WithEnabled(true).WithRegion("us-east-1").WithCredentials("test", "test")))
                    .WithDataVolume(volume),
                "ls",
                new DataVolumeExpectation("/var/lib/localstack", "PERSISTENCE", "1"),
                cancellationToken);
            return;
        }

        // Legacy (community 4.14.0) stays runnable without skips: verify the mount, PERSISTENCE=1 spec, and healthy start.
        var volume = "ls-legacy-vol-" + Guid.NewGuid().ToString("N");
        try
        {
            await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
            var localStack = runtime.ConfigureContainer(
                    builder.AddLocalStack("ls-legacy-vol", options => options.WithEnabled(true).WithRegion("us-east-1").WithCredentials("test", "test")))
                .WithDataVolume(volume);
            var mount = localStack.Resource.Annotations.OfType<ContainerMountAnnotation>().Single();
            await Assert.That(mount.Source).IsEqualTo(volume);
            await Assert.That(mount.Target).IsEqualTo("/var/lib/localstack");
            await Assert.That(localStack.Resource.Annotations.OfType<ContainerLifetimeAnnotation>().Last().Lifetime)
                .IsEqualTo(ContainerLifetime.Session);
            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(localStack.Resource.Name, cancellationToken);
            await Assert.That(healthy.Snapshot.EnvironmentVariables.Single(e => e.Name == "PERSISTENCE").Value).IsEqualTo("1");
        }
        finally
        {
            await DataVolumePersistenceCheck.RemoveVolumeAsync(volume);
        }
    }

    /// <summary>Runs an AppHost with a persistent emulator and one CDK stack, and reads the bootstrap stack it ends with.</summary>
    private static async Task<(string ContainerId, Stack Bootstrap, string BootstrapLog)> RunCdkAppHostAsync(RuntimeTestConfiguration runtime,
        string name, string secrets, bool writeReceipt, CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
                [.. runtime.CreateAppHostArguments(), $"ASPIRE_SECRETS_FILE={secrets}"], cancellationToken);
        builder.Configuration["DcpPublisher:RandomizePorts"] = "false";
        runtime.ConfigureContainer(builder.AddLocalStack(name,
                options => options.WithEnabled(true).WithRegion("us-east-1").WithCredentials("test", "test")))
            .WithContainerName(name).WithLifetime(ContainerLifetime.Persistent);
        var cdk = builder.AddAWSCDKStack("restart-stack", scope => new QueueStack(scope, "RestartQueueStack"));
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        if (writeReceipt)
        {
            await runtime.WriteStartedImageReceiptAsync(app, name, "cdk-bootstrap-restart", cancellationToken);
        }

        var outputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(app.ResourceNotifications, cdk.Resource.Name, cancellationToken);
        var queueName = outputs.GetOutput("QueueName");
        await Assert.That(queueName).IsNotEmpty();
        var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(name, cancellationToken);
        var id = healthy.Snapshot.Properties.Single(property => property.Name == DcpContainerSnapshotProperties.Id).Value as string
            ?? throw new InvalidOperationException("The healthy emulator did not have a container ID.");
        var endpoint = app.GetEndpoint(name, "http");
        using var client = new AmazonCloudFormationClient(new BasicAWSCredentials("test", "test"), new AmazonCloudFormationConfig
        {
            ServiceURL = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", endpoint.Port).Uri.AbsoluteUri,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });
        var bootstrap = await client.DescribeStacksAsync(new DescribeStacksRequest { StackName = "CDKBootstrap" }, cancellationToken);
        var stack = await client.DescribeStacksAsync(new DescribeStacksRequest { StackName = cdk.Resource.StackName }, cancellationToken);
        await Assert.That(stack.Stacks.Single().Outputs.Single(output => output.OutputKey == "QueueName").OutputValue)
            .IsEqualTo(queueName);
        var bootstrapResource = app.Services.GetRequiredService<DistributedApplicationModel>().Resources.Single(resource => resource.Name == "CDKBootstrap");
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        await using var batches = logs.WatchAsync(bootstrapResource).WithCancellation(cancellationToken).GetAsyncEnumerator();
        var bootstrapLog = await batches.MoveNextAsync() ? string.Join('\n', batches.Current.Select(static line => line.Content)) : string.Empty;
        return (id, bootstrap.Stacks.Single(), bootstrapLog);
    }

    private static async Task<(int Port, string ContainerId, string StackId)> RunAppHostAsync(RuntimeTestConfiguration runtime,
        string name, string secrets, bool createStack, CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
                [.. runtime.CreateAppHostArguments(), $"ASPIRE_SECRETS_FILE={secrets}"], cancellationToken);
        builder.Configuration["DcpPublisher:RandomizePorts"] = "false";
        runtime.ConfigureContainer(builder.AddLocalStack(name,
                options => options.WithEnabled(true).WithRegion("us-east-1").WithCredentials("test", "test")))
            .WithContainerName(name).WithLifetime(ContainerLifetime.Persistent);
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        if (createStack)
        {
            await runtime.WriteStartedImageReceiptAsync(app, name, "persistent-restart", cancellationToken);
        }

        var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(name, cancellationToken);
        var id = healthy.Snapshot.Properties.Single(property => property.Name == DcpContainerSnapshotProperties.Id).Value as string
            ?? throw new InvalidOperationException("The healthy emulator did not have a container ID.");
        var endpoint = app.GetEndpoint(name, "http");
        using var client = new AmazonCloudFormationClient(new BasicAWSCredentials("test", "test"), new AmazonCloudFormationConfig
        {
            ServiceURL = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", endpoint.Port).Uri.AbsoluteUri,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });
        var stackId = await ReadStackAsync(client, name, createStack, cancellationToken);
        return (endpoint.Port, id, stackId);
    }

    private static async Task<string> ReadStackAsync(AmazonCloudFormationClient client, string name, bool createStack,
        CancellationToken cancellationToken)
    {
        if (createStack)
        {
            var response = await client.CreateStackAsync(new CreateStackRequest
            {
                StackName = name,
                TemplateBody = """{"Resources":{"Marker":{"Type":"AWS::SQS::Queue"}}}""",
            }, cancellationToken);
            return response.StackId ?? throw new InvalidOperationException("Stack creation returned no ID.");
        }

        var observed = await client.DescribeStacksAsync(new DescribeStacksRequest { StackName = name }, cancellationToken);
        var stack = observed.Stacks.Single();
        await Assert.That(stack.StackName).IsEqualTo(name);
        await Assert.That(stack.StackStatus.Value).IsEqualTo("CREATE_COMPLETE");
        return stack.StackId ?? throw new InvalidOperationException("The existing stack did not have an ID.");
    }

    private static async Task<int> ReadPersistedPortAsync(string secrets, string name, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(secrets);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return int.Parse(document.RootElement.GetProperty($"Resources:{name}:http:port").GetString()!, CultureInfo.InvariantCulture);
    }

    private sealed class QueueStack : Amazon.CDK.Stack
    {
        public QueueStack(Construct scope, string id)
            : base(scope, id)
        {
            var queue = new Queue(this, "Queue");
            _ = new Amazon.CDK.CfnOutput(this, "QueueName", new Amazon.CDK.CfnOutputProps { Value = queue.QueueName });
        }
    }
}
