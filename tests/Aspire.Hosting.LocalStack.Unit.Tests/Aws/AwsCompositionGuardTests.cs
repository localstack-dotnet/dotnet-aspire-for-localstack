using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public sealed class AwsCompositionGuardTests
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
            .IsEquivalentTo(["enabled"], CollectionOrdering.Matching);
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
            .IsEquivalentTo(["ddb-local"], CollectionOrdering.Matching);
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
            .IsEquivalentTo(["ddb-local"], CollectionOrdering.Matching);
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

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task LocalStack_And_Floci_Enabled_Are_Rejected_Naming_Both(bool flociFirst)
    {
        await using var app = CreateRunModel(builder =>
        {
            if (flociFirst)
            {
                builder.AddFlociForAws("floci");
            }

            builder.AddLocalStack("localstack");

            if (!flociFirst)
            {
                builder.AddFlociForAws("floci");
            }
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'localstack'").And.Contains("'floci'");
    }

    [Test]
    public async Task Two_Enabled_Floci_Backends_Are_Rejected_Naming_Both()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddFlociForAws("floci-one");
            builder.AddFlociForAws("floci-two");
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'floci-one'").And.Contains("'floci-two'");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task One_Backend_Enabled_And_The_Other_Disabled_Is_Allowed(bool flociEnabled)
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("localstack", options => options.WithEnabled(!flociEnabled)).WithLegacyRuntime();
            builder.AddFlociForAws("floci", options => options.WithEnabled(flociEnabled));
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
    }

    [Test]
    public async Task Both_Backends_Disabled_Start_No_Container()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddLocalStack("localstack", options => options.WithEnabled(false));
            builder.AddFlociForAws("floci", options => options.WithEnabled(false));
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
        await Assert.That(app.GetResources<ContainerResource>()).IsEmpty();
    }

    [Test]
    public async Task Floci_Backend_And_Toolkit_Floci_Aws_Are_Rejected_Naming_Both()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddFlociForAws("ours");
            builder.AddFlociAws("toolkit-floci");
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'ours'").And.Contains("'toolkit-floci'").And.Contains("one AWS emulator");
    }

    [Test]
    public async Task Subclass_Of_Toolkit_Floci_Aws_With_Floci_Backend_Is_Rejected()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddFlociForAws("ours");
            builder.AddResource(new DerivedFlociAwsResource("derived-floci"));
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'ours'").And.Contains("'derived-floci'");
    }

    [Test]
    public async Task Both_Toolkit_Floci_Aws_Resources_Are_Named_In_The_Conflict()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddFlociForAws("ours");
            builder.AddResource(new DerivedFlociAwsResource("z-derived"));
            builder.AddFlociAws("a-toolkit");
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).IsEqualTo(
            "AWS cloud emulator 'ours' (Floci) cannot run with the CommunityToolkit Floci AWS emulator 'z-derived', 'a-toolkit'. " +
            "Use one AWS emulator per AppHost: remove one of them, disable 'ours', " +
            "or replace AddFlociAws(...) with AddFlociForAws(...) to use Floci with auto-wiring.");
    }

    [Test]
    public async Task Disabled_Floci_Backend_With_Toolkit_Floci_Is_Allowed()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddFlociForAws("ours", options => options.WithEnabled(false));
            builder.AddFlociAws("toolkit-floci");
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
    }

    [Test]
    public async Task Toolkit_Floci_Azure_And_Gcp_With_Enabled_Floci_Are_Allowed()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddFlociForAws("ours");
            builder.AddFlociAzure("toolkit-azure");
            builder.AddFlociGcp("toolkit-gcp");
        });

        await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsNothing();
    }

    [Test]
    public async Task DynamoDb_Local_With_Floci_Is_Rejected_With_Both_Reasons()
    {
        await using var app = CreateRunModel(builder =>
        {
            builder.AddFlociForAws("floci");
            builder.AddAWSDynamoDBLocal("ddb-local");
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => AwsBridgeTests.PublishBeforeStartAsync(app));
        await Assert.That(error!.Message).Contains("'floci'").And.Contains("Floci").And.Contains("'ddb-local'")
            .And.Contains("LocalStack.Client").And.Contains("CloudFormation or CDK");
    }

    private sealed class DerivedFlociAwsResource(string name) : FlociAwsContainerResource(name);

    private static DistributedApplication CreateRunModel(Action<IDistributedApplicationBuilder> configure)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        configure(builder);
        return builder.Build();
    }
}
