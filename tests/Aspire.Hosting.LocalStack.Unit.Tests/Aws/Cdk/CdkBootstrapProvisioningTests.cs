using Amazon.CDK;
using Aspire.Hosting.AWS.Provisioning;
using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TUnit.Assertions.Enums;
using CdkStack = Amazon.CDK.Stack;
using ChildResult = Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk.CdkBootstrapProvisioningProcess.ChildResult;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

[NotInParallel("Jsii")]
public sealed class CdkBootstrapProvisioningTests
{
    [Before(Class)]
    public static Task WarmJsiiPackageCache() => CdkBootstrapProvisioningProcess.WarmJsiiPackageCacheAsync();

    [Test]
    [Arguments(null, "CREATE")]
    [Arguments("ROLLBACK_COMPLETE", "CREATE")]
    [Arguments("REVIEW_IN_PROGRESS", "CREATE")]
    [Arguments("DELETE_COMPLETE", "CREATE")]
    [Arguments("CREATE_COMPLETE", "UPDATE")]
    [Arguments("UPDATE_ROLLBACK_COMPLETE", "UPDATE")]
    public async Task Aws_Provisioner_Deploys_Bootstrap_Before_Both_Dependents(string? existingStatus, string expectedChangeSet)
    {
        await CdkBootstrapProvisioningProcess.VerifyAsync(existingStatus, expectedChangeSet, failBootstrap: false);
    }

    [Test]
    public async Task Bootstrap_Provisioning_Failure_Faults_Both_Dependents_Before_They_Deploy()
    {
        await CdkBootstrapProvisioningProcess.VerifyAsync(null, "CREATE", failBootstrap: true);
    }

