using Aspire.Hosting.LocalStack.Azure.Ats;
using Aspire.Hosting.LocalStack.Shared;
using Azure;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureBridgeTests
{
    [Test]
    [Arguments("The Azure emulator is not part of your LocalStack license.",
        "the LocalStack license behind the activation token does not include the Azure emulator. Use a license that includes it, or AddFlociForAzure")]
    [Arguments("This operation is not implemented.", "ARM deployment rejected with HTTP 501")]
    [Arguments("Resource not found.", "the emulator could not deploy the template; the log of the resource says why", 200)]
    public async Task A_Refused_Deployment_Names_The_Reason(string answer, string reason, int status = 501)
    {
        var refused = new RequestFailedException(status, answer, "NotImplemented", innerException: null);

        await Assert.That(AzureProvisioningObserver.FormatSanitizedCause(new InvalidOperationException("Unable to provision.", refused))).IsEqualTo(reason);
    }

    [Test]
    [Arguments("localstack")]
    [Arguments("floci")]
    public async Task Only_Eligible_Resources_Are_Adopted(string backendKind)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.Services.AddHealthChecks().AddCheck("existing-user-check", static () => HealthCheckResult.Healthy());

        var storageBefore = builder.AddAzureStorage("storage-before");
        var blobsBefore = storageBefore.AddBlobs("blobs-before");

        var azurite = builder.AddAzureStorage("storage-azurite").RunAsEmulator();
        var blobsAzurite = azurite.AddBlobs("blobs-azurite");

        if (backendKind == "localstack")
        {
            builder.AddLocalStackForAzure("ls-az");
        }
        else
        {
            builder.AddFlociForAzure("floci-az");
        }

        var storageAfter = builder.AddAzureStorage("storage-after");
        var blobsAfter = storageAfter.AddBlobs("blobs-after");
        var unrelated = builder.AddContainer("redis", "redis:7").WithHealthCheck("existing-user-check");
        builder.AddAzureStorage("storage-that-aspire-runs-itself").WithAnnotation(new EmulatorResourceAnnotation());
        var customEmulatorAnnotated = builder.AddAzureStorage("storage-custom-emulator-annotation")
            .WithAnnotation(new CustomUnrelatedEmulatorAnnotation());

        await using var app = builder.Build();

        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);
        // Repeat the pass and verify idempotency: no duplicate annotations or work.
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var adoptedNames = model.Resources
            .Where(static resource => resource.HasAnnotationOfType<AzureAdoptedResourceAnnotation>())
            .Select(static resource => resource.Name)
            .ToArray();

        await Assert.That(adoptedNames).IsEquivalentTo(
            ["storage-before", "storage-after", "storage-custom-emulator-annotation"],
            CollectionOrdering.Matching);

        foreach (var adopted in new IResource[] { storageBefore.Resource, storageAfter.Resource, customEmulatorAnnotated.Resource })
        {
            var annotations = adopted.Annotations.OfType<AzureAdoptedResourceAnnotation>().ToArray();
            await Assert.That(annotations).HasSingleItem();
        }

        // Preserve Azurite, child references, unrelated container and existing user check.
        await Assert.That(azurite.Resource.IsContainer()).IsTrue();
        await Assert.That(azurite.Resource.HasAnnotationOfType<AzureAdoptedResourceAnnotation>()).IsFalse();
        await Assert.That(blobsAzurite.Resource.Parent).IsSameReferenceAs(azurite.Resource);
        await Assert.That(blobsBefore.Resource.Parent).IsSameReferenceAs(storageBefore.Resource);
        await Assert.That(blobsAfter.Resource.Parent).IsSameReferenceAs(storageAfter.Resource);
        await Assert.That(unrelated.Resource.HasAnnotationOfType<AzureAdoptedResourceAnnotation>()).IsFalse();
        await Assert.That(unrelated.Resource.Annotations.OfType<HealthCheckAnnotation>().Select(static hc => hc.Key))
            .Contains("existing-user-check");

        var healthOptions = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        await Assert.That(healthOptions.Registrations.Select(static r => r.Name)).Contains("existing-user-check");
    }

    [Test]
    [Arguments("localstack")]
    [Arguments("floci")]
    public async Task Disabled_And_Publish_Preserve_The_Original_Model(string backendKind)
    {
        var baselineBuilder = AzureTestApplicationBuilder.CreateRunBuilder();
        var baselineStorage = baselineBuilder.AddAzureStorage("storage");
        var baselineBlobs = baselineStorage.AddBlobs("blobs");
        baselineBuilder.AddContainer("worker", "unused-image").WithReference(baselineBlobs);
        var baselineBicep = baselineStorage.Resource.GetBicepTemplateString();
        await using var baselineApp = baselineBuilder.Build();
        var baselineResourceNames = baselineApp.Services.GetRequiredService<DistributedApplicationModel>()
            .Resources.Select(static r => r.Name).ToArray();
        var baselineCredentialProviderType = baselineApp.Services.GetRequiredService<ITokenCredentialProvider>().GetType();

        // Disabled in run mode
        var disabledBuilder = AzureTestApplicationBuilder.CreateRunBuilder();
        disabledBuilder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "disabled-probe-token";
        var disabledStorage = disabledBuilder.AddAzureStorage("storage");
        var disabledBlobs = disabledStorage.AddBlobs("blobs");
        var disabledWorker = disabledBuilder.AddContainer("worker", "unused-image").WithReference(disabledBlobs);
        var isEnabled = false;

        if (backendKind == "localstack")
        {
            var handle = disabledBuilder.AddLocalStackForAzure("ls-az", options => options.WithEnabled(false));
            isEnabled = handle.Resource.IsEnabled;
            disabledWorker.WithReference(handle);
        }
        else
        {
            var handle = disabledBuilder.AddFlociForAzure("floci-az", options => options.WithEnabled(false));
            isEnabled = handle.Resource.IsEnabled;
            disabledWorker.WithReference(handle);
        }

        await using var disabledApp = disabledBuilder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(disabledApp);

        var disabledModel = disabledApp.Services.GetRequiredService<DistributedApplicationModel>();
        await Assert.That(isEnabled).IsFalse();
        await Assert.That(disabledModel.Resources.Select(static r => r.Name))
            .IsEquivalentTo(baselineResourceNames, CollectionOrdering.Matching);
        await Assert.That(disabledModel.Resources.OfType<ParameterResource>()).IsEmpty();
        await Assert.That(disabledStorage.Resource.HasAnnotationOfType<AzureAdoptedResourceAnnotation>()).IsFalse();
        await Assert.That(disabledWorker.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        await Assert.That(disabledStorage.Resource.GetBicepTemplateString()).IsEqualTo(baselineBicep);
        await Assert.That(disabledApp.Services.GetRequiredService<ITokenCredentialProvider>().GetType())
            .IsEqualTo(baselineCredentialProviderType);
        await Assert.That(disabledApp.Services.GetServices<IHostedService>().OfType<AzurePreOrchestratorGuard>()).IsEmpty();

        // Enabled declaration in publish mode
        var publishBuilder = AzureTestApplicationBuilder.CreatePublishBuilder();
        publishBuilder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "publish-probe-token";
        var publishStorage = publishBuilder.AddAzureStorage("storage");
        var publishBlobs = publishStorage.AddBlobs("blobs");
        var publishWorker = publishBuilder.AddContainer("worker", "unused-image").WithReference(publishBlobs);

        if (backendKind == "localstack")
        {
            var handle = publishBuilder.AddLocalStackForAzure("ls-az");
            publishWorker.WithReference(handle);
        }
        else
        {
            var handle = publishBuilder.AddFlociForAzure("floci-az");
            publishWorker.WithReference(handle);
        }

        await using var publishApp = publishBuilder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(publishApp);

        var publishModel = publishApp.Services.GetRequiredService<DistributedApplicationModel>();
        await Assert.That(publishModel.Resources.OfType<LocalStackAzureResource>()).IsEmpty();
        await Assert.That(publishModel.Resources.OfType<FlociAzureResource>()).IsEmpty();
        await Assert.That(publishModel.Resources.OfType<ParameterResource>()).IsEmpty();
        await Assert.That(publishStorage.Resource.HasAnnotationOfType<AzureAdoptedResourceAnnotation>()).IsFalse();
        await Assert.That(publishWorker.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        await Assert.That(publishStorage.Resource.GetBicepTemplateString()).IsEqualTo(baselineBicep);
        await Assert.That(publishApp.Services.GetRequiredService<ITokenCredentialProvider>().GetType())
            .IsEqualTo(baselineCredentialProviderType);
        await Assert.That(publishApp.Services.GetServices<IHostedService>().OfType<AzurePreOrchestratorGuard>()).IsEmpty();
    }

    [Test]
    public async Task Nested_Configuration_Keys_Bind_Independently_For_Each_Azure_Vendor()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.Configuration["Aspire:Hosting:LocalStack:Azure:Enabled"] = "false";
        builder.Configuration["Aspire:Hosting:Floci:Azure:Enabled"] = "true";

        var localStack = builder.AddLocalStackForAzure("ls-az");
        var floci = builder.AddFlociForAzure("floci-az");

        await Assert.That(localStack.Resource.IsEnabled).IsFalse();
        await Assert.That(floci.Resource.IsEnabled).IsTrue();
        await Assert.That(builder.Resources.OfType<LocalStackAzureResource>()).IsEmpty();
        await Assert.That(builder.Resources.OfType<FlociAzureResource>().Select(static r => r.Name))
            .IsEquivalentTo(["floci-az"], CollectionOrdering.Matching);

        var builder2 = AzureTestApplicationBuilder.CreateRunBuilder();
        builder2.Configuration["Aspire:Hosting:LocalStack:Azure:Enabled"] = "true";
        builder2.Configuration["Aspire:Hosting:Floci:Azure:Enabled"] = "false";

        var localStack2 = builder2.AddLocalStackForAzure("ls-az");
        var floci2 = builder2.AddFlociForAzure("floci-az");

        await Assert.That(localStack2.Resource.IsEnabled).IsTrue();
        await Assert.That(floci2.Resource.IsEnabled).IsFalse();
        await Assert.That(builder2.Resources.OfType<FlociAzureResource>()).IsEmpty();
        await Assert.That(builder2.Resources.OfType<LocalStackAzureResource>().Select(static r => r.Name))
            .IsEquivalentTo(["ls-az"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Disabled_Emulator_Drops_User_Waits_And_Logs_Once_With_Its_Configuration_Key()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var logger = CaptureAppHostLogs(builder);
        var disabledLs = builder.AddLocalStackForAzure("ls-disabled", options => options.WithEnabled(false));
        var disabledFloci = builder.AddFlociForAzure("floci-disabled", options => options.WithEnabled(false));
        var unrelated = builder.AddContainer("unrelated", "unused-image");
        var worker = builder.AddContainer("worker", "unused-image")
            .WaitFor(disabledLs)
            .WaitFor(disabledFloci)
            .WaitFor(unrelated);
        await using var app = builder.Build();

        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>().Select(static w => w.Resource.Name))
            .IsEquivalentTo(["unrelated"], CollectionOrdering.Matching);

        var messages = DisabledMessages(logger);
        await Assert.That(messages).HasSingleItem();
        await Assert.That(messages[0])
            .Contains("'ls-disabled' is disabled (Aspire:Hosting:LocalStack:Azure:Enabled=false)")
            .And.Contains("'floci-disabled' is disabled (Aspire:Hosting:Floci:Azure:Enabled=false)")
            .And.Contains("Azure resources use the configured Azure account")
            .And.Contains("worker -> ls-disabled")
            .And.Contains("worker -> floci-disabled");
    }

    [Test]
    public async Task Enabled_WithReference_Adds_Wait_And_Relationship_Once()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var worker = builder.AddContainer("worker", "unused-image")
            .WithReference(floci)
            .WithReference(floci);

        var waits = worker.Resource.Annotations.OfType<WaitAnnotation>()
            .Where(wait => ReferenceEquals(wait.Resource, floci.Resource))
            .ToArray();
        var relationshipTypes = worker.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Where(rel => ReferenceEquals(rel.Resource, floci.Resource))
            .Select(static rel => rel.Type)
            .ToArray();

        await Assert.That(waits).HasSingleItem();
        await Assert.That(relationshipTypes).IsEquivalentTo(["WaitFor", "Reference"], CollectionOrdering.Matching);
        await Assert.That(typeof(IResourceWithConnectionString).IsAssignableFrom(typeof(FlociAzureResource))).IsFalse();
        await Assert.That(typeof(IResourceWithConnectionString).IsAssignableFrom(typeof(LocalStackAzureResource))).IsFalse();
    }

    [Test]
    [Arguments("localstack", true)]
    [Arguments("localstack", false)]
    [Arguments("floci", true)]
    [Arguments("floci", false)]
    public async Task The_Options_And_The_Reference_Of_TypeScript_And_Go_Follow_The_Switch(string backendKind, bool enabled)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var opposite = enabled ? "false" : "true";
        builder.Configuration["Aspire:Hosting:LocalStack:Azure:Enabled"] = opposite;
        builder.Configuration["Aspire:Hosting:Floci:Azure:Enabled"] = opposite;
        var options = new AzureEmulatorOptions { Enabled = enabled };
        var worker = builder.AddContainer("worker", "unused-image");

        if (backendKind == "localstack")
        {
            EmulatorReference.TryWithReference<LocalStackAzureResource, ContainerResource>(
                worker, builder.AddLocalStackForAzureForPolyglot("emulator", options), connectionName: null, optional: false, name: null);
        }
        else
        {
            EmulatorReference.TryWithReference<FlociAzureResource, ContainerResource>(
                worker, builder.AddFlociForAzureForPolyglot("emulator", options), connectionName: null, optional: false, name: null);
        }

        await Assert.That(builder.Resources.Any(static resource => resource.Name == "emulator")).IsEqualTo(enabled);
        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>().Any(static wait => wait.Resource.Name == "emulator")).IsEqualTo(enabled);
    }

    [Test]
    public async Task Floci_Azure_Has_No_LocalStack_Activation_Binding()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "unused-token-for-floci";
        var floci = builder.AddFlociForAzure("floci-az");
        await using var app = builder.Build();

        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        await Assert.That(app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<ParameterResource>())
            .IsEmpty();

        var env = new EnvironmentCallbackContext(builder.ExecutionContext, floci.Resource);
        foreach (var callback in floci.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await callback.Callback(env);
        }

        await Assert.That(env.EnvironmentVariables.ContainsKey("LOCALSTACK_AUTH_TOKEN")).IsFalse();
    }

    [Test]
    public async Task LocalStack_Azure_Requires_Activation_Token_For_Pinned_Image_And_Redacts_Errors()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var localStack = builder.AddLocalStackForAzure("ls-az");
        await using var app = builder.Build();

        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var capture = app.Services.GetRequiredService<LocalStackActivationImageCapture>();
        await capture.StartAsync(CancellationToken.None);

        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();
        await eventing.PublishAsync(new BeforeResourceStartedEvent(localStack.Resource, app.Services));

        var env = new EnvironmentCallbackContext(builder.ExecutionContext, localStack.Resource);
        var error = await Assert.ThrowsAsync<DistributedApplicationException>(async () =>
        {
            foreach (var callback in localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
            {
                await callback.Callback(env);
            }
        });

        await Assert.That(error!.Message)
            .Contains("ls-az")
            .And.Contains("LOCALSTACK_AUTH_TOKEN")
            .And.Contains("localstack/localstack-azure:2026.12.2");
    }

    [Test]
    public async Task A_Container_Without_Azure_Storage_Gets_No_Host_Entry()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var localStack = builder.AddLocalStackForAzure("ls-az");
        builder.AddAzureStorage("storage");
        var worker = builder.AddContainer("worker", "unused-image").WithReference(localStack);
        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var arguments = new ContainerRuntimeArgsCallbackContext([]);
        foreach (var callback in worker.Resource.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>())
        {
            await callback.Callback(arguments);
        }

        await Assert.That(arguments.Args).IsEmpty();
    }

    [Test]
    public async Task Only_A_Resource_Inside_The_Emulator_Loses_The_Link_To_The_Real_Portal(CancellationToken cancellationToken)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddFlociForAzure("azure");
        IResource inside = builder.AddAzureStorage("storage").Resource;
        IResource real = builder.AddParameter("app-registration", "any").Resource;
        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);
        using var links = app.Services.GetServices<IHostedService>().OfType<AzurePortalLinks>().Single();
        await links.StartAsync(cancellationToken);

        foreach (var resource in new[] { real, inside })
        {
            await app.ResourceNotifications.PublishUpdateAsync(resource, static snapshot => snapshot with
            {
                State = KnownResourceStates.Running,
                Urls = [new UrlSnapshot("deployment", "https://portal.azure.com/#view/any", IsInternal: false), new UrlSnapshot("own", "https://127.0.0.1/", IsInternal: false)],
            });
        }

        // The rows are read in the order of their changes, so the other one was seen before this one.
        var cleaned = await app.ResourceNotifications.WaitForResourceAsync("storage", static row => row.Snapshot.Urls is [{ Name: "own" }], cancellationToken);
        await Assert.That(cleaned.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.Running);
        await Assert.That(app.ResourceNotifications.TryGetCurrentState("app-registration", out var kept)).IsTrue();
        await Assert.That(kept!.Snapshot.Urls).Count().IsEqualTo(2);
    }

    [Test]
    public async Task LocalStack_Azure_Advertises_Its_Host_Port()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var localStack = builder.AddLocalStackForAzure("ls-az");
        var endpoint = localStack.Resource.PrimaryEndpoint.EndpointAnnotation;
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(
            KnownNetworkIdentifiers.LocalhostNetwork, new AllocatedEndpoint(endpoint, "127.0.0.1", 43210));
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(
            KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
            new AllocatedEndpoint(endpoint, "ls-az", 4566, EndpointBindingMode.SingleAddress, null, KnownNetworkIdentifiers.DefaultAspireContainerNetwork));

        var env = new EnvironmentCallbackContext(builder.ExecutionContext, localStack.Resource);
        foreach (var callback in localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await callback.Callback(env);
        }

        var advertised = await ((IValueProvider)env.EnvironmentVariables["LOCALSTACK_HOST"]).GetValueAsync(
            new ValueProviderContext { ExecutionContext = builder.ExecutionContext, Caller = localStack.Resource });
        var listens = await ((IValueProvider)env.EnvironmentVariables["GATEWAY_LISTEN"]).GetValueAsync(
            new ValueProviderContext { ExecutionContext = builder.ExecutionContext, Caller = localStack.Resource });
        await Assert.That(listens).IsEqualTo("0.0.0.0:4566,0.0.0.0:443,0.0.0.0:43210");
        await Assert.That(advertised).IsEqualTo("localhost.localstack.cloud:43210");
    }

    private static ILogger<DistributedApplication> CaptureAppHostLogs(IDistributedApplicationBuilder builder)
    {
        var logger = Substitute.For<ILogger<DistributedApplication>>();
        logger.IsEnabled(LogLevel.Information).Returns(true);
        builder.Services.AddSingleton(logger);
        return logger;
    }

    private static string[] DisabledMessages(ILogger<DistributedApplication> logger) =>
    [
        .. logger.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log) && call.GetArguments()[0] is LogLevel.Information)
            .Select(static call => call.GetArguments()[2]?.ToString())
            .OfType<string>()
            .Where(static message => message.StartsWith("Azure cloud emulator", StringComparison.Ordinal))
    ];

    /// <summary>Foundry Local is such a program: only the account has the mark of Aspire, and the app uses the model below it.</summary>
    [Test]
    public async Task A_Program_That_Aspire_Runs_On_The_Machine_And_The_App_That_Uses_It_Are_Left_Alone()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var account = builder.AddResource(new AzureBicepResource("account", templateString: string.Empty)).WithAnnotation(new EmulatorResourceAnnotation());
        var model = builder.AddResource(new ModelOnTheMachine("model", account.Resource));
        var app = builder.AddContainer("app", "unused-image").WithReference(model);
        builder.AddFlociForAzure("floci-az");
        await using var host = builder.Build();

        await AzureTestApplicationBuilder.PublishBeforeStartAsync(host);
        await host.Services.GetRequiredService<AzurePreOrchestratorGuard>().StartAsync(CancellationToken.None);

        await Assert.That(AzureModelClassifier.IsAdopted(account.Resource)).IsFalse();
        await Assert.That(AzureModelClassifier.IsAdopted(model.Resource)).IsFalse();
        await Assert.That(app.Resource.HasAnnotationOfType<AzureWorkloadAutoWiredAnnotation>()).IsFalse();
        await Assert.That(app.Resource.HasAnnotationOfType<WaitAnnotation>()).IsFalse();
    }

    private sealed class ModelOnTheMachine(string name, AzureBicepResource parent) : Resource(name), IResourceWithParent<AzureBicepResource>, IResourceWithConnectionString
    {
        public AzureBicepResource Parent => parent;

        public ReferenceExpression ConnectionStringExpression => ReferenceExpression.Create($"Endpoint=http://127.0.0.1:5273;Model={Name}");
    }

    private sealed class CustomUnrelatedEmulatorAnnotation : IResourceAnnotation;
}
