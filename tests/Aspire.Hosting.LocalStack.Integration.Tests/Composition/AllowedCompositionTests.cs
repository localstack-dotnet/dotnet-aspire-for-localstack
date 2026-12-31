using System.Collections.Concurrent;
using System.IO.Compression;
using Amazon.CDK.AWS.Lambda;
using Amazon.CloudFormation;
using Amazon.Runtime;
using Aspire.Hosting.AWS;
using Aspire.Hosting.AWS.Lambda;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using LocalStack.Lambda.AppHost;
using LocalStack.Provisioning.CDK.AppHost;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using InvalidOperationException = System.InvalidOperationException;

namespace Aspire.Hosting.LocalStack.Integration.Tests.Composition;

[NotInParallel(TestLocks.Emulators)]
public sealed class AllowedCompositionTests
{
    [Test]
    [Timeout(600_000)]
    [ClassDataSource<LocalStackLambdaFixture>(Shared = SharedType.PerTestSession)]
    [ClassDataSource<FlociLambdaFixture>(Shared = SharedType.PerTestSession)]
    public async Task Emulator_With_Aws_Local_Tools_Routes_Both_Sides(LambdaPlaygroundFixture fixture, CancellationToken cancellationToken)
    {
        var model = fixture.App.Services.GetRequiredService<DistributedApplicationModel>();
        var resources = model.Resources.ToList();
        await AssertBootstrapPrecedesStackAsync(fixture.App, resources, "CDKBootstrap", "custom", cancellationToken);

        var endpoint = fixture.EmulatorEndpoint.TrimEnd('/');
        var defaults = new LocalStackHostingOptions();

        var lambdaNames = new[] { "UrlShortenerLambda", "RedirectorLambda", "QrStatusLambda", "AnalyzerLambda", "QrCodeGeneratorLambda" };
        foreach (var lambdaName in lambdaNames)
        {
            var lambda = resources.Single(resource => string.Equals(resource.Name, lambdaName, StringComparison.Ordinal));
            var environment = await ProbeScenario.GetStartedEnvironmentAsync(fixture.App, lambda, cancellationToken);
            await Assert.That(environment["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpoint);
            await Assert.That(environment["AWS_REGION"]).IsEqualTo(fixture.RegionName);
            await Assert.That(environment["AWS_ACCESS_KEY_ID"]).IsEqualTo(defaults.AccessKeyId);
        }

        var frontend = resources.Single(resource => string.Equals(resource.Name, "Frontend", StringComparison.Ordinal));
        await AssertFrontendUsesStackInEmulatorAsync(fixture.App, frontend, "custom", "AnalyticsQueueUrl", fixture.RegionName, cancellationToken);

        await AssertLocalToolsHaveNoEndpointAsync(fixture.App, resources, defaults.AccessKeyId, defaults.SecretAccessKey, fixture.RegionName, cancellationToken);
        await AssertPollersTargetEmulatorAsync(fixture.App, resources, endpoint, fixture.RegionName, defaults.AccessKeyId, cancellationToken);
    }

    [Test]
    [Timeout(600_000)]
    [ClassDataSource<LocalStackCdkFixture>(Shared = SharedType.PerTestSession)]
    [ClassDataSource<FlociCdkFixture>(Shared = SharedType.PerTestSession)]
    public async Task Cdk_Playground_Provisions_Bootstrap_Before_Stack_And_Routes_Frontend(CdkPlaygroundFixture fixture, CancellationToken cancellationToken)
    {
        var model = fixture.App.Services.GetRequiredService<DistributedApplicationModel>();
        var resources = model.Resources.ToList();
        await AssertBootstrapPrecedesStackAsync(fixture.App, resources, "CDKBootstrap", "custom", cancellationToken);
        await AssertNoAwsConsoleLinkAsync(fixture.App, ["custom", "CDKBootstrap"], cancellationToken);

        var frontend = resources.Single(resource => string.Equals(resource.Name, "Frontend", StringComparison.Ordinal));
        await AssertFrontendUsesStackInEmulatorAsync(fixture.App, frontend, "custom", "ChatMessagesQueueUrl", fixture.RegionName, cancellationToken);
    }

    [Test]
    [Timeout(300_000)]
    [Arguments(ProbeScenario.LocalStackName)]
    [Arguments(ProbeScenario.FlociName)]
    public async Task CloudFormation_Playground_Provisions_And_Routes_Frontend(string emulatorName, CancellationToken cancellationToken)
    {
        var region = RegionEndpoint.USWest2.SystemName;
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.LocalStack_Provisioning_CloudFormation_AppHost>(
                runtime.CreateSampleArguments(emulatorName), cancellationToken);
        await using var app = await builder.BuildAsync(cancellationToken);
        await ProbeScenario.StartAndRecordImageAsync(app, "allowed-composition-cf", cancellationToken);

        var notifications = app.ResourceNotifications;
        await notifications.WaitForResourceHealthyAsync(emulatorName, cancellationToken);
        await notifications.WaitForResourceAsync("AspireSampleDevResources", KnownResourceStates.Running, cancellationToken);
        await notifications.WaitForResourceHealthyAsync("Frontend", cancellationToken);

        var endpoint = app.GetEndpoint(emulatorName, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var frontend = model.Resources.Single(resource => string.Equals(resource.Name, "Frontend", StringComparison.Ordinal));
        await AssertFrontendUsesStackInEmulatorAsync(app, frontend, "AspireSampleDevResources", "ChatMessagesQueueUrl", region, cancellationToken);

        using var http = app.CreateHttpClient("Frontend", "http");
        using var response = await http.GetAsync(new Uri("/", UriKind.Relative), cancellationToken);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var page = await response.Content.ReadAsStringAsync(cancellationToken);
        await Assert.That(page).Contains("Provisioning");

        // The app answers OK only when its own client finds the table that the template created.
        using var table = await http.GetAsync(new Uri("/healthcheck/dynamodb", UriKind.Relative), cancellationToken);
        await Assert.That(table.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    [Timeout(300_000)]
    [Arguments(ProbeScenario.LocalStackName)]
    [Arguments(ProbeScenario.FlociName)]
    public async Task Cdk_Playground_Stack_Before_Emulator_Provisions(string emulatorName, CancellationToken cancellationToken)
    {
        var region = RegionEndpoint.USWest2.SystemName;
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.GetBySystemName(region)).WithSdkValidation(false);
        var stack = builder.AddAWSCDKStack("custom", scope => new CustomStack(scope, "Aspire-custom-reverse"))
            .WithReference(awsConfig);
        stack.AddOutput("ChatMessagesQueueUrl", s => s.ChatMessagesQueue.QueueUrl);
        var code = Directory.CreateTempSubdirectory("cdk-function-");
        await File.WriteAllTextAsync(Path.Combine(code.FullName, "index.js"), "exports.handler = async () => 'from a file';", cancellationToken);
        var archive = code.FullName + ".zip";
        await ZipFile.CreateFromDirectoryAsync(code.FullName, archive, cancellationToken);
        stack.AddConstruct("function", scope => new Function(scope, "Function",
            new FunctionProps { FunctionName = "from-a-file", Runtime = Runtime.NODEJS_22_X, Handler = "index.handler", Code = Code.FromAsset(archive) }));
        File.Delete(archive);
        code.Delete(recursive: true);
        var frontend = builder.AddProbeProject("frontend").WithReference(stack);
        AddEmulatorLast(runtime, builder, emulatorName, region, awsConfig);
        builder.Resources.OfType<LocalStackResource>().ToList().ForEach(resource => builder.CreateResourceBuilder(resource).WithDockerSocket());

        await using var app = await builder.BuildAsync(cancellationToken);
        await ProbeScenario.StartAndRecordImageAsync(app, "allowed-composition-cdk-reverse", cancellationToken);

        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        await AssertBootstrapPrecedesStackAsync(app, [.. model.Resources], "CDKBootstrap", "custom", cancellationToken);

        var endpoint = app.GetEndpoint(emulatorName, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        await AssertFrontendUsesStackInEmulatorAsync(app, frontend.Resource, "custom", "ChatMessagesQueueUrl", region, cancellationToken);

        // Floci has no Docker socket here: with it, the CDK bootstrap leaves a container behind. Its stack needs the file too.
        if (emulatorName is ProbeScenario.LocalStackName)
        {
            using var client = app.CreateHttpClient(emulatorName, "http");
            var answer = await EmulatorRequest.SendAsync(client, EmulatorRequest.Post(new AwsEmulatorIdentity(region, "test", "test", SessionToken: null), "lambda",
                "/2015-03-31/functions/from-a-file/invocations", "{}", "application/json"), cancellationToken);
            await Assert.That(answer).IsEqualTo("\"from a file\"");
        }
    }

    [Test]
    [Timeout(300_000)]
    public async Task CloudFormation_Playground_Template_Before_Emulator_Provisions(CancellationToken cancellationToken)
    {
        var region = RegionEndpoint.USWest2.SystemName;
        var templatePath = Path.Combine(AppContext.BaseDirectory, "app-resources.template");
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.GetBySystemName(region)).WithSdkValidation(false);
        var stack = builder.AddAWSCloudFormationTemplate("AspireSampleDevResources", templatePath)
            .WithParameter("DefaultVisibilityTimeout", "30")
            .WithReference(awsConfig);
        var frontend = builder.AddProbeProject("frontend").WithReference(stack);
        AddEmulatorLast(runtime, builder, ProbeScenario.LocalStackName, region, awsConfig);

        await using var app = await builder.BuildAsync(cancellationToken);
        await ProbeScenario.StartAndRecordImageAsync(app, "allowed-composition-cf-reverse", cancellationToken);

        await app.ResourceNotifications.WaitForResourceHealthyAsync(ProbeScenario.LocalStackName, cancellationToken);
        await app.ResourceNotifications.WaitForResourceAsync("AspireSampleDevResources", KnownResourceStates.Running, cancellationToken);

        var endpoint = app.GetEndpoint(ProbeScenario.LocalStackName, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        await AssertFrontendUsesStackInEmulatorAsync(app, frontend.Resource, "AspireSampleDevResources", "ChatMessagesQueueUrl", region, cancellationToken);
    }

    [Test]
    [Timeout(600_000)]
    public async Task Lambda_Playground_Stack_And_Tools_Before_Emulator_Route_Both_Sides(CancellationToken cancellationToken)
    {
        var region = RegionEndpoint.USEast1.SystemName;
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.GetBySystemName(region)).WithSdkValidation(false);
        var stack = builder.AddAWSCDKStack("custom", scope => new UrlShortenerStack(scope, "aspire-url-shortener-reverse"))
            .WithReference(awsConfig);
        stack.AddOutput("AnalyticsQueueUrl", s => s.AnalyticsQueue.QueueUrl);
        stack.AddOutput("UrlsTableName", s => s.UrlsTable.TableName);

        var analyzer = builder.AddAWSLambdaFunction<Projects.LocalStack_Lambda_Analyzer>(
                name: "AnalyzerLambda",
                lambdaHandler: "LocalStack.Lambda.Analyzer::LocalStack.Lambda.Analyzer.Function::FunctionHandler")
            .WithSQSEventSource(stack.GetOutput("AnalyticsQueueUrl"))
            .WithReference(stack);
        var apiGateway = builder.AddAWSAPIGatewayEmulator("APIGatewayEmulator", APIGatewayType.HttpV2)
            .WithReference(analyzer, Method.Post, "/analyze");
        var frontend = builder.AddProbeProject("frontend")
            .WithReference(stack)
            .WithEnvironment("ApiGateway__BaseUrl", apiGateway.GetEndpoint("http"));
        AddEmulatorLast(runtime, builder, ProbeScenario.LocalStackName, region, awsConfig);

        // Aspire writes the wrappers when it starts, so the function has to be in the model by now.
        var wrappers = new LambdaWrappers(builder.Resources, Path.GetTempPath());
        try
        {
            await using var app = await builder.BuildAsync(cancellationToken);
            await ProbeScenario.StartAndRecordImageAsync(app, "allowed-composition-lambda-reverse", cancellationToken);

            var model = app.Services.GetRequiredService<DistributedApplicationModel>();
            var resources = model.Resources.ToList();
            await AssertBootstrapPrecedesStackAsync(app, resources, "CDKBootstrap", "custom", cancellationToken);

            var endpoint = app.GetEndpoint(ProbeScenario.LocalStackName, "http");
            using var egress = EmulatorEgressGuard.Allow(endpoint);
            var endpointUrl = endpoint.ToString().TrimEnd('/');

            var analyzerEnv = await ProbeScenario.GetStartedEnvironmentAsync(app, analyzer.Resource, cancellationToken);
            await Assert.That(analyzerEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpointUrl);
            await Assert.That(analyzerEnv["AWS_REGION"]).IsEqualTo(region);

            await AssertFrontendUsesStackInEmulatorAsync(app, frontend.Resource, "custom", "AnalyticsQueueUrl", region, cancellationToken);

            await AssertLocalToolsHaveNoEndpointAsync(app, resources, "test", "test", region, cancellationToken);
            await AssertPollersTargetEmulatorAsync(app, resources, endpointUrl, region, "test", cancellationToken);
        }
        finally
        {
            wrappers.Delete();
        }
    }

    [Test]
    [Timeout(120_000)]
    public async Task Disabled_Emulator_Starts_No_Container_And_Logs_Once(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("allowed-disabled-");
        try
        {
            var templatePath = Path.Combine(directory.FullName, "empty.json");
            await File.WriteAllTextAsync(templatePath, """{"Resources":{"Marker":{"Type":"AWS::SQS::Queue"}}}""", cancellationToken);

            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
            var sources = builder.Configuration.Sources;
            for (var index = sources.Count - 1; index >= 0; index--)
            {
                if (sources[index] is EnvironmentVariablesConfigurationSource)
                {
                    sources.RemoveAt(index);
                }
            }

            builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = "false";
            using var logs = new RecordingLoggerProvider();
            builder.Services.AddLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Information);
                logging.AddProvider(logs);
            });

            var localStack = builder.AddLocalStack("localstack");
            await Assert.That(localStack.Resource.IsEnabled).IsFalse();

            var template = builder.AddAWSCloudFormationTemplate("template", templatePath);
            using var inner = new AmazonCloudFormationClient(new BasicAWSCredentials("test", "test"), new AmazonCloudFormationConfig
            {
                ServiceURL = "http://127.0.0.1:1",
                AuthenticationRegion = "us-east-1",
                MaxErrorRetry = 0,
            });
            var (client, recorder) = ReadOnlyCloudFormationRecorder.Wrap(inner);
            var imported = builder.AddAWSCloudFormationStack("imported", "existing-stack");
            imported.Resource.CloudFormationClient = client;

            var starting = new ConcurrentQueue<string>();
            builder.Eventing.Subscribe<BeforeResourceStartedEvent>((evt, _) =>
            {
                starting.Enqueue(evt.Resource.Name);
                return Task.CompletedTask;
            });

            var stopAfterBeforeStart = new InvalidOperationException("Stopped after BeforeStart verification.");
            builder.Eventing.Subscribe<BeforeStartEvent>((_, _) => throw stopAfterBeforeStart);

            await using var app = await builder.BuildAsync(cancellationToken);
            var thrown = await Assert.That(() => app.StartAsync(cancellationToken)).ThrowsExactly<InvalidOperationException>();
            await Assert.That(thrown).IsSameReferenceAs(stopAfterBeforeStart);

            var model = app.Services.GetRequiredService<DistributedApplicationModel>();
            await Assert.That(model.Resources.OfType<LocalStackResource>()).IsEmpty();
            await Assert.That(template.Resource.CloudFormationClient).IsNull();
            await Assert.That(imported.Resource.CloudFormationClient).IsSameReferenceAs(client);
            await Assert.That(recorder.Operations).IsEmpty();
            await Assert.That(starting).IsEmpty();

            var disabledLines = logs.Messages
                .Where(line => line.Contains("AWS cloud emulator 'localstack' is disabled", StringComparison.Ordinal))
                .ToArray();
            await Assert.That(disabledLines).HasSingleItem();
            await Assert.That(disabledLines[0]).Contains("Aspire:Hosting:LocalStack:Enabled=false")
                .And.Contains("AWS resources use the configured AWS account");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Declares the emulator after everything that needs it, for the scenarios that prove that the order does not matter.</summary>
    private static void AddEmulatorLast(RuntimeTestConfiguration runtime, IDistributedApplicationBuilder builder, string emulatorName,
        string region, IAWSSDKConfig awsConfig)
    {
        if (string.Equals(emulatorName, ProbeScenario.FlociName, StringComparison.Ordinal))
        {
            builder.AddFlociForAws(emulatorName).WithReference(awsConfig);
            return;
        }

        runtime.ConfigureContainer(builder.AddLocalStack(emulatorName,
                options => options.WithEnabled(true).WithRegion(region).WithCredentials("test", "test")))
            .WithReference(awsConfig);
    }

    private static async Task AssertBootstrapPrecedesStackAsync(
        DistributedApplication app, List<IResource> resources, string bootstrapName, string stackName, CancellationToken cancellationToken)
    {
        var bootstrapIndex = resources.FindIndex(resource => string.Equals(resource.Name, bootstrapName, StringComparison.Ordinal));
        var stackIndex = resources.FindIndex(resource => string.Equals(resource.Name, stackName, StringComparison.Ordinal));
        await Assert.That(bootstrapIndex).IsGreaterThanOrEqualTo(0);
        await Assert.That(stackIndex).IsGreaterThan(bootstrapIndex);

        await app.ResourceNotifications.WaitForResourceAsync(bootstrapName, KnownResourceStates.Running, cancellationToken);
        await app.ResourceNotifications.WaitForResourceAsync(stackName, KnownResourceStates.Running, cancellationToken);
    }

    /// <summary>Checks that the dashboard links none of the running stacks to the console of a real AWS account.</summary>
    private static async Task AssertNoAwsConsoleLinkAsync(
        DistributedApplication app, IReadOnlyList<string> stackResourceNames, CancellationToken cancellationToken)
    {
        foreach (var name in stackResourceNames)
        {
            var resource = await app.ResourceNotifications.WaitForResourceAsync(name,
                update => update.Snapshot.State?.Text == KnownResourceStates.Running, cancellationToken);
            var urls = resource.Snapshot.Urls.Select(url => url.Url).ToArray();

            await Assert.That(urls.Any(url => url.Contains("console.aws.amazon.com", StringComparison.OrdinalIgnoreCase))).IsFalse()
                .Because($"Resource '{name}' must not link to the real AWS console: {string.Join(' ', urls)}");
        }
    }

    /// <summary>
    /// Checks that a .NET app gets the address and region of the emulator in the standard AWS settings, that its
    /// LocalStack.Client is switched on, and that it gets the queue URL of its stack. The emulator has to know that queue.
    /// </summary>
    private static async Task AssertFrontendUsesStackInEmulatorAsync(DistributedApplication app, IResource frontend,
        string stackName, string queueOutput, string region, CancellationToken cancellationToken)
    {
        var emulator = ProbeScenario.GetEmulatorEndpoint(app).ToString();
        var environment = await ProbeScenario.GetStartedEnvironmentAsync(app, frontend, cancellationToken);
        await Assert.That(environment["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(environment["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(emulator.TrimEnd('/'));
        await Assert.That(environment["AWS_REGION"]).IsEqualTo(region);

        var outputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(app.ResourceNotifications, stackName, cancellationToken);
        var queueUrl = outputs.GetOutput(queueOutput) ?? throw new InvalidOperationException($"{queueOutput} output not found.");
        await Assert.That(environment[$"AWS__Resources__{queueOutput}"]).IsEqualTo(queueUrl);
        using var sqs = LocalStackTestHelpers.CreateSqsClient(emulator, region);
        var attributes = await sqs.GetQueueAttributesAsync(queueUrl, ["QueueArn"], cancellationToken);
        await Assert.That(attributes.Attributes).ContainsKey("QueueArn");
    }

    private static async Task AssertLocalToolsHaveNoEndpointAsync(
        DistributedApplication app, List<IResource> resources, string accessKeyId, string secretAccessKey, string region,
        CancellationToken cancellationToken)
    {
        var tools = resources.Where(resource => resource is LambdaEmulatorResource or APIGatewayEmulatorResource).ToArray();
        await Assert.That(tools.Length).IsEqualTo(2);
        foreach (var tool in tools)
        {
            var environment = await ProbeScenario.GetStartedEnvironmentAsync(app, tool, cancellationToken);
            await Assert.That(environment.Keys.Where(key => key.StartsWith("AWS_ENDPOINT_URL", StringComparison.Ordinal))).IsEmpty()
                .Because($"'{tool.Name}' must not receive an endpoint.");
            await Assert.That(environment.Keys.Where(key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEmpty();
            await Assert.That(environment["AWS_ACCESS_KEY_ID"]).IsEqualTo(accessKeyId);
            await Assert.That(environment["AWS_SECRET_ACCESS_KEY"]).IsEqualTo(secretAccessKey);
            await Assert.That(environment["AWS_REGION"]).IsEqualTo(region);
            await Assert.That(environment["AWS_EC2_METADATA_DISABLED"]).IsEqualTo("true");
            await Assert.That(environment["AWS_PROFILE"]).IsEqualTo("default");
            await Assert.That(environment["AWS__Profile"]).IsEmpty();
        }
    }

    private static async Task AssertPollersTargetEmulatorAsync(
        DistributedApplication app, List<IResource> resources, string endpointUrl, string region, string accessKeyId, CancellationToken cancellationToken)
    {
        var pollers = resources.Where(resource =>
            AwsUpstreamTypes.Is(resource, AwsUpstreamTypes.SqsEventSourceResource)
            || AwsUpstreamTypes.Is(resource, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource)).ToArray();
        await Assert.That(pollers).IsNotEmpty();
        foreach (var poller in pollers)
        {
            var environment = await ProbeScenario.GetStartedEnvironmentAsync(app, poller, cancellationToken);
            await Assert.That(environment["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpointUrl);
            await Assert.That(environment["AWS_DEFAULT_REGION"]).IsEqualTo(region);
            await Assert.That(environment["AWS_ACCESS_KEY_ID"]).IsEqualTo(accessKeyId);

            if (AwsUpstreamTypes.Is(poller, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource))
            {
                await Assert.That(environment["AWS_ENDPOINT_URL_DYNAMODB"].TrimEnd('/')).IsEqualTo(endpointUrl);
                await Assert.That(environment["AWS_ENDPOINT_URL_DYNAMODB_STREAMS"].TrimEnd('/')).IsEqualTo(endpointUrl);
            }
        }
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        internal ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new RecordingLogger(Messages);

        public void Dispose()
        {
        }

        private sealed class RecordingLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    messages.Enqueue(formatter(state, exception));
                }
            }
        }
    }
}
