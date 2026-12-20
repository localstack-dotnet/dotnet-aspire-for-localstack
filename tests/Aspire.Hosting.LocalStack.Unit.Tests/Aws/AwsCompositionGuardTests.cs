namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class AwsCompositionGuardTests
{
    [Test]
    public async Task Two_Enabled_Emulators_Are_Rejected_Naming_Both()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("emulator-one");
            builder.AddLocalStack("emulator-two");
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'emulator-one'").And.Contains("'emulator-two'");
    }

    [Test]
    public async Task One_Enabled_And_One_Disabled_Emulator_Are_Allowed()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("disabled", options => options.WithEnabled(false));
            builder.AddLocalStack("enabled").WithLegacyRuntime();
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
        await Assert.That(app.GetResources<LocalStackResource>().Select(resource => resource.Name))
            .IsEquivalentTo(["enabled"]);
    }

    [Test]
    public async Task DynamoDb_Local_With_An_Enabled_Emulator_Is_Rejected_With_Both_Reasons()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("emulator");
            builder.AddAWSDynamoDBLocal("ddb-local");
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'emulator'").And.Contains("'ddb-local'")
            .And.Contains("LocalStack.Client").And.Contains("CloudFormation or CDK");
    }

    [Test]
    public async Task DynamoDb_Local_With_A_Disabled_Emulator_Is_Allowed()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("disabled", options => options.WithEnabled(false));
            builder.AddAWSDynamoDBLocal("ddb-local");
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
        await Assert.That(app.GetResources<ContainerResource>().Select(resource => resource.Name))
            .IsEquivalentTo(["ddb-local"]);
    }

    [Test]
    public async Task Registered_Emulator_Outside_The_Model_Does_Not_Block_DynamoDb_Local()
    {
        await using var app = CreateRunModel(builder =>
        {
            var detached = builder.AddLocalStack("detached");
            builder.Resources.Remove(detached.Resource);
            builder.AddAWSDynamoDBLocal("ddb-local");
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
        await Assert.That(app.GetResources<ContainerResource>().Select(resource => resource.Name))
            .IsEquivalentTo(["ddb-local"]);
    }

    [Test]
    public async Task Aws_Lambda_Tool_Is_Allowed_Alongside_An_Enabled_Emulator()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("emulator").WithLegacyRuntime();
            builder.AddAWSLambdaServiceEmulator();
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
        await Assert.That(app.GetResources<LocalStackResource>().Select(resource => resource.Name)).Contains("emulator");
        await Assert.That(app.GetResources<ExecutableResource>().Select(resource => resource.Name)).Contains("LambdaServiceEmulator");
    }

    [Test]
    public async Task Toolkit_Floci_Aws_With_An_Enabled_Emulator_Is_Rejected_Naming_Both()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("emulator");
            builder.AddFlociAws("toolkit-floci");
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'emulator'").And.Contains("'toolkit-floci'").And.Contains("one AWS emulator");
    }

    [Test]
    public async Task A_Subclass_Of_The_Toolkit_Floci_Aws_Resource_Is_Rejected()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("emulator");
            builder.AddResource(new DerivedFlociAwsResource("derived-floci"));
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'emulator'").And.Contains("'derived-floci'");
    }

    [Test]
    public async Task Toolkit_Floci_Aws_With_A_Disabled_Emulator_Is_Allowed()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("emulator", options => options.WithEnabled(false));
            builder.AddFlociAws("toolkit-floci");
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
    }

    [Test]
    public async Task Toolkit_Floci_Azure_And_Gcp_With_An_Enabled_Emulator_Are_Allowed()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("emulator").WithLegacyRuntime();
            builder.AddFlociAzure("toolkit-azure");
            builder.AddFlociGcp("toolkit-gcp");
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
    }

    private sealed class DerivedFlociAwsResource(string name) : FlociAwsContainerResource(name);

    private static DistributedApplication CreateRunModel(Action<IDistributedApplicationBuilder> configure)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        configure(builder);
        return builder.Build();
    }
}
