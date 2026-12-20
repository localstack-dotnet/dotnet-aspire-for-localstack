namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.AutoWire;

public class AwsWorkloadAutoWirePhaseTests
{
    [Test]
    public async Task Preexisting_Workload_Keeps_Its_Setting_In_Two_Later_Builder_Gathers()
    {
        const string appSetting = "APP_SETTING";
        const string appValue = "synthetic";
        var builder = AwsBridgeTests.CreateRunBuilder();
        var workload = builder.AddContainer("builder-workload", "unused-test-image")
            .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
            .WithEnvironment(appSetting, appValue);
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        async Task AssertSettingPreservedAsync(BeforeStartEvent start, CancellationToken cancellationToken)
        {
            var result = await GatherAsync(start, workload.Resource, cancellationToken);
            var variables = result.EnvironmentVariables.ToDictionary(StringComparer.Ordinal);
            await Assert.That(variables).ContainsKey(appSetting).Because("the original setting must survive every gather");
            await Assert.That(variables[appSetting]).IsEqualTo(appValue).Because("the original setting must survive every gather");
        }

        builder.Eventing.Subscribe<BeforeStartEvent>(async (start, cancellationToken) =>
        {
            await AssertSettingPreservedAsync(start, cancellationToken);
            await AssertSettingPreservedAsync(start, cancellationToken);
        });
        var stopBeforeHost = new InvalidOperationException("The builder gather probe completed.");
        AwsBridgeTests.AddBeforeStartSubscriber(builder, async (start, cancellationToken) =>
        {
            await AssertSettingPreservedAsync(start, cancellationToken);

            throw stopBeforeHost;
        });
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(stopBeforeHost);
    }

    [Test]
    public async Task Preexisting_Workload_Loses_Its_Setting_When_Gathered_Before_Wiring()
    {
        const string appSetting = "APP_SETTING";
        const string appValue = "synthetic";
        var builder = AwsBridgeTests.CreateRunBuilder();
        var workload = builder.AddContainer("builder-workload", "unused-test-image")
            .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
            .WithEnvironment(appSetting, appValue);
        builder.Eventing.Subscribe<BeforeStartEvent>(async (start, cancellationToken) =>
        {
            var early = await GatherAsync(start, workload.Resource, cancellationToken);
            var variables = early.EnvironmentVariables.ToDictionary(StringComparer.Ordinal);
            await Assert.That(variables).ContainsKey(appSetting);
            await Assert.That(variables[appSetting]).IsEqualTo(appValue);
            await Assert.That(variables.Keys).DoesNotContain(AwsSdkSettings.AccessKeyId);
        });
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var stopBeforeHost = new InvalidOperationException("The before-start gather probe completed.");
        AwsBridgeTests.AddBeforeStartSubscriber(builder, async (start, cancellationToken) =>
        {
            var later = await GatherAsync(start, workload.Resource, cancellationToken);
            await Assert.That(later.EnvironmentVariables.Select(variable => variable.Key))
                .DoesNotContain(appSetting).And.Contains(AwsSdkSettings.AccessKeyId);
            throw stopBeforeHost;
        });
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(stopBeforeHost);
    }

    [Test]
    public async Task First_And_Second_Di_Gathers_Keep_Settings_On_A_Builder_Subscriber_Workload()
    {
        const string appSetting = "APP_SETTING";
        const string workloadName = "builder-workload";
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            builder.AddContainer(workloadName, "unused-test-image")
                .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
                .WithEnvironment(appSetting, "synthetic");
            return Task.CompletedTask;
        });
        var stopBeforeHost = new InvalidOperationException("The before-start probe completed.");
        AwsBridgeTests.AddBeforeStartSubscriber(builder, async (start, cancellationToken) =>
        {
            var workload = start.Model.Resources.Single(resource => resource.Name == workloadName);
            for (var gather = 0; gather < 2; gather++)
            {
                var result = await GatherAsync(start, workload, cancellationToken);
                await Assert.That(result.EnvironmentVariables.Select(variable => variable.Key))
                    .Contains(appSetting).And.Contains(AwsSdkSettings.AccessKeyId);
            }

            throw stopBeforeHost;
        });
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(stopBeforeHost);
    }

    [Test]
    public async Task Builder_Subscriber_Workload_Is_Inspected_Before_A_Later_Di_Gather()
    {
        const string workloadName = "builder-workload";
        const string endpointKey = "AWS_ENDPOINT_URL_S3";
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            builder.AddContainer(workloadName, "unused-test-image").WithEnvironment(endpointKey, "https://s3.amazonaws.com");
            return Task.CompletedTask;
        });
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (start, cancellationToken) =>
            GatherAsync(start, start.Model.Resources.Single(resource => resource.Name == workloadName), cancellationToken));
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(workloadName).And.Contains(endpointKey).And.Contains("to a real AWS endpoint");
    }

    [Test]
    public async Task CloudFormation_Wait_Is_Present_Before_The_Aws_Provisioner_Can_Run()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var stopBeforeProvisioning = new InvalidOperationException("The provisioning order probe completed.");
        const string templateName = "template";
        // Register just ahead of AWS so the test stops before any background provisioning can start.
        AwsBridgeTests.AddBeforeStartSubscriber(builder, async (start, _) =>
        {
            var resource = start.Model.Resources.Single(resource => resource.Name == templateName);
            await Assert.That(resource.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name))
                .IsEquivalentTo(["localstack"]);
            throw stopBeforeProvisioning;
        });
        var template = builder.AddAWSCloudFormationTemplate(templateName, "unused-template.json");
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(stopBeforeProvisioning);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        await Assert.That(template.Resource.CloudFormationClient).IsNotNull();
    }

    private static Task<IExecutionConfigurationResult> GatherAsync(BeforeStartEvent start, IResource workload, CancellationToken cancellationToken) =>
        ExecutionConfigurationBuilder.Create(workload).WithEnvironmentVariablesConfig()
            .BuildAsync(start.Services.GetRequiredService<DistributedApplicationExecutionContext>(), cancellationToken: cancellationToken);
}