    internal static async Task VerifyProvisioningAsync(string directory, Uri endpoint, string? existingStatus,
        string expectedChangeSet, bool failBootstrap, Action<ChildResult> reportStage)
    {
        const string bootstrapName = "CDKBootstrap";
        var builder = AwsBridgeTests.CreateRunBuilder();
        // Keep dashboard wait semantics without depending on a developer HTTPS certificate.
        builder.Configuration["ASPIRE_RESOURCE_SERVICE_ENDPOINT_URL"] = "http://127.0.0.1:0";
        builder.Configuration["ASPIRE_ALLOW_UNSECURED_TRANSPORT"] = "true";
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime().Resource;
        var cdkApp = new App(new AppProps { Outdir = directory });
        IStackResource[] stacks = [
            builder.AddAWSCDKStack("first", _ => CreateStack(cdkApp, "first")).Resource,
            builder.AddAWSCDKStack("second", scope => CreateStack(scope, "second")).Resource,
        ];
        List<string> operations = [];
        var bootstrapClient = new ScriptedCloudFormation(bootstrapName, existingStatus, operations,
            failBootstrap ? new AmazonCloudFormationException("Scripted bootstrap failure.") : null);
        ICloudFormationTemplateResource? bootstrap = null;
        builder.Eventing.Subscribe<BeforeStartEvent>(async (start, token) =>
        {
            bootstrap = start.Model.Resources.OfType<ICloudFormationTemplateResource>().Single(resource => resource.Name == bootstrapName);
            await InstallTransportFreeClientsAsync(start, localStack, bootstrap, bootstrapClient.Client, stacks, operations, endpoint, token);
        });

        await using var app = builder.Build();
        var services = app.Services;
        var notifications = services.GetRequiredService<ResourceNotificationService>();
        var options = services.GetRequiredService<IOptions<ResourceNotificationServiceOptions>>().Value;
        await Assert.That(options.DefaultWaitBehavior).IsEqualTo(WaitBehavior.WaitOnResourceUnavailable);
        var eventing = services.GetRequiredService<IDistributedApplicationEventing>();
        using var provisioning = new CancellationTokenSource();
        await SubscribeAllAsync(services, eventing, builder.ExecutionContext, provisioning.Token);

        // Start only Aspire's health observer; don't start DCP or containers.
        var healthObserver = services.GetServices<IHostedService>()
            .Single(service => service.GetType().Name == "ResourceHealthCheckService");
        await healthObserver.StartAsync(provisioning.Token);
        Task? beforeStart = null;
        try
        {
            reportStage(ChildResult.BeforeStart);
            beforeStart = eventing.PublishAsync(new BeforeStartEvent(services, services.GetRequiredService<DistributedApplicationModel>()), provisioning.Token);
            try
            {
                await beforeStart.WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (TimeoutException)
            {
                reportStage(ChildResult.BeforeStartTimeout);
                throw;
            }

            reportStage(failBootstrap ? ChildResult.FailedDependents : ChildResult.SuccessfulDeploys);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await notifications.PublishUpdateAsync(localStack, snapshot => snapshot with { State = KnownResourceStates.Running });
            var actual = bootstrap ?? throw new InvalidOperationException("The startup sweep did not create a bootstrap template.");

            if (failBootstrap)
            {
                await AssertFailedDependentsAsync(actual, stacks, operations, notifications, deadline.Token);
            }
            else
            {
                await AssertSuccessfulDeploysAsync(actual, stacks, existingStatus, expectedChangeSet, operations, notifications, deadline.Token);
            }
        }
        finally
        {
            services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
            await provisioning.CancelAsync();

            if (beforeStart is not null)
            {
                await beforeStart.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            await Task.WhenAll(stacks.Select(stack => stack.ProvisioningTaskCompletionSource?.Task).OfType<Task>())
                .WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await healthObserver.StopAsync(CancellationToken.None);
        }
    }

    private static async Task SubscribeAllAsync(IServiceProvider services, IDistributedApplicationEventing eventing,
        DistributedApplicationExecutionContext executionContext, CancellationToken cancellationToken)
    {
        foreach (var subscriber in services.GetServices<IDistributedApplicationEventingSubscriber>())
        {
            await subscriber.SubscribeAsync(eventing, executionContext, cancellationToken);
        }
    }

    private static async Task InstallTransportFreeClientsAsync(BeforeStartEvent start, LocalStackResource emulator,
        ICloudFormationTemplateResource bootstrap, IAmazonCloudFormation bootstrapClient, IStackResource[] stacks,
        ICollection<string> operations, Uri endpoint, CancellationToken cancellationToken)
    {
        await AutoWireTestHost.AllocateEndpointsAsync(start.Services, emulator, endpoint.Host, endpoint.Port, cancellationToken);
        foreach (var template in start.Model.Resources.OfType<ICloudFormationTemplateResource>())
        {
            var localClient = template.CloudFormationClient
                ?? throw new InvalidOperationException($"Auto-wiring did not inject a client for '{template.Name}'.");
            using (localClient)
            {
                await Assert.That(new Uri(localClient.Config.ServiceURL)).IsEqualTo(endpoint);
                template.CloudFormationClient = ReferenceEquals(template, bootstrap)
                    ? bootstrapClient
                    : new ScriptedCloudFormation(template.StackName, null, operations).Client;
            }

            template.StackPollingInterval = 0;
        }

        // The test controls readiness; the production health check would try to reach an emulator.
        foreach (var check in emulator.Annotations.OfType<HealthCheckAnnotation>().ToArray())
        {
            emulator.Annotations.Remove(check);
        }

        foreach (var stack in stacks)
        {
            var wait = stack.Annotations.OfType<WaitAnnotation>().Single(annotation => ReferenceEquals(annotation.Resource, bootstrap));
            await Assert.That(wait.WaitBehavior).IsEqualTo(WaitBehavior.StopOnResourceUnavailable);
        }
    }

    private static async Task AssertFailedDependentsAsync(ICloudFormationTemplateResource bootstrap, IStackResource[] stacks,
        List<string> operations, ResourceNotificationService notifications, CancellationToken cancellationToken)
    {
        await notifications.WaitForResourceAsync(bootstrap.Name,
            ["Failed to Provision", KnownResourceStates.FailedToStart], cancellationToken);
        var bootstrapError = await Assert.That(() => CompletionOf(bootstrap).WaitAsync(cancellationToken))
            .ThrowsExactly<AWSProvisioningException>();
        await Assert.That(bootstrapError!.Message).Contains("Scripted bootstrap failure");
        foreach (var stack in stacks)
        {
            var error = await Assert.That(() => CompletionOf(stack).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken))
                .ThrowsExactly<DistributedApplicationException>();
            await Assert.That(error!.Message).Contains("CDKBootstrap").And.Contains("failed to start");
        }

        await Assert.That(notifications.TryGetCurrentState(bootstrap.Name, out var state) ? state.Snapshot.State?.Text : null)
            .IsEqualTo(KnownResourceStates.FailedToStart);
        await Assert.That(operations).IsEquivalentTo(["CREATE:CDKBootstrap"], CollectionOrdering.Matching);
    }

    private static async Task AssertSuccessfulDeploysAsync(ICloudFormationTemplateResource bootstrap, IStackResource[] stacks,
        string? existingStatus, string expectedChangeSet, List<string> operations, ResourceNotificationService notifications,
        CancellationToken cancellationToken)
    {
        await notifications.WaitForResourceAsync(bootstrap.Name,
            [KnownResourceStates.Running, KnownResourceStates.FailedToStart], cancellationToken);
        await CompletionOf(bootstrap).WaitAsync(cancellationToken);
        await Task.WhenAll(stacks.Select(CompletionOf)).WaitAsync(cancellationToken);

        List<string> expected = [$"{expectedChangeSet}:CDKBootstrap", "EXECUTE:CDKBootstrap", "CREATE:first", "EXECUTE:first", "CREATE:second", "EXECUTE:second"];

        if (existingStatus == "ROLLBACK_COMPLETE")
        {
            expected.Insert(0, "DELETE:CDKBootstrap");
        }

        await Assert.That(operations).IsEquivalentTo(expected, CollectionOrdering.Matching);
        foreach (var resource in stacks.Cast<ICloudFormationResource>().Prepend(bootstrap))
        {
            var output = resource.Outputs?.Single(item => item.OutputKey == "Marker");
            await Assert.That(output?.OutputValue).IsEqualTo(resource.Name);
        }
    }

    private static Task CompletionOf(IAWSResource resource) => resource.ProvisioningTaskCompletionSource?.Task
        ?? throw new InvalidOperationException($"AWS did not initialize provisioning for '{resource.Name}'.");

    private static CdkStack CreateStack(Constructs.Construct scope, string name)
    {
        var stack = new CdkStack(scope, name, new StackProps { Synthesizer = new BootstraplessSynthesizer() });
        _ = new CfnResource(stack, "Queue", new CfnResourceProps { Type = "AWS::SQS::Queue" });
        _ = new CfnOutput(stack, "Marker", new CfnOutputProps { Value = name });
        return stack;
    }
}
