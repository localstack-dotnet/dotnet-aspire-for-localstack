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

    private static DistributedApplication CreateRunModel(Action<IDistributedApplicationBuilder> configure)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        configure(builder);
        return builder.Build();
    }
}
