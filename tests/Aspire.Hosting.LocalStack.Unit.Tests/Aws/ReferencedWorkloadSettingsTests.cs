using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class ReferencedWorkloadSettingsTests
{
    [Test]
    public async Task Referencing_Workload_Gets_The_LocalStack_Client_Settings_For_Its_Network()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("synthetic-id", "synthetic-key", "synthetic-session")).WithLegacyRuntime();
        var host = builder.AddExecutable("host", "not-run", ".").WithReference(localStack);
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack);
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var hostVariables = await AutoWireTestHost.EvaluateAsync(builder, host.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var containerVariables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(hostVariables).IsEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LocalStack__UseLocalStack"] = "True",
            ["LocalStack__Session__AwsAccessKeyId"] = "synthetic-id",
            ["LocalStack__Session__AwsAccessKey"] = "synthetic-key",
            ["LocalStack__Session__AwsSessionToken"] = "synthetic-session",
            ["LocalStack__Session__RegionName"] = "eu-central-1",
            ["LocalStack__Config__LocalStackHost"] = AutoWireTestHost.HostName,
            ["LocalStack__Config__UseSsl"] = "False",
            ["LocalStack__Config__UseLegacyPorts"] = "False",
            ["LocalStack__Config__EdgePort"] = AutoWireTestHost.HostPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        await Assert.That(containerVariables["LocalStack__Config__LocalStackHost"]).IsEqualTo(AutoWireTestHost.ContainerAlias);
        await Assert.That(containerVariables["LocalStack__Config__EdgePort"])
            .IsEqualTo(AutoWireTestHost.ContainerPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var key in hostVariables.Keys.Where(key => key is not "LocalStack__Config__LocalStackHost" and not "LocalStack__Config__EdgePort"))
        {
            await Assert.That(containerVariables[key]).IsEqualTo(hostVariables[key]);
        }
    }

    [Test]
    public async Task Session_Token_Key_Is_Omitted_Without_A_Session_Token()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithCredentials("synthetic-id", "synthetic-key")).WithLegacyRuntime();
        var worker = builder.AddExecutable("worker", "not-run", ".").WithReference(localStack);
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).DoesNotContainKey("LocalStack__Session__AwsSessionToken");
        await Assert.That(variables.Keys.Count(key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEqualTo(8);
    }

    [Test]
    public async Task Project_Reading_Template_Outputs_Gets_The_Reference_And_The_Settings()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var template = builder.AddAWSCloudFormationTemplate("template", "template.json");
        var reader = builder.AddExecutable("reader", "not-run", ".").WithReference(template)
            .WithEnvironment("QueueUrl", template.GetOutput("QueueUrl"));
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await reader.Resource.ShouldWaitFor(localStack.Resource);
        await Assert.That(reader.Resource.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).HasSingleItem();
        await Assert.That(reader.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue();
    }

    [Test]
    public async Task Unreferenced_Workload_Gets_No_Settings()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var worker = builder.AddExecutable("worker", "not-run", ".");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(worker.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>()).IsEmpty();
        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
    }

    [Test]
    public async Task Repeated_BeforeStart_Writes_The_Settings_Once()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var worker = builder.AddExecutable("worker", "not-run", ".").WithReference(localStack);
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var callbacks = worker.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(worker.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(callbacks);
    }
}
