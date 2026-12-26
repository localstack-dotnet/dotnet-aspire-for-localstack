using Aspire.Hosting.LocalStack.Shared;
using Azure.Core;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureCompositionTests
{
    [Test]
    public async Task An_Activation_Token_That_Is_Not_Secret_Is_Refused()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var localStack = builder.AddLocalStackForAzure("azure");
        var parameter = builder.AddParameter("token", "any");

        await Assert.That(() => localStack.WithAuthToken(parameter)).ThrowsExactly<ArgumentException>();
    }

    [Test]
    [Arguments("ls+ls")]
    [Arguments("floci+floci")]
    [Arguments("ls+floci")]
    public async Task Invalid_Composition_Stops_Before_Provisioning_When_Two_Azure_Backends_Are_Enabled(string pair)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var credentialRecorder = new RecordingTokenCredentialProvider();
        builder.Services.AddSingleton<ITokenCredentialProvider>(credentialRecorder);
        builder.AddAzureStorage("storage");

        string firstName;
        string secondName;
        switch (pair)
        {
            case "ls+ls":
                firstName = builder.AddLocalStackForAzure("ls-one").Resource.Name;
                secondName = builder.AddLocalStackForAzure("ls-two").Resource.Name;
                break;
            case "floci+floci":
                firstName = builder.AddFlociForAzure("floci-one").Resource.Name;
                secondName = builder.AddFlociForAzure("floci-two").Resource.Name;
                break;
            default:
                firstName = builder.AddLocalStackForAzure("ls-one").Resource.Name;
                secondName = builder.AddFlociForAzure("floci-two").Resource.Name;
                break;
        }

        await using var app = builder.Build();

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(
            () => AzureTestApplicationBuilder.PublishBeforeStartAsync(app));

        await Assert.That(error!.Message).Contains($"'{firstName}'").And.Contains($"'{secondName}'");
        await Assert.That(credentialRecorder.RequestCount).IsEqualTo(0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Invalid_Composition_Stops_Before_Provisioning_With_CommunityToolkit_Floci_Azure(bool useSubclass)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var credentialRecorder = new RecordingTokenCredentialProvider();
        builder.Services.AddSingleton<ITokenCredentialProvider>(credentialRecorder);
        builder.AddFlociForAzure("floci-az");
        var toolkitName = useSubclass
            ? builder.AddResource(new DerivedFlociAzureResource("derived-toolkit-az")).Resource.Name
            : builder.AddFlociAzure("toolkit-az").Resource.Name;
        builder.AddAzureStorage("storage");

        await using var app = builder.Build();

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(
            () => AzureTestApplicationBuilder.PublishBeforeStartAsync(app));

        await Assert.That(error!.Message)
            .Contains("'floci-az'")
            .And.Contains($"'{toolkitName}'")
            .And.Contains("one Azure emulator");
        await Assert.That(credentialRecorder.RequestCount).IsEqualTo(0);
    }

    [Test]
    public async Task Toolkit_Aws_And_Gcp_Emulators_Are_Allowed_Alongside_An_Enabled_Azure_Emulator()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddFlociForAzure("floci-az");
        builder.AddFlociAws("toolkit-aws");
        builder.AddFlociGcp("toolkit-gcp");
        builder.AddAzureStorage("storage");

        await using var app = builder.Build();

        await Assert.That(() => AzureTestApplicationBuilder.PublishBeforeStartAsync(app)).ThrowsNothing();
    }

    [Test]
    public async Task Invalid_Composition_Stops_Before_Provisioning_On_Deliberate_Unadopted_Bicep_Resource()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var credentialRecorder = new RecordingTokenCredentialProvider();
        builder.Services.AddSingleton<ITokenCredentialProvider>(credentialRecorder);
        builder.AddFlociForAzure("floci-az");
        var adopted = builder.AddAzureStorage("adopted-storage");

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        // Simulate a deliberate unadopted Bicep resource introduced after builder-phase classification
        // before the orchestrator starts DCP and Azure provisioning.
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var unadopted = new AzureBicepResource("unadopted-bicep", templateString: "param location string");
        model.Resources.Add(unadopted);

        var guard = app.Services.GetRequiredService<AzurePreOrchestratorGuard>();
        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => guard.StartAsync(CancellationToken.None));

        await Assert.That(error!.Message)
            .Contains("'unadopted-bicep'")
            .And.Contains("'floci-az'")
            .And.DoesNotContain($"'{adopted.Resource.Name}'");
        await Assert.That(credentialRecorder.RequestCount).IsEqualTo(0);
    }

    [Test]
    public async Task Concurrent_Hosted_Startup_Is_Rejected_When_An_Azure_Emulator_Is_Enabled()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.Services.Configure<HostOptions>(static options => options.ServicesStartConcurrently = true);
        builder.AddFlociForAzure("floci-az");
        await using var app = builder.Build();

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(
            () => AzureTestApplicationBuilder.PublishBeforeStartAsync(app));

        await Assert.That(error!.Message)
            .Contains("'floci-az'")
            .And.Contains(nameof(HostOptions.ServicesStartConcurrently))
            .And.Contains("Aspire:Hosting:Floci:Azure:Enabled=false");
    }

    [Test]
    public async Task PreOrchestrator_Guard_Is_Registered_Before_The_Real_Aspire_Orchestrator()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddFlociForAzure("floci-az");
        await using var app = builder.Build();

        var services = app.Services.GetServices<IHostedService>().ToList();
        var guardIndex = services.FindIndex(static service => service is AzurePreOrchestratorGuard);
        var orchestratorIndex = services.FindIndex(static service =>
            string.Equals(service.GetType().FullName, PreOrchestratorHostedService.AspireOrchestratorHostService, StringComparison.Ordinal));

        await Assert.That(guardIndex).IsGreaterThanOrEqualTo(0);
        await Assert.That(orchestratorIndex).IsGreaterThan(guardIndex);
    }

    private sealed class DerivedFlociAzureResource(string name) : FlociAzureContainerResource(name);

    private sealed class RecordingTokenCredentialProvider : ITokenCredentialProvider
    {
        private int _requestCount;

        public int RequestCount => Volatile.Read(ref _requestCount);

        public TokenCredential TokenCredential
        {
            get
            {
                Interlocked.Increment(ref _requestCount);
                throw new InvalidOperationException("Credential must not be acquired when composition is rejected.");
            }
        }
    }
}
