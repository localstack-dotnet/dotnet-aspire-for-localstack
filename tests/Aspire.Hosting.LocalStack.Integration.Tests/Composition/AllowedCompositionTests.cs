using System.Collections.Concurrent;
using Amazon.CloudFormation;
using Amazon.Runtime;
using Aspire.Hosting.AWS.Lambda;
using Aspire.Hosting.LocalStack.Aws;
using LocalStack.Lambda.AppHost;
using LocalStack.Provisioning.CDK.AppHost;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using InvalidOperationException = System.InvalidOperationException;

namespace Aspire.Hosting.LocalStack.Integration.Tests.Composition;

[NotInParallel("IntegrationTests")]
public sealed class AllowedCompositionTests
{
    [Test]
    [Timeout(600_000)]
    [ClassDataSource<LocalStackLambdaFixture>(Shared = SharedType.PerTestSession)]
    public async Task LocalStack_With_Aws_Local_Tools_Routes_Both_Sides(LocalStackLambdaFixture fixture, CancellationToken cancellationToken)
    {
        var model = fixture.App.Services.GetRequiredService<DistributedApplicationModel>();
        var resources = model.Resources.ToList();
        await AssertBootstrapPrecedesStackAsync(fixture.App, resources, "CDKBootstrap", "custom", cancellationToken);

        var endpoint = fixture.App.GetEndpoint("localstack", "http").ToString().TrimEnd('/');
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
        var frontendEnv = await ProbeScenario.GetStartedEnvironmentAsync(fixture.App, frontend, cancellationToken);
        await Assert.That(frontendEnv["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(frontendEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpoint);
        await Assert.That(frontendEnv["AWS_REGION"]).IsEqualTo(fixture.RegionName);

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
        await LocalStackTestHelpers.AssertNoAwsConsoleLinkAsync(fixture.App, ["custom", "CDKBootstrap"], cancellationToken);

        var endpoint = ProbeScenario.GetEmulatorEndpoint(fixture.App).ToString().TrimEnd('/');
        var frontend = resources.Single(resource => string.Equals(resource.Name, "Frontend", StringComparison.Ordinal));
        var frontendEnv = await ProbeScenario.GetStartedEnvironmentAsync(fixture.App, frontend, cancellationToken);
        await Assert.That(frontendEnv["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(frontendEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpoint);
        await Assert.That(frontendEnv["AWS_REGION"]).IsEqualTo(fixture.RegionName);

        var queueUrl = fixture.StackOutputs.GetOutput("ChatMessagesQueueUrl")
            ?? throw new InvalidOperationException("ChatMessagesQueueUrl output not found.");
        await Assert.That(frontendEnv["AWS__Resources__ChatMessagesQueueUrl"]).IsEqualTo(queueUrl);
        using var sqs = LocalStackTestHelpers.CreateSqsClient(endpoint, fixture.RegionName);
        var attributes = await sqs.GetQueueAttributesAsync(queueUrl, ["QueueArn"], cancellationToken);
        await Assert.That(attributes.Attributes).ContainsKey("QueueArn");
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
                runtime.CreateSampleArguments(emulatorName, region), cancellationToken);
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
        var frontendEnv = await ProbeScenario.GetStartedEnvironmentAsync(app, frontend, cancellationToken);
        await Assert.That(frontendEnv["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(frontendEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpoint.ToString().TrimEnd('/'));
        await Assert.That(frontendEnv["AWS_REGION"]).IsEqualTo(region);

        using var http = app.CreateHttpClient("Frontend", "http");
        using var response = await http.GetAsync(new Uri("/", UriKind.Relative), cancellationToken);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await response.Content.ReadAsStringAsync(cancellationToken)).Contains("Provisioning");

        // The app answers OK only when its own client finds the table that the template created.
        using var table = await http.GetAsync(new Uri("/healthcheck/dynamodb", UriKind.Relative), cancellationToken);
        await Assert.That(table.StatusCode).IsEqualTo(HttpStatusCode.OK);

        var outputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(notifications, "AspireSampleDevResources", cancellationToken);
        var queueUrl = outputs.GetOutput("ChatMessagesQueueUrl")
            ?? throw new InvalidOperationException("ChatMessagesQueueUrl output not found.");
        await Assert.That(frontendEnv["AWS__Resources__ChatMessagesQueueUrl"]).IsEqualTo(queueUrl);
        using var sqs = LocalStackTestHelpers.CreateSqsClient(endpoint.ToString(), region);
        var attributes = await sqs.GetQueueAttributesAsync(queueUrl, ["QueueArn"], cancellationToken);
        await Assert.That(attributes.Attributes).ContainsKey("QueueArn");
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
        var frontend = builder.AddProbeProject("frontend").WithReference(stack);
        if (string.Equals(emulatorName, ProbeScenario.FlociName, StringComparison.Ordinal))
        {
            builder.AddFlociForAws(emulatorName).WithReference(awsConfig);
        }
        else
        {
            runtime.ConfigureContainer(builder.AddLocalStack(emulatorName,
                    options => options.WithEnabled(true).WithRegion(region).WithCredentials("test", "test")))
                .WithReference(awsConfig);
        }

        await using var app = await builder.BuildAsync(cancellationToken);
        await ProbeScenario.StartAndRecordImageAsync(app, "allowed-composition-cdk-reverse", cancellationToken);

        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        await AssertBootstrapPrecedesStackAsync(app, [.. model.Resources], "CDKBootstrap", "custom", cancellationToken);

        var endpoint = app.GetEndpoint(emulatorName, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        var frontendEnv = await ProbeScenario.GetStartedEnvironmentAsync(app, frontend.Resource, cancellationToken);
        await Assert.That(frontendEnv["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(frontendEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpoint.ToString().TrimEnd('/'));
        await Assert.That(frontendEnv["AWS_REGION"]).IsEqualTo(region);

        var outputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(app.ResourceNotifications, "custom", cancellationToken);
        var queueUrl = outputs.GetOutput("ChatMessagesQueueUrl")
            ?? throw new InvalidOperationException("ChatMessagesQueueUrl output not found.");
        using var sqs = LocalStackTestHelpers.CreateSqsClient(endpoint.ToString(), region);
        var attributes = await sqs.GetQueueAttributesAsync(queueUrl, ["QueueArn"], cancellationToken);
        await Assert.That(attributes.Attributes).ContainsKey("QueueArn");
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
        var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack",
                options => options.WithEnabled(true).WithRegion(region).WithCredentials("test", "test")))
            .WithReference(awsConfig);

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        await runtime.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, "allowed-composition-cf-reverse", cancellationToken);

        await app.ResourceNotifications.WaitForResourceHealthyAsync(localStack.Resource.Name, cancellationToken);
        await app.ResourceNotifications.WaitForResourceAsync("AspireSampleDevResources", KnownResourceStates.Running, cancellationToken);

        var endpoint = app.GetEndpoint(localStack.Resource.Name, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        var frontendEnv = await ProbeScenario.GetStartedEnvironmentAsync(app, frontend.Resource, cancellationToken);
        await Assert.That(frontendEnv["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(frontendEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpoint.ToString().TrimEnd('/'));
        await Assert.That(frontendEnv["AWS_REGION"]).IsEqualTo(region);

        var outputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(app.ResourceNotifications, "AspireSampleDevResources", cancellationToken);
        var queueUrl = outputs.GetOutput("ChatMessagesQueueUrl")
            ?? throw new InvalidOperationException("ChatMessagesQueueUrl output not found.");
        using var sqs = LocalStackTestHelpers.CreateSqsClient(endpoint.ToString(), region);
        var attributes = await sqs.GetQueueAttributesAsync(queueUrl, ["QueueArn"], cancellationToken);
        await Assert.That(attributes.Attributes).ContainsKey("QueueArn");
    }

    [Test]
    [Timeout(600_000)]
    public async Task Lambda_Playground_Stack_And_Tools_Before_Emulator_Route_Both_Sides(CancellationToken cancellationToken)
    {
        var region = RegionEndpoint.USEast1.SystemName;
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var wrappers = new LambdaWrappers(builder.Resources, Path.GetTempPath());
        try
        {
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
            var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack",
                    options => options.WithEnabled(true).WithRegion(region).WithCredentials("test", "test")))
                .WithReference(awsConfig);

            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            await runtime.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, "allowed-composition-lambda-reverse", cancellationToken);

            var model = app.Services.GetRequiredService<DistributedApplicationModel>();
            var resources = model.Resources.ToList();
            await AssertBootstrapPrecedesStackAsync(app, resources, "CDKBootstrap", "custom", cancellationToken);

            var endpoint = app.GetEndpoint(localStack.Resource.Name, "http");
            using var egress = EmulatorEgressGuard.Allow(endpoint);
            var endpointUrl = endpoint.ToString().TrimEnd('/');

            var analyzerEnv = await ProbeScenario.GetStartedEnvironmentAsync(app, analyzer.Resource, cancellationToken);
            await Assert.That(analyzerEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpointUrl);
            await Assert.That(analyzerEnv["AWS_REGION"]).IsEqualTo(region);

            var frontendEnv = await ProbeScenario.GetStartedEnvironmentAsync(app, frontend.Resource, cancellationToken);
            await Assert.That(frontendEnv["LocalStack__UseLocalStack"]).IsEqualTo("True");
            await Assert.That(frontendEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(endpointUrl);
            await Assert.That(frontendEnv["AWS_REGION"]).IsEqualTo(region);

            await AssertLocalToolsHaveNoEndpointAsync(app, resources, "test", "test", region, cancellationToken);
            await AssertPollersTargetEmulatorAsync(app, resources, endpointUrl, region, "test", cancellationToken);

            var outputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(app.ResourceNotifications, "custom", cancellationToken);
            var queueUrl = outputs.GetOutput("AnalyticsQueueUrl")
                ?? throw new InvalidOperationException("AnalyticsQueueUrl output not found.");
            using var sqs = LocalStackTestHelpers.CreateSqsClient(endpoint.ToString(), region);
            var attributes = await sqs.GetQueueAttributesAsync(queueUrl, ["QueueArn"], cancellationToken);
            await Assert.That(attributes.Attributes).ContainsKey("QueueArn");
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
            await Assert.That(environment["AWS_PROFILE"]).IsEmpty();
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
