using System.Globalization;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>What each connection style writes, and the settings it refuses to run beside.</summary>
public class AwsConnectionSettingsTests
{
    private static readonly string[] ProfileKeys = ["AWS_PROFILE", "AWS__Profile"];
    private static readonly string HostUrl = $"http://{AutoWireTestHost.HostName}:{AutoWireTestHost.HostPort}";
    private static readonly string ContainerUrl = $"http://{AutoWireTestHost.ContainerAlias}:{AutoWireTestHost.ContainerPort}";
    private static readonly string HostPort = AutoWireTestHost.HostPort.ToString(CultureInfo.InvariantCulture);
    private static readonly string ContainerPort = AutoWireTestHost.ContainerPort.ToString(CultureInfo.InvariantCulture);

    [Test]
    public async Task Client_Style_Writes_The_Client_Settings_And_The_Identity_For_Each_Consumer_Network()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, "synthetic-session");
        var project = builder.AddResource(new ProjectResource("api"));
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack)
            .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
        await using var app = await StartAsync(builder, localStack);

        var host = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var contained = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(host).IsEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LocalStack__UseLocalStack"] = "True",
            ["LocalStack__Session__AwsAccessKeyId"] = "synthetic-id",
            ["LocalStack__Session__AwsAccessKey"] = "synthetic-key",
            ["LocalStack__Session__AwsSessionToken"] = "synthetic-session",
            ["LocalStack__Session__RegionName"] = "eu-central-1",
            ["LocalStack__Config__LocalStackHost"] = AutoWireTestHost.HostName,
            ["LocalStack__Config__UseSsl"] = "False",
            ["LocalStack__Config__EdgePort"] = HostPort,
            ["AWS_ENDPOINT_URL"] = HostUrl,
            ["AWS_IGNORE_CONFIGURED_ENDPOINT_URLS"] = "false",
            ["AWS_ACCESS_KEY_ID"] = "synthetic-id",
            ["AWS_SECRET_ACCESS_KEY"] = "synthetic-key",
            ["AWS_SESSION_TOKEN"] = "synthetic-session",
            ["AWS_REGION"] = "eu-central-1",
            ["AWS__Region"] = "eu-central-1",
            ["AWS_EC2_METADATA_DISABLED"] = "true",
            ["AWS_PROFILE"] = string.Empty,
            ["AWS__Profile"] = string.Empty,
        });
        await Assert.That(contained["LocalStack__Config__LocalStackHost"]).IsEqualTo(AutoWireTestHost.ContainerAlias);
        await Assert.That(contained["LocalStack__Config__EdgePort"]).IsEqualTo(ContainerPort);
        await Assert.That(contained["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
        string[] hostSpecific = ["LocalStack__Config__LocalStackHost", "LocalStack__Config__EdgePort", "AWS_ENDPOINT_URL", .. ProfileKeys];
        foreach (var key in host.Keys.Where(key => !hostSpecific.Contains(key, StringComparer.Ordinal)))
        {
            await Assert.That(contained[key]).IsEqualTo(host[key]);
        }
    }

    /// <summary>
    /// The identical-value contract. The LocalStack.Client style carries the standard AWS endpoint and region next to its
    /// own settings, and each pair names one emulator and one region: <c>AWS_ENDPOINT_URL</c> is the URL that
    /// <c>LocalStack__Config__LocalStackHost</c> and <c>__EdgePort</c> spell, and <c>AWS_REGION</c> is
    /// <c>LocalStack__Session__RegionName</c>, for each consumer in its own network.
    /// </summary>
    [Test]
    public async Task Client_Style_Endpoint_And_Region_Are_Identical_For_Host_And_Container_Consumers()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, "synthetic-session");
        var project = builder.AddResource(new ProjectResource("api"));
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack)
            .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
        await using var app = await StartAsync(builder, localStack);

        (IResource Resource, NetworkIdentifier Network, string EmulatorUrl)[] consumers =
        [
            (project.Resource, KnownNetworkIdentifiers.LocalhostNetwork, HostUrl),
            (container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork, ContainerUrl),
        ];
        foreach (var (resource, network, emulatorUrl) in consumers)
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, resource, network);

            var endpoint = variables["AWS_ENDPOINT_URL"];
            await Assert.That(endpoint).IsNotEmpty().Because($"'{resource.Name}' needs a standard endpoint.");
            await Assert.That(Uri.TryCreate(endpoint, UriKind.Absolute, out _)).IsTrue().Because($"'{resource.Name}' got AWS_ENDPOINT_URL={endpoint}.");
            await Assert.That(endpoint).IsEqualTo(emulatorUrl).Because($"'{resource.Name}' reaches the emulator through its own network.");
            await Assert.That(endpoint)
                .IsEqualTo($"http://{variables["LocalStack__Config__LocalStackHost"]}:{variables["LocalStack__Config__EdgePort"]}")
                .Because($"'{resource.Name}' must name the same emulator in both setting families.");
            await Assert.That(variables["AWS_REGION"]).IsEqualTo(variables["LocalStack__Session__RegionName"])
                .Because($"'{resource.Name}' must name the same region in both setting families.");
            await Assert.That(variables["AWS__Region"]).IsEqualTo(variables["LocalStack__Session__RegionName"]);
            await Assert.That(variables["AWS_REGION"]).IsEqualTo("eu-central-1");
        }
    }

    [Test]
    public async Task Client_Style_Keeps_An_Identical_User_S3_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var project = builder.AddResource(new ProjectResource("api")).WithEnvironment("AWS_ENDPOINT_URL_S3", HostUrl);
        var container = builder.AddContainer("consumer", "unused-test-image").WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient)
            .WithEnvironment("AWS_ENDPOINT_URL_S3", ContainerUrl);
        await using var app = await StartAsync(builder, localStack);

        (IResource Resource, NetworkIdentifier Network, string EmulatorUrl)[] consumers =
        [
            (project.Resource, KnownNetworkIdentifiers.LocalhostNetwork, HostUrl),
            (container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork, ContainerUrl),
        ];
        foreach (var (resource, network, emulatorUrl) in consumers)
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, resource, network);

            await Assert.That(variables["AWS_ENDPOINT_URL_S3"]).IsEqualTo(emulatorUrl).Because($"'{resource.Name}' keeps its own S3 endpoint.");
            await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(emulatorUrl).Because($"'{resource.Name}' also gets the global endpoint.");
        }
    }

    [Test]
    public async Task Client_Style_Uses_One_Region_Source()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        // The AWS SDK configuration reaches the region twice: as the emulator's fallback region, and as the settings that
        // the AWS integration writes into each workload that references it.
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(Amazon.RegionEndpoint.APEast1);
        var localStack = builder.AddLocalStack("localstack", options => options.WithRegion("eu-west-3")).WithReference(awsConfig).WithLegacyRuntime();
        var project = builder.AddResource(new ProjectResource("api")).WithReference(awsConfig);
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(awsConfig)
            .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
        await using var app = await StartAsync(builder, localStack);

        (IResource Resource, NetworkIdentifier Network)[] consumers =
        [
            (project.Resource, KnownNetworkIdentifiers.LocalhostNetwork),
            (container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork),
        ];
        foreach (var (resource, network) in consumers)
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, resource, network);

            // The LocalStack region wins over the referenced AWS SDK configuration's, and every key carries it.
            await Assert.That(variables["LocalStack__Session__RegionName"]).IsEqualTo("eu-west-3").Because($"'{resource.Name}'");
            await Assert.That(variables["AWS_REGION"]).IsEqualTo("eu-west-3").Because($"'{resource.Name}'");
            await Assert.That(variables["AWS__Region"]).IsEqualTo("eu-west-3").Because($"'{resource.Name}'");
        }
    }

    [Test]
    public async Task AwsSdk_Style_Writes_The_Endpoint_For_Each_Consumer_Network_And_Switches_The_Client_Off()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".");
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack);
        await using var app = await StartAsync(builder, localStack);

        var host = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var contained = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(host).IsEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LocalStack__UseLocalStack"] = "False",
            ["AWS_ENDPOINT_URL"] = HostUrl,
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
        await Assert.That(contained["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
        await Assert.That(contained).DoesNotContainKey("AWS_SESSION_TOKEN");
    }

    [Test]
    public async Task Contained_Style_Writes_The_Identity_Without_An_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, "synthetic-session");
        var project = builder.AddResource(new ProjectResource("api")).WithAwsConnectionStyle(AwsConnectionStyle.Contained);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).IsEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LocalStack__UseLocalStack"] = "False",
            ["AWS_IGNORE_CONFIGURED_ENDPOINT_URLS"] = "false",
            ["AWS_ACCESS_KEY_ID"] = "synthetic-id",
            ["AWS_SECRET_ACCESS_KEY"] = "synthetic-key",
            ["AWS_SESSION_TOKEN"] = "synthetic-session",
            ["AWS_PROFILE"] = string.Empty,
            ["AWS__Profile"] = string.Empty,
            ["AWS_REGION"] = "eu-central-1",
            ["AWS__Region"] = "eu-central-1",
            ["AWS_EC2_METADATA_DISABLED"] = "true",
        });
    }

    [Test]
    [Arguments(AwsConnectionStyle.LocalStackClient)]
    [Arguments(AwsConnectionStyle.AwsSdk)]
    [Arguments(AwsConnectionStyle.Contained)]
    public async Task Legacy_Ports_Key_Is_Never_Written(AwsConnectionStyle style)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(style);
        var container = builder.AddContainer("consumer", "unused-test-image").WithAwsConnectionStyle(style);
        await using var app = await StartAsync(builder, localStack);

        var host = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var contained = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(host).DoesNotContainKey("LocalStack__Config__UseLegacyPorts");
        await Assert.That(contained).DoesNotContainKey("LocalStack__Config__UseLegacyPorts");
    }

    [Test]
    public async Task Client_Style_Omits_The_Client_Session_Token_Without_A_Session_Token()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var project = builder.AddResource(new ProjectResource("api"))
            .WithEnvironment("LocalStack__Session__AwsSessionToken", "synthetic-earlier-session");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).DoesNotContainKey("LocalStack__Session__AwsSessionToken");
        await Assert.That(variables.Keys.Where(key => key.StartsWith("LocalStack__", StringComparison.Ordinal)))
            .IsEquivalentTo([
                "LocalStack__UseLocalStack",
                "LocalStack__Session__AwsAccessKeyId",
                "LocalStack__Session__AwsAccessKey",
                "LocalStack__Session__RegionName",
                "LocalStack__Config__LocalStackHost",
                "LocalStack__Config__UseSsl",
                "LocalStack__Config__EdgePort",
            ]);
    }

    [Test]
    public async Task Host_Process_Without_A_Session_Token_Blocks_An_Inherited_Token_And_A_Container_Gets_None()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var project = builder.AddResource(new ProjectResource("api"));
        var executable = builder.AddExecutable("worker", "not-run", ".");
        var tool = builder.AddResource(new AWS.Lambda.LambdaEmulatorResource("lambda-tool"));
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack);
        await using var app = await StartAsync(builder, localStack);

        foreach (var hostProcess in new IResource[] { project.Resource, executable.Resource, tool.Resource })
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, hostProcess, KnownNetworkIdentifiers.LocalhostNetwork);
            await Assert.That(variables["AWS_SESSION_TOKEN"]).IsEmpty().Because($"'{hostProcess.Name}' inherits the AppHost environment.");
        }

        var contained = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        await Assert.That(contained).DoesNotContainKey("AWS_SESSION_TOKEN");
    }

    [Test]
    public async Task AwsSdk_Style_Always_Writes_The_Identity_Region_Next_To_The_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(Amazon.RegionEndpoint.APEast1);
        var localStack = builder.AddLocalStack("localstack", options => options.WithRegion("eu-west-3")).WithLegacyRuntime();
        var executable = builder.AddExecutable("worker", "not-run", ".").WithReference(awsConfig);
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(awsConfig);
        await using var app = await StartAsync(builder, localStack);

        var host = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var contained = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        foreach (var variables in new[] { host, contained })
        {
            await Assert.That(variables).ContainsKey("AWS_ENDPOINT_URL");
            await Assert.That(variables["AWS_REGION"]).IsEqualTo("eu-west-3");
            await Assert.That(variables["AWS__Region"]).IsEqualTo("eu-west-3");
        }
    }

    [Test]
    public async Task Every_Endpoint_The_Package_Writes_Is_A_Non_Empty_Absolute_Url()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var workloads = new (IResource Resource, NetworkIdentifier Network)[]
        {
            (builder.AddExecutable("worker", "not-run", ".").Resource, KnownNetworkIdentifiers.LocalhostNetwork),
            (builder.AddResource(new ProjectResource("api")).WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk).Resource,
                KnownNetworkIdentifiers.LocalhostNetwork),
            (builder.AddContainer("consumer", "unused-test-image").WithReference(localStack).Resource,
                KnownNetworkIdentifiers.DefaultAspireContainerNetwork),
            (builder.AddResource(TestResourceFactory.CreateExecutableResourceByTypeName(
                AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "ddb-poller")).Resource, KnownNetworkIdentifiers.LocalhostNetwork),
            (builder.AddResource(new ProjectResource("client-api")).Resource, KnownNetworkIdentifiers.LocalhostNetwork),
            (builder.AddContainer("client-consumer", "unused-test-image").WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient).Resource,
                KnownNetworkIdentifiers.DefaultAspireContainerNetwork),
        };
        await using var app = await StartAsync(builder, localStack);

        var endpoints = 0;
        foreach (var (resource, network) in workloads)
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, resource, network);
            foreach (var (key, value) in variables.Where(entry => AwsConnectionSettings.IsEndpointKey(entry.Key)))
            {
                endpoints++;
                await Assert.That(value).IsNotEmpty().Because($"'{resource.Name}' got an empty {key}.");
                await Assert.That(Uri.TryCreate(value, UriKind.Absolute, out _)).IsTrue().Because($"'{resource.Name}' got {key}={value}.");
            }
        }

        await Assert.That(endpoints).IsEqualTo(8);
    }

    [Test]
    [Arguments("AWS_ACCESS_KEY_ID", "AKIAUSERSYNTHETIC0001")]
    [Arguments("AWS_SECRET_ACCESS_KEY", "user-synthetic-secret")]
    [Arguments("AWS_SESSION_TOKEN", "user-synthetic-session")]
    public async Task Conflicting_User_Credentials_Fail_Naming_Contained(string key, string value)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment(key, value);
        await using var app = await StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'worker'").And.Contains($"'{key}'")
            .And.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)").And.DoesNotContain(value);
    }

    [Test]
    public async Task Identical_User_Credentials_Are_Accepted()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, "synthetic-session");
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment("AWS_ACCESS_KEY_ID", "synthetic-id").WithEnvironment("AWS_SESSION_TOKEN", "synthetic-session");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ACCESS_KEY_ID"]).IsEqualTo("synthetic-id");
    }

    [Test]
    [Arguments("AWS_ENDPOINT_URL", "http://localhost:4566")]
    [Arguments("AWS_ENDPOINT_URL_SQS", "http://localhost:4566")]
    [Arguments("AWS_ENDPOINT_URL", "https://s3.eu-central-1.amazonaws.com")]
    [Arguments("AWS_ENDPOINT_URL", "http://\u200D:4566")]
    public async Task Client_Style_Rejects_A_Different_User_Endpoint(string key, string value)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var project = builder.AddResource(new ProjectResource("api")).WithEnvironment(key, value);
        await using var app = await StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'api'").And.Contains($"'{key}'")
            .And.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)").And.DoesNotContain(value);
    }

    [Test]
    public async Task Client_Style_Keeps_An_Identical_User_Endpoint_And_The_AgentCore_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var project = builder.AddResource(new ProjectResource("api"))
            .WithEnvironment("AWS_ENDPOINT_URL_S3", HostUrl + "/")
            .WithEnvironment("AWS_ENDPOINT_URL_BEDROCK_AGENTCORE", "http://agentcore.test:8080");
        var container = builder.AddContainer("consumer", "unused-test-image")
            .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient)
            .WithEnvironment("AWS_ENDPOINT_URL", localStack.Resource.PrimaryEndpoint);
        await using var app = await StartAsync(builder, localStack);

        var host = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var contained = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(host["AWS_ENDPOINT_URL_S3"]).IsEqualTo(HostUrl + "/");
        await Assert.That(host["AWS_ENDPOINT_URL_BEDROCK_AGENTCORE"]).IsEqualTo("http://agentcore.test:8080");
        await Assert.That(contained["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
    }

    [Test]
    [Arguments(AwsConnectionStyle.AwsSdk)]
    [Arguments(AwsConnectionStyle.Contained)]
    public async Task User_Non_Aws_Service_Endpoint_And_AgentCore_Survive_On_AwsSdk(AwsConnectionStyle style)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(style)
            .WithEnvironment("AWS_ENDPOINT_URL_S3", "http://minio.test:9000")
            .WithEnvironment("AWS_ENDPOINT_URL_BEDROCK_AGENTCORE", "http://agentcore.test:8080");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL_S3"]).IsEqualTo("http://minio.test:9000");
        await Assert.That(variables["AWS_ENDPOINT_URL_BEDROCK_AGENTCORE"]).IsEqualTo("http://agentcore.test:8080");
    }

    [Test]
    public async Task AwsSdk_Style_Rejects_A_Different_Global_Endpoint_Without_Disclosing_Its_Value()
    {
        const string userEndpoint = "http://user-endpoint.test:9000";
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk)
            .WithEnvironment("AWS_ENDPOINT_URL", userEndpoint);
        var container = builder.AddContainer("consumer", "unused-test-image").WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk)
            .WithEnvironment("AWS_ENDPOINT_URL", userEndpoint);
        await using var app = await StartAsync(builder, localStack);

        (IResource Resource, NetworkIdentifier Network)[] consumers =
        [
            (executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork),
            (container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork),
        ];
        foreach (var (resource, network) in consumers)
        {
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
                AutoWireTestHost.EvaluateAsync(builder, resource, network));
            await Assert.That(error!.Message).Contains($"'{resource.Name}'").And.Contains("'AWS_ENDPOINT_URL'")
                .And.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)");
            await Assert.That(error.Message.Contains(userEndpoint, StringComparison.Ordinal)).IsFalse()
                .Because("the endpoint value must not appear in the diagnostic");
        }
    }

    [Test]
    public async Task AwsSdk_Style_Rejects_A_Mixed_Case_Global_Endpoint_Conflict_On_Windows()
    {
        const string mixedCaseKey = "Aws_Endpoint_Url";
        const string userEndpoint = "http://user-endpoint.test:9000";
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(static () => [], ignoresNativeKeyCase: true));
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment("AWS_ENDPOINT_URL", HostUrl)
            .WithEnvironment(mixedCaseKey, userEndpoint);
        await using var app = await StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'worker'").And.Contains("'Aws_Endpoint_Url'")
            .And.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)");
        await Assert.That(error.Message.Contains(userEndpoint, StringComparison.Ordinal)).IsFalse()
            .Because("the endpoint value must not appear in the diagnostic");
    }

    [Test]
    public async Task AwsSdk_Style_Writes_Only_The_Canonical_Global_Endpoint_On_Windows()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(static () => [], ignoresNativeKeyCase: true));
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment("Aws_Endpoint_Url", HostUrl + "/")
            .WithEnvironment("aws_endpoint_url", HostUrl);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
        await Assert.That(variables).DoesNotContainKey("Aws_Endpoint_Url").And.DoesNotContainKey("aws_endpoint_url");
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, true)]
    public async Task AwsSdk_Style_Keeps_A_Mixed_Case_Global_Endpoint_On_A_Unix_Host_Or_In_A_Container(
        bool ignoresNativeKeyCase, bool isContainer)
    {
        const string mixedCaseKey = "Aws_Endpoint_Url";
        const string userEndpoint = "http://user-endpoint.test:9000";
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(static () => [], ignoresNativeKeyCase));
        var localStack = AddEmulator(builder, sessionToken: null);
        IResource workload = isContainer
            ? builder.AddContainer("consumer", "unused-test-image").WithReference(localStack).WithEnvironment(mixedCaseKey, userEndpoint).Resource
            : builder.AddExecutable("worker", "not-run", ".").WithEnvironment(mixedCaseKey, userEndpoint).Resource;
        await using var app = await StartAsync(builder, localStack);

        var network = isContainer ? KnownNetworkIdentifiers.DefaultAspireContainerNetwork : KnownNetworkIdentifiers.LocalhostNetwork;
        var variables = await AutoWireTestHost.EvaluateAsync(builder, workload, network);

        await Assert.That(variables[mixedCaseKey]).IsEqualTo(userEndpoint);
        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(isContainer ? ContainerUrl : HostUrl);
    }

    [Test]
    public async Task AwsSdk_Style_Accepts_The_Same_Global_Endpoint_In_Each_Consumer_Network()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment("AWS_ENDPOINT_URL", HostUrl.ToUpperInvariant() + "/");
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack)
            .WithEnvironment("AWS_ENDPOINT_URL", localStack.Resource.PrimaryEndpoint);
        await using var app = await StartAsync(builder, localStack);

        var host = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var contained = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(host["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
        await Assert.That(contained["AWS_ENDPOINT_URL"]).IsEqualTo(ContainerUrl);
    }

    [Test]
    public async Task AwsSdk_Style_Uses_The_Emulator_When_An_Optional_Endpoint_Is_Unset()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var endpoint = builder.AddParameter("optional-endpoint").AsOptional();
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment("AWS_ENDPOINT_URL", endpoint);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
    }

    [Test]
    public async Task AwsSdk_Style_Uses_The_Emulator_When_A_Callback_Sets_A_Raw_Null_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment(context => context.EnvironmentVariables["AWS_ENDPOINT_URL"] = null!);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
    }

    [Test]
    public async Task AwsSdk_Style_Accepts_A_Matching_Endpoint_From_A_Parameter_Builder()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var endpoint = builder.AddParameter("matching-endpoint", HostUrl);
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment(context => context.EnvironmentVariables["AWS_ENDPOINT_URL"] = endpoint);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
    }

    [Test]
    [Arguments("")]
    [Arguments("/")]
    public async Task AwsSdk_Style_Accepts_The_Root_Endpoint(string path)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment("AWS_ENDPOINT_URL", HostUrl + path);
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
    }

    [Test]
    public async Task AwsSdk_Style_Rejects_The_Emulator_Authority_With_A_Double_Slash_Path()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment("AWS_ENDPOINT_URL", HostUrl + "//");
        await using var app = await StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'AWS_ENDPOINT_URL'");
    }

    [Test]
    [Arguments("")]
    [Arguments("not-a-url")]
    [Arguments("http://\u200D:4566")]
    public async Task AwsSdk_Style_Rejects_An_Explicit_Invalid_Global_Endpoint(string endpoint)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment("AWS_ENDPOINT_URL", endpoint);
        await using var app = await StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'AWS_ENDPOINT_URL'");
    }

    [Test]
    public async Task Client_Style_Still_Accepts_The_Emulator_Authority_With_A_Double_Slash_Path()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var project = builder.AddResource(new ProjectResource("api")).WithEnvironment("AWS_ENDPOINT_URL", HostUrl + "//");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
    }

    [Test]
    public async Task Contained_Style_Keeps_The_Endpoint_Settings_Of_The_Workload()
    {
        const string customEndpoint = "http://user-endpoint.test:9000";
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(AwsConnectionStyle.Contained)
            .WithEnvironment("AWS_ENDPOINT_URL", customEndpoint)
            .WithEnvironment("AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", "true");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(customEndpoint);
        await Assert.That(variables["AWS_IGNORE_CONFIGURED_ENDPOINT_URLS"]).IsEqualTo("true");
    }

    [Test]
    public async Task Contained_Keeps_Custom_Global_Endpoint_With_An_Explicitly_Disabled_Client_Proxy()
    {
        const string customEndpoint = "http://user-endpoint.test:9000";
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var worker = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(AwsConnectionStyle.Contained)
            .WithEnvironment("AWS_ENDPOINT_URL", customEndpoint)
            .WithEnvironment("LocalStack__UseLocalStack", "false");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(customEndpoint);
        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("False");
    }

    [Test]
    public async Task Local_Tool_Conflict_Suggests_Only_Removing_The_Setting()
    {
        const string userKey = "AKIAUSERSYNTHETIC0001";
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var tool = builder.AddResource(new AWS.Lambda.LambdaEmulatorResource("lambda-tool"))
            .WithEnvironment("AWS_ACCESS_KEY_ID", userKey);
        await using var app = await StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, tool.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'lambda-tool'").And.Contains("'AWS_ACCESS_KEY_ID'").And.DoesNotContain(userKey);
        await Assert.That(error.Message).Contains("Remove the setting.");

        // An AWS local tool ignores connection styles, so the message must not offer one.
        await Assert.That(error.Message).DoesNotContain("Contained");
    }

    [Test]
    [Arguments("true")]
    [Arguments("True")]
    public async Task AwsSdk_Style_Rejects_User_LocalStack_Proxy(string value)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment("LocalStack__UseLocalStack", value);
        await using var app = await StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'worker'").And.Contains("'LocalStack__UseLocalStack'")
            .And.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)");
    }

    [Test]
    [Arguments(AwsConnectionStyle.LocalStackClient, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", false)]
    [Arguments(AwsConnectionStyle.AwsSdk, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", false)]
    [Arguments(AwsConnectionStyle.AwsSdk, "Aws_Ignore_Configured_Endpoint_Urls", true)]
    public async Task User_Setting_That_Makes_The_Sdk_Ignore_The_Emulator_Endpoint_Is_Rejected(
        AwsConnectionStyle style, string key, bool ignoresNativeKeyCase)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(static () => [], ignoresNativeKeyCase));
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(style).WithEnvironment(key, "true");
        await using var app = await StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'worker'").And.Contains($"'{key}'")
            .And.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)");
    }

    [Test]
    public async Task AwsSdk_Style_Accepts_A_Switched_Off_User_LocalStack_Proxy()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment("LocalStack__UseLocalStack", "false");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("False");
    }

    [Test]
    [Arguments("AWS_ENDPOINT_URL", true)]
    [Arguments("AWS_ENDPOINT_URL_S3", true)]
    [Arguments("AWS_ENDPOINT_URL_", false)]
    [Arguments("AWS_ENDPOINT_URLS", false)]
    [Arguments("aws_endpoint_url", false)]
    public async Task Endpoint_Keys_Are_The_Global_Key_And_The_Service_Keys_Only(string key, bool expected)
    {
        await Assert.That(AwsConnectionSettings.IsEndpointKey(key)).IsEqualTo(expected);
    }

    [Test]
    public async Task Client_Style_Ignores_A_Key_That_Only_Shares_The_Endpoint_Prefix_Text()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var project = builder.AddResource(new ProjectResource("api")).WithEnvironment("AWS_ENDPOINT_URLS", "http://elsewhere.test:1");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URLS"]).IsEqualTo("http://elsewhere.test:1");
    }

    [Test]
    public async Task Profile_Keys_From_AwsSdkConfig_Are_Overridden_On_Hosts_And_Removed_From_Containers()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var awsConfig = builder.AddAWSSDKConfig().WithProfile("marker").WithRegion(Amazon.RegionEndpoint.APEast1);
        var localStack = builder.AddLocalStack("localstack", options => options.WithRegion("eu-central-1")).WithLegacyRuntime();
        var project = builder.AddResource(new ProjectResource("api")).WithReference(awsConfig);
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(awsConfig);
        await using var app = await StartAsync(builder, localStack);

        var host = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var contained = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        foreach (var key in ProfileKeys)
        {
            await Assert.That(host).ContainsKey(key);
            await Assert.That(host[key]).IsEmpty().Because(key);
            await Assert.That(contained).DoesNotContainKey(key);
        }

        await Assert.That(host["AWS_REGION"]).IsEqualTo("eu-central-1");
        await Assert.That(contained["AWS_REGION"]).IsEqualTo("eu-central-1");
    }

    [Test]
    public async Task Host_Process_Masks_Both_Configuration_Profile_Aliases_And_Writes_The_Canonical_Selections()
    {
        string[] inheritedAliases = ["aWs__pRoFiLe", "AWS:AWSProfileName"];
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(() => inheritedAliases));
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        foreach (var key in inheritedAliases.Concat(ProfileKeys))
        {
            await Assert.That(variables.Keys).Contains(key);
            await Assert.That(variables[key].Length).IsEqualTo(0).Because(key);
        }
    }

    [Test]
    public async Task Host_Process_Replaces_Explicit_Model_Profile_Keys_With_Empty_Values()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment(AwsSdkSettings.Profile, "synthetic-profile")
            .WithEnvironment(AwsSdkSettings.ProfileConfig, "synthetic-profile");
        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables[AwsSdkSettings.Profile]).IsEqualTo(string.Empty);
        await Assert.That(variables[AwsSdkSettings.ProfileConfig]).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Local_Tools_Mask_Inherited_Profile_Keys()
    {
        string[] inheritedKeys = [AwsSdkSettings.Profile, AwsSdkSettings.LegacyProfileConfig];
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(() => inheritedKeys));
        var localStack = AddEmulator(builder, sessionToken: null);
        var lambda = builder.AddResource(new AWS.Lambda.LambdaEmulatorResource("lambda-tool"));
        var gateway = builder.AddResource(new AWS.Lambda.APIGatewayEmulatorResource(
            "gateway-tool", AWS.Lambda.APIGatewayType.HttpV2));
        await using var app = await StartAsync(builder, localStack);

        foreach (var tool in new IResource[] { lambda.Resource, gateway.Resource })
        {
            var variables = await AutoWireTestHost.EvaluateAsync(builder, tool, KnownNetworkIdentifiers.LocalhostNetwork);
            foreach (var key in inheritedKeys.Concat(ProfileKeys))
            {
                await Assert.That(variables).ContainsKey(key).Because($"'{tool.Name}' must mask {key}.");
                await Assert.That(variables[key]).IsEmpty().Because($"'{tool.Name}' must empty {key}.");
            }
        }
    }

    [Test]
    public async Task Auto_Wired_Container_Removes_Every_Profile_Spelling()
    {
        string[] profileKeys = ["AWS_PROFILE", "AWS__Profile", "AWS__AWSProfileName", "AWS__PROFILE", "aws:Profile", "aws__awsprofilename"];
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack);
        foreach (var key in profileKeys)
        {
            container.WithEnvironment(key, "synthetic-profile");
        }

        await using var app = await StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        foreach (var key in profileKeys)
        {
            await Assert.That(variables).DoesNotContainKey(key);
        }
    }

    [Test]
    public async Task Callback_Added_After_The_Sweep_Overrides_The_Connection_Settings()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".");
        await using var app = await StartAsync(builder, localStack);
        executable.WithEnvironment("AWS_ENDPOINT_URL", "http://late.test:1");

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        // Pinned blind spot: the writer sees what was set before the sweep, not what is appended after it.
        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo("http://late.test:1");
    }

    [Test]
    public async Task Late_Client_Region_Override_Leaves_The_Allocated_Port()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AddEmulator(builder, sessionToken: null);
        var project = builder.AddResource(new ProjectResource("api"));
        await using var app = await StartAsync(builder, localStack);

        project.WithEnvironment("LocalStack__Session__RegionName", "eu-west-1");
        var variables = await AutoWireTestHost.EvaluateAsync(builder, project.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["LocalStack__Session__RegionName"]).IsEqualTo("eu-west-1");
        await Assert.That(variables).ContainsKey("LocalStack__Config__EdgePort");
        await Assert.That(variables["LocalStack__Config__EdgePort"]).IsEqualTo(HostPort);
    }

    private static IResourceBuilder<LocalStackResource> AddEmulator(IDistributedApplicationBuilder builder, string? sessionToken) =>
        builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("synthetic-id", "synthetic-key", sessionToken)).WithLegacyRuntime();

    private static async Task<DistributedApplication> StartAsync(IDistributedApplicationBuilder builder, IResourceBuilder<LocalStackResource> localStack)
    {
        var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        return app;
    }
}
