using System.Globalization;
using Amazon.CDK.AWS.SQS;
using Amazon.CloudFormation.Model;
using Aspire.Hosting.AWS.Lambda;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Constructs;
using CdkStack = Amazon.CDK.Stack;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.AutoWire;

/// <summary>Which workloads the sweep auto-wires, with which connection style, and that it does so once.</summary>
public class WorkloadAutoWireTests
{
    private static readonly string HostUrl = $"http://{AutoWireTestHost.HostName}:{AutoWireTestHost.HostPort}";
    private static readonly string ContainerUrl = $"http://{AutoWireTestHost.ContainerAlias}:{AutoWireTestHost.ContainerPort}";

    [Test]
    public async Task Project_Without_A_Reference_Gets_The_Client_Style()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var project = builder.AddResource(new ProjectResource("api"));
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(variables["LocalStack__Config__LocalStackHost"]).IsEqualTo(AutoWireTestHost.HostName);
        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
        await Assert.That(project.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue();
    }

    [Test]
    public async Task Tokenless_Client_Project_Still_Gets_The_Default_Region()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var project = builder.AddResource(new ProjectResource("api"));
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(variables["LocalStack__Session__RegionName"]).IsEqualTo("us-east-1");
        await Assert.That(variables).DoesNotContainKey("LocalStack__Session__AwsSessionToken");
    }

    [Test]
    public async Task Project_Referencing_A_Stack_Keeps_Its_Output_And_Receives_Client_Settings()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithRegion("eu-central-1")).WithLegacyRuntime();
        var stack = Substitute.For<ICloudFormationTemplateResource>();
        ResourceAnnotationCollection annotations = [];
        stack.Name.Returns("template");
        stack.Annotations.Returns(annotations);
        stack.Outputs.Returns([new() { OutputKey = "QueueName", OutputValue = "synthetic-stack-queue" }]);
        var template = builder.AddResource(stack);
        var project = builder.AddResource(new ProjectResource("api")).WithReference(template);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS__Resources__QueueName"]).IsEqualTo("synthetic-stack-queue");
        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(variables["LocalStack__Config__LocalStackHost"]).IsEqualTo(AutoWireTestHost.HostName);
        await Assert.That(variables["LocalStack__Config__EdgePort"]).IsEqualTo(AutoWireTestHost.HostPort.ToString(CultureInfo.InvariantCulture));
        await Assert.That(variables["LocalStack__Session__RegionName"]).IsEqualTo("eu-central-1");
        var wait = await Assert.That(project.Resource.Annotations.OfType<WaitAnnotation>()).HasSingleItem();
        await Assert.That(wait.Resource).IsSameReferenceAs(template.Resource);
    }

    [Test]
    public async Task Dotnet_Program_Executable_Gets_The_Client_Style()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var program = builder.AddResource(new DotnetProgramExecutable("file-app"));
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, program.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
    }

    [Test]
    public async Task Executable_Without_A_Reference_Gets_The_AwsSdk_Style()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var executable = builder.AddExecutable("node-app", "not-run", ".");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("False");
    }

    [Test]
    public async Task Executable_Overrides_Profile_Aliases_From_The_Model()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment("aws__PROFILE", "marker")
            .WithEnvironment("AWS:Profile", "marker")
            .WithEnvironment("AWS:awsprofilename", "marker")
            .WithEnvironment("AWS__ProfilesLocation", "unrelated")
            .WithEnvironment("aws:AWSProfilesLocation", "unrelated")
            .WithEnvironment("AWS__AWSProfileNameSuffix", "unrelated");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["aws__PROFILE"]).IsEmpty();
        await Assert.That(variables["AWS:Profile"]).IsEmpty();
        await Assert.That(variables["AWS:awsprofilename"]).IsEmpty();
        await Assert.That(variables["AWS__ProfilesLocation"]).IsEqualTo("unrelated");
        await Assert.That(variables["aws:AWSProfilesLocation"]).IsEqualTo("unrelated");
        await Assert.That(variables["AWS__AWSProfileNameSuffix"]).IsEqualTo("unrelated");
    }

    [Test]
    public async Task Lambda_And_ApiGateway_Emulators_Get_Credentials_And_No_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("synthetic-id", "synthetic-key")
                .WithConnectionStyle(AwsConnectionStyle.AwsSdk)).WithLegacyRuntime();
        var lambda = builder.AddResource(new LambdaEmulatorResource("lambda-tool")).WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
        var gateway = builder.AddResource(new APIGatewayEmulatorResource("gateway-tool", APIGatewayType.HttpV2));
        await using var app = await StartAsync(builder, localStack);

        foreach (var tool in new IResource[] { lambda.Resource, gateway.Resource })
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, tool, KnownNetworkIdentifiers.LocalhostNetwork);
            await Assert.That(variables).IsEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["AWS_IGNORE_CONFIGURED_ENDPOINT_URLS"] = "false",
                ["AWS_ACCESS_KEY_ID"] = "synthetic-id",
                ["AWS_SECRET_ACCESS_KEY"] = "synthetic-key",
                ["AWS_SESSION_TOKEN"] = string.Empty,
                ["AWS_PROFILE"] = string.Empty,
                ["AWS__Profile"] = string.Empty,
                ["AWS_REGION"] = "eu-central-1",
                ["AWS__Region"] = "eu-central-1",
                ["AWS_EC2_METADATA_DISABLED"] = "true",
            });
            await Assert.That(tool.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        }
    }

    [Test]
    public async Task Redis_Container_Gets_No_Aws_Or_LocalStack_Keys()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var redis = builder.AddContainer("redis", "redis").WithEnvironment("REDIS_ARGS", "--save 60 1");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, redis.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables.Keys).IsEquivalentTo(["REDIS_ARGS"]);
        await Assert.That(redis.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
    }

    [Test]
    public async Task Unsignalled_Container_Preserves_Its_NonAws_Connection_String()
    {
        const string connectionString = "redis.test:6379";
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Configuration["ConnectionStrings:other"] = connectionString;
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var other = builder.AddConnectionString("other");
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(other);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables).IsEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ConnectionStrings__other"] = connectionString,
        });
    }

    [Test]
    public async Task Container_That_Only_Waits_For_The_Emulator_Is_Not_AutoWired()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var waiter = builder.AddContainer("waiter", "unused-test-image").WaitFor(localStack);
        await using var app = await StartAsync(builder, localStack);

        await Assert.That(waiter.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();

        // The one callback is the identity sentinel, which only reads the environment.
        await Assert.That(waiter.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(1);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, waiter.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        await Assert.That(variables.Keys).IsEmpty();
    }

    [Test]
    public async Task Container_With_A_Stack_Reference_Gets_The_Container_Network_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var template = builder.AddAWSCloudFormationTemplate("template", "template.json");
        var cli = builder.AddContainer("aws-cli", "unused-test-image").WithReference(template);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, cli.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
        await Assert.That(cli.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue();
    }

    [Test]
    public async Task Container_Referencing_The_Emulator_Is_AutoWired()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
    }

    [Test]
    public async Task Dockerfile_Container_Is_AutoWired_Without_A_Reference()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var built = builder.AddContainer("built", "unused-test-image")
            .WithAnnotation(new DockerfileBuildAnnotation(".", "Dockerfile", stage: null));
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, built.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
    }

    [Test]
    public async Task Container_Referencing_AwsSdkConfig_Is_AutoWired()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(Amazon.RegionEndpoint.EUCentral1);
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(awsConfig);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
    }

    [Test]
    public async Task Container_Selecting_A_Style_Is_AutoWired_Without_Another_Signal()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var container = builder.AddContainer("consumer", "unused-test-image").WithAwsConnectionStyle(AwsConnectionStyle.Contained);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("False");
        await Assert.That(variables).DoesNotContainKey("AWS_ENDPOINT_URL");
        await Assert.That(variables).ContainsKey("AWS_ACCESS_KEY_ID");
    }

    [Test]
    [Arguments(null, null, AwsConnectionStyle.LocalStackClient)]
    [Arguments(AwsConnectionStyle.AwsSdk, null, AwsConnectionStyle.AwsSdk)]
    [Arguments(AwsConnectionStyle.AwsSdk, AwsConnectionStyle.Contained, AwsConnectionStyle.Contained)]
    [Arguments(null, AwsConnectionStyle.AwsSdk, AwsConnectionStyle.AwsSdk)]
    public async Task Workload_Override_Beats_Global_Override_Beats_Type_Default(
        AwsConnectionStyle? global, AwsConnectionStyle? workload, AwsConnectionStyle expected)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.ConnectionStyle = global).WithLegacyRuntime();
        var project = builder.AddResource(new ProjectResource("api"));
        if (workload is { } style)
        {
            project.WithAwsConnectionStyle(style);
        }

        await using var app = await StartAsync(builder, localStack);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(StyleOf(variables)).IsEqualTo(expected);
    }

    [Test]
    public async Task Global_Style_Binds_From_The_Hosting_Configuration_Section()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Configuration["Aspire:Hosting:LocalStack:ConnectionStyle"] = "Contained";
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var executable = builder.AddExecutable("worker", "not-run", ".");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(StyleOf(variables)).IsEqualTo(AwsConnectionStyle.Contained);
    }

    [Test]
    public async Task Undefined_Styles_Are_Rejected()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var worker = builder.AddExecutable("worker", "not-run", ".");

        await Assert.That(() => worker.WithAwsConnectionStyle((AwsConnectionStyle)42)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new LocalStackHostingOptions().WithConnectionStyle((AwsConnectionStyle)42)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => builder.AddLocalStack("localstack", options => options.ConnectionStyle = (AwsConnectionStyle)42))
            .Throws<DistributedApplicationException>();
    }

    [Test]
    public async Task No_WaitFor_Or_Relationship_Is_Added_To_Unreferenced_Host_Processes()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var project = builder.AddResource(new ProjectResource("api"));
        var executable = builder.AddExecutable("worker", "not-run", ".");
        await using var app = await StartAsync(builder, localStack);

        foreach (var hostProcess in new IResource[] { project.Resource, executable.Resource })
        {
            await Assert.That(hostProcess.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue();
            await Assert.That(hostProcess.Annotations.OfType<WaitAnnotation>()).IsEmpty();
            await Assert.That(hostProcess.Annotations.OfType<ResourceRelationshipAnnotation>()).IsEmpty();
            await Assert.That(hostProcess.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).IsEmpty();
        }
    }

    [Test]
    public async Task AutoWire_Is_Registered_Once_Across_Repeated_BeforeStart()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        IResource[] workloads =
        [
            builder.AddResource(new ProjectResource("api")).Resource,
            builder.AddExecutable("worker", "not-run", ".").Resource,
            builder.AddContainer("consumer", "unused-test-image").WithReference(localStack).Resource,
            builder.AddResource(new LambdaEmulatorResource("lambda-tool")).Resource,
        ];
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var callbacks = workloads.Select(workload => workload.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).ToArray();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(workloads.Select(workload => workload.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()))
            .IsEquivalentTo(callbacks, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        foreach (var (workload, count) in workloads.Zip(callbacks))
        {
            await Assert.That(count).IsGreaterThanOrEqualTo(1).Because($"'{workload.Name}' must have at least one environment callback.");
        }
    }

    [Test]
    public async Task Each_AutoWired_Workload_Logs_Its_Style_And_Reason_Once()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var template = builder.AddAWSCloudFormationTemplate("template", "template.json");
        (IResource Resource, string Expected)[] workloads =
        [
            (builder.AddResource(new ProjectResource("api")).Resource, "LocalStackClient connection style (host process)"),
            (builder.AddExecutable("worker", "not-run", ".").Resource, "AwsSdk connection style (host process)"),
            (builder.AddContainer("cli", "unused-test-image").WithReference(template).Resource, "AwsSdk connection style (referenced AWS resource)"),
            (builder.AddContainer("built", "unused-test-image").WithAnnotation(new DockerfileBuildAnnotation(".", "Dockerfile", null)).Resource,
                "AwsSdk connection style (Dockerfile build)"),
            (builder.AddExecutable("chosen", "not-run", ".").WithAwsConnectionStyle(AwsConnectionStyle.Contained).Resource,
                "Contained connection style (override)"),
            (builder.AddResource(new LambdaEmulatorResource("lambda-tool")).Resource, "no endpoint (AWS local tool)"),
        ];
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        foreach (var (resource, expected) in workloads)
        {
            var lines = (await AutoWireTestHost.ReadLogsAsync(app, resource)).Where(line => line.Contains("Auto-wired", StringComparison.Ordinal)).ToArray();
            await Assert.That(lines).HasSingleItem().Because($"'{resource.Name}' should log once.");
            await Assert.That(lines[0]).Contains("'localstack'").And.Contains(expected);
        }
    }

    [Test]
    public async Task Nothing_Is_AutoWired_When_The_Emulator_Is_Disabled()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack", options => options.WithEnabled(false));
        var project = builder.AddResource(new ProjectResource("api"));
        var executable = builder.AddExecutable("worker", "not-run", ".");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(project.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>()).IsEmpty();
        await Assert.That(executable.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>()).IsEmpty();
    }

    [Test]
    public async Task Publish_Manifest_Has_No_Emulator_Keys()
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--AppHost:Operation=publish"]);
        var localStack = builder.AddLocalStack("localstack");
        var project = builder.AddResource(new ProjectResource("api")).WithReference(localStack);
        var executable = builder.AddExecutable("worker", "not-run", ".");
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack);
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        // Publish mode allocates no endpoint: a value that needed one would wait forever, so bound the evaluation.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var workload in new IResource[] { project.Resource, executable.Resource, container.Resource })
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, workload, KnownNetworkIdentifiers.LocalhostNetwork, timeout.Token);
            await Assert.That(variables.Keys.Where(key => key.StartsWith("LocalStack__", StringComparison.Ordinal)
                || key.StartsWith("AWS_", StringComparison.Ordinal) || key.StartsWith("AWS__", StringComparison.Ordinal))).IsEmpty();
            await Assert.That(workload.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
        }
    }

    [Test]
    [NotInParallel(["Jsii", "AwsSdkPipelineCustomizer", "AwsSdkCredentialsGenerators"])]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Prebuilt_Containers_Sharing_A_Cdk_Stack_AutoWire_Only_Actual_Consumers(bool containersBeforeStack)
    {
        const string resolvedOutput = "http://localstack.dev.internal:4566/000000000000/synthetic-queue";
        var builder = AwsBridgeTests.CreateRunBuilder();
        IResourceBuilder<LocalStackResource> localStack;
        IResourceBuilder<ContainerResource> waiter;
        IResourceBuilder<ContainerResource> wholeStack;
        IResourceBuilder<ContainerResource> outputConsumer;
        IResourceBuilder<ContainerResource> constructConsumer;
        IResourceBuilder<ContainerResource> literal;
        IResourceBuilder<IStackResource<TestQueueStack>> stack;
        IResourceBuilder<IConstructResource<Queue>> construct;

        if (containersBeforeStack)
        {
            waiter = builder.AddContainer("waiter", "unused-test-image");
            wholeStack = builder.AddContainer("whole-stack", "unused-test-image");
            outputConsumer = builder.AddContainer("output-consumer", "unused-test-image");
            constructConsumer = builder.AddContainer("construct-consumer", "unused-test-image");
            literal = builder.AddContainer("literal", "unused-test-image");
            stack = builder.AddAWSCDKStack("shared-stack", scope => new TestQueueStack(scope, "SharedStack"));
            construct = stack.AddConstruct("queue-construct", scope => new Queue(scope, "ConstructQueue"));
            localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        }
        else
        {
            localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
            stack = builder.AddAWSCDKStack("shared-stack", scope => new TestQueueStack(scope, "SharedStack"));
            construct = stack.AddConstruct("queue-construct", scope => new Queue(scope, "ConstructQueue"));
            waiter = builder.AddContainer("waiter", "unused-test-image");
            wholeStack = builder.AddContainer("whole-stack", "unused-test-image");
            outputConsumer = builder.AddContainer("output-consumer", "unused-test-image");
            constructConsumer = builder.AddContainer("construct-consumer", "unused-test-image");
            literal = builder.AddContainer("literal", "unused-test-image");
        }

        stack.AddOutput("QueueUrl", s => s.Queue.QueueUrl);
        waiter.WaitFor(stack);
        wholeStack.WithReference(stack);
        var stackOutput = stack.GetOutput("QueueUrl");
        outputConsumer.WithEnvironment("QUEUE_URL", stackOutput);
        constructConsumer.WithReference(construct, q => q.QueueUrl, "ConstructQueueUrl");
        literal.WithEnvironment("QUEUE_URL", resolvedOutput);

        var constructOutputKey = construct.GetOutput("ConstructQueueUrl", q => q.QueueUrl).Name;
        SetOutputs(stack.Resource, ("QueueUrl", resolvedOutput), (constructOutputKey, resolvedOutput));

        using var processHooks = new CdkProcessHooksScope();
        await using var app = await StartAsync(builder, localStack);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        foreach (var consumer in new[] { wholeStack.Resource, outputConsumer.Resource, constructConsumer.Resource })
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, consumer, KnownNetworkIdentifiers.DefaultAspireContainerNetwork, timeout.Token);
            await Assert.That(consumer.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue()
                .Because($"'{consumer.Name}' consumes AWS resources from the shared stack.");
            await Assert.That(StyleOf(variables)).IsEqualTo(AwsConnectionStyle.AwsSdk);
            await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
        }

        foreach (var bystander in new[] { waiter.Resource, literal.Resource })
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, bystander, KnownNetworkIdentifiers.DefaultAspireContainerNetwork, timeout.Token);
            await Assert.That(bystander.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse()
                .Because($"'{bystander.Name}' does not reference the stack or its outputs.");
            var expectedCallbacks = ReferenceEquals(bystander, literal.Resource) ? 2 : 1;
            await Assert.That(bystander.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(expectedCallbacks);
            await Assert.That(variables.Keys.Where(key => key.StartsWith("AWS_", StringComparison.Ordinal)
                || key.StartsWith("AWS__", StringComparison.Ordinal)
                || key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEmpty();
        }

        var waiterWaits = waiter.Resource.Annotations.OfType<WaitAnnotation>().ToArray();
        await Assert.That(waiterWaits).HasSingleItem();
        await Assert.That(waiterWaits[0].Resource).IsSameReferenceAs(stack.Resource);
        var literalVariables = await AutoWireTestHost.EvaluateAsync(builder, literal.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork, timeout.Token);
        await Assert.That(literalVariables["QUEUE_URL"]).IsEqualTo(resolvedOutput);
        await Assert.That(outputConsumer.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        await Assert.That(constructConsumer.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
    }

    [Test]
    public async Task Construct_Reference_Alone_AutoWires_Only_The_Targeted_Container()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var construct = Substitute.For<IConstructResource>();
        ResourceAnnotationCollection constructAnnotations = [];
        construct.Name.Returns("queue-construct");
        construct.Annotations.Returns(constructAnnotations);
        var annotationType = typeof(IAWSResource).Assembly.GetType(AwsUpstreamTypes.ConstructReferenceAnnotation, throwOnError: true)!;
        constructAnnotations.Add((IResourceAnnotation)Activator.CreateInstance(
            annotationType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: ["construct-consumer", "QueueUrl"],
            culture: null)!);
        var constructBuilder = builder.AddResource(construct);
        var targeted = builder.AddContainer("construct-consumer", "unused-test-image");
        var prefixSibling = builder.AddContainer("construct", "unused-test-image");
        var waiter = builder.AddContainer("waiter", "unused-test-image").WaitFor(constructBuilder);

        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, targeted.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        await Assert.That(targeted.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue();
        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
        await Assert.That(prefixSibling.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
        await Assert.That(waiter.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Prebuilt_Containers_Sharing_An_Imported_Stack_AutoWire_Only_Actual_Consumers(bool containersBeforeStack)
    {
        const string resolvedOutput = "http://localstack.dev.internal:4566/000000000000/imported-queue";
        var builder = AwsBridgeTests.CreateRunBuilder();
        IResourceBuilder<LocalStackResource> localStack;
        IResourceBuilder<ICloudFormationStackResource> imported;
        IResourceBuilder<ContainerResource> waiter;
        IResourceBuilder<ContainerResource> wholeStack;
        IResourceBuilder<ContainerResource> outputConsumer;
        IResourceBuilder<ContainerResource> literal;

        if (containersBeforeStack)
        {
            waiter = builder.AddContainer("waiter", "unused-test-image");
            wholeStack = builder.AddContainer("whole-stack", "unused-test-image");
            outputConsumer = builder.AddContainer("output-consumer", "unused-test-image");
            literal = builder.AddContainer("literal", "unused-test-image");
            imported = builder.AddAWSCloudFormationStack("imported-stack", "existing-stack");
            localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        }
        else
        {
            localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
            imported = builder.AddAWSCloudFormationStack("imported-stack", "existing-stack");
            waiter = builder.AddContainer("waiter", "unused-test-image");
            wholeStack = builder.AddContainer("whole-stack", "unused-test-image");
            outputConsumer = builder.AddContainer("output-consumer", "unused-test-image");
            literal = builder.AddContainer("literal", "unused-test-image");
        }

        waiter.WaitFor(imported);
        wholeStack.WithReference(imported);
        outputConsumer.WithEnvironment("QUEUE_URL", imported.GetOutput("QueueUrl"));
        literal.WithEnvironment("QUEUE_URL", resolvedOutput);
        SetOutputs(imported.Resource, ("QueueUrl", resolvedOutput));

        await using var app = await StartAsync(builder, localStack);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        foreach (var consumer in new[] { wholeStack.Resource, outputConsumer.Resource })
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, consumer, KnownNetworkIdentifiers.DefaultAspireContainerNetwork, timeout.Token);
            await Assert.That(consumer.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue()
                .Because($"'{consumer.Name}' consumes the imported stack.");
            await Assert.That(StyleOf(variables)).IsEqualTo(AwsConnectionStyle.AwsSdk);
            await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
        }

        foreach (var bystander in new[] { waiter.Resource, literal.Resource })
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, bystander, KnownNetworkIdentifiers.DefaultAspireContainerNetwork, timeout.Token);
            await Assert.That(bystander.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse()
                .Because($"'{bystander.Name}' does not consume the imported stack.");
            var expectedCallbacks = ReferenceEquals(bystander, literal.Resource) ? 2 : 1;
            await Assert.That(bystander.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(expectedCallbacks);
            await Assert.That(variables.Keys.Where(key => key.StartsWith("AWS_", StringComparison.Ordinal)
                || key.StartsWith("AWS__", StringComparison.Ordinal)
                || key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEmpty();
        }
    }

    [Test]
    public async Task Repeated_Enabled_Emulator_Reference_On_Container_Adds_One_Wait_And_One_Edge()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var container = builder.AddContainer("consumer", "unused-test-image")
            .WithReference(localStack)
            .WithReference(localStack)
            .WithReference(localStack);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
        await Assert.That(container.Resource.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).HasSingleItem();
        await Assert.That(container.Resource.Annotations.OfType<WaitAnnotation>()
            .Count(wait => ReferenceEquals(wait.Resource, localStack.Resource))).IsEqualTo(1);
        await Assert.That(container.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Count(relationship => ReferenceEquals(relationship.Resource, localStack.Resource)
                && string.Equals(relationship.Type, "Reference", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(container.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Count(relationship => ReferenceEquals(relationship.Resource, localStack.Resource)
                && string.Equals(relationship.Type, "WaitFor", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task Disabled_Emulator_Reference_On_Container_Adds_No_Wait_Edge_Or_Settings()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var disabled = builder.AddLocalStack("disabled", options => options.WithEnabled(false));
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(disabled);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        await Assert.That(variables).IsEmpty();
        await Assert.That(container.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
        await Assert.That(container.Resource.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).IsEmpty();
        await Assert.That(container.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        await Assert.That(container.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()).IsEmpty();
    }

    private static AwsConnectionStyle StyleOf(IReadOnlyDictionary<string, string> variables)
    {
        if (variables["LocalStack__UseLocalStack"] == "True")
        {
            return AwsConnectionStyle.LocalStackClient;
        }

        return variables.ContainsKey("AWS_ENDPOINT_URL") ? AwsConnectionStyle.AwsSdk : AwsConnectionStyle.Contained;
    }

    private static async Task<DistributedApplication> StartAsync(IDistributedApplicationBuilder builder, IResourceBuilder<LocalStackResource> localStack)
    {
        var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        return app;
    }

    /// <summary>Stands in for a .NET program that Aspire runs as an executable, such as a file-based C# app.</summary>
    private sealed class DotnetProgramExecutable(string name) : ExecutableResource(name, "dotnet", "."), IDotnetProgramResource;

    private static void SetOutputs(ICloudFormationResource resource, params (string Key, string Value)[] entries)
    {
        var outputs = entries.Select(entry => new Output { OutputKey = entry.Key, OutputValue = entry.Value }).ToList();
        var property = resource.GetType().GetProperty(nameof(ICloudFormationResource.Outputs))
            ?? throw new System.InvalidOperationException($"Resource '{resource.Name}' has no Outputs property.");
        property.SetValue(resource, outputs);
    }

    private sealed class TestQueueStack : CdkStack
    {
        internal TestQueueStack(Construct scope, string id)
            : base(scope, id)
        {
            Queue = new Queue(this, "Queue");
        }

        internal Queue Queue { get; }
    }
}
