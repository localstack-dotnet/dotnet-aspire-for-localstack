using System.Collections.Immutable;
using System.Net;
using Aspire.Hosting.LocalStack.Shared;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureInventoryTests
{
    [Test]
    public async Task An_Account_That_Does_Not_Answer_Hides_Neither_The_Others_Nor_Itself(CancellationToken cancellationToken)
    {
        var emulator = StartedEmulator();
        const string storage = "core.azure.localhost.localstack.cloud:43210/";
        using var handler = new AnswerHandler(static address => Task.FromResult(address switch
        {
            _ when address.Contains("/metadata/identity/", StringComparison.Ordinal) => """{"access_token":"any"}""",
            _ when address.EndsWith("/resources?api-version=2021-04-01", StringComparison.Ordinal) => """{"value":[{"id":"/a/good","name":"good","type":"Microsoft.Storage/storageAccounts"},{"id":"/a/bad","name":"bad","type":"Microsoft.Storage/storageAccounts"},{"id":"/v/keys","name":"keys","type":"Microsoft.KeyVault/vaults"}]}""",
            _ when address.Contains("/a/good?", StringComparison.Ordinal) => $$"""{"properties":{"primaryEndpoints":{"blob":"https://good.blob.{{storage}}","queue":"https://good.queue.{{storage}}","table":"https://good.table.{{storage}}" } } }""",
            $"https://good.blob.{storage}?comp=list" => "<EnumerationResults><Containers><Container><Name>uploads</Name></Container></Containers></EnumerationResults>",
            $"https://good.queue.{storage}?comp=list" => "<EnumerationResults><Queues /></EnumerationResults>",
            $"https://good.table.{storage}Tables" => """{"value":[{"TableName":"Urls"}]}""",
            _ => null,
        }));
        using var client = new HttpClient(handler);

        var inventory = await AzureInventory.ReadAsync(client, emulator, cancellationToken);

        const string failure = "bad: Response status code does not indicate success: 500 (Internal Server Error).";
        await Assert.That(inventory.Select(static service => $"{service.Service.Key}: {service.CountWithNames(null)}")).IsEquivalentTo(
        [
            "resources: 3 resources: good (Microsoft.Storage/storageAccounts), bad (Microsoft.Storage/storageAccounts), keys (Microsoft.KeyVault/vaults)",
            $"blobs: 1 container: good/uploads. Not everything could be listed: {failure}",
            $"queues: Could not be listed: {failure}",
            $"tables: 1 table: good/Urls. Not everything could be listed: {failure}",
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Timeout(60_000)]
    public async Task Many_Accounts_Are_Not_Asked_All_At_Once(CancellationToken cancellationToken)
    {
        const int accountCount = 30;
        var open = 0;
        var mostOpen = 0;
        using var answers = new SemaphoreSlim(0);
        using var handler = new AnswerHandler(async address =>
        {
            if (address.Contains("/metadata/identity/", StringComparison.Ordinal))
            {
                return """{"access_token":"any"}""";
            }

            if (address.EndsWith("/resources?api-version=2021-04-01", StringComparison.Ordinal))
            {
                var accounts = Enumerable.Range(1, accountCount).Select(static number => $$"""{"id":"/a/{{number}}","name":"account{{number}}","type":"Microsoft.Storage/storageAccounts"}""");
                return $$"""{"value":[{{string.Join(',', accounts)}}]}""";
            }

            mostOpen = Math.Max(mostOpen, Interlocked.Increment(ref open));
            await answers.WaitAsync(cancellationToken);
            Interlocked.Decrement(ref open);
            return null;
        });
        using var client = new HttpClient(handler);

        var inventory = await ReadWhileNobodyAnswersAsync(client, answers, accountCount, cancellationToken);

        await Assert.That(mostOpen).IsEqualTo(AzureInventory.MaxAccountsAtOnce);
        await Assert.That(inventory.Single(static service => service.Service.Key is "blobs").Failure).Contains("account1:").And.Contains("account30:");
    }

    [Test]
    public async Task A_Command_Offers_What_Could_Be_Listed_And_Fails_Only_When_That_Is_Nothing(CancellationToken cancellationToken)
    {
        var service = AzureInventory.Services.Single(static service => service.Key is "queues");

        var partly = await LoadChoicesAsync(new ServiceInventory(service, [new(service.Kind, "good/orders", "any")], "bad: no answer"), cancellationToken);

        await Assert.That(partly.Options!.Select(static option => option.Key)).IsEquivalentTo(["good/orders"], CollectionOrdering.Matching);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LoadChoicesAsync(new ServiceInventory(service, [], "bad: no answer"), cancellationToken));
        await Assert.That(error!.Message).Contains("bad: no answer");
    }

    [Test]
    [Arguments("Floci", true)]
    [Arguments("LocalStack", true)]
    [Arguments("Floci", false)]
    [Arguments("LocalStack", false)]
    public async Task The_Setting_Decides_About_The_Rows_And_Not_About_The_Command(string vendor, bool showResources)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.Configuration[$"Aspire:Hosting:{vendor}:Azure:ShowResources"] = showResources.ToString();
        ContainerResource emulator = vendor is "Floci" ? builder.AddFlociForAzure("azure").Resource : builder.AddLocalStackForAzure("azure").Resource;
        await using var app = builder.Build();

        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        await Assert.That(builder.Services.Any(static service => service.ImplementationType == typeof(EmulatorInventoryRows))).IsEqualTo(showResources);
        await Assert.That(app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<EmulatorServiceRow>().Select(static row => row.Name))
            .IsEquivalentTo(showResources ? ["azure-blobs", "azure-queues", "azure-tables", "azure-resources"] : Array.Empty<string>(), CollectionOrdering.Matching);
        await Assert.That(emulator.Annotations.OfType<ResourceCommandAnnotation>().Any(static command => command.Name is EmulatorInventory.CommandName)).IsTrue();
    }

    /// <summary>The first answer comes only after the listing has sent every request that it sends without waiting for one.</summary>
    private static async Task<ImmutableArray<ServiceInventory>> ReadWhileNobodyAnswersAsync(HttpClient client, SemaphoreSlim answers, int count, CancellationToken cancellationToken)
    {
        var reading = AzureInventory.ReadAsync(client, StartedEmulator(), cancellationToken);
        answers.Release(count);
        return await reading;
    }

    private static LocalStackAzureResource StartedEmulator()
    {
        var emulator = AzureTestApplicationBuilder.CreateRunBuilder().AddLocalStackForAzure("azure").Resource;
        var endpoint = emulator.PrimaryEndpoint.EndpointAnnotation;
        endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "127.0.0.1", 43210);
        return emulator;
    }

    private static async Task<InteractionInput> LoadChoicesAsync(ServiceInventory inventory, CancellationToken cancellationToken)
    {
        var input = EmulatorCommands.Choice(new EmulatorThatHolds(inventory), inventory.Service.Kind, inventory.Service.Key, inventory.Service.Kind);
        await using var services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
        await input.DynamicLoading!.LoadCallback(new LoadInputContext
        {
            Input = input,
            AllInputs = new InteractionInputCollection([input]),
            Services = services,
            CancellationToken = cancellationToken,
        });
        return input;
    }

    private sealed class EmulatorThatHolds(ServiceInventory inventory) : Resource("azure"), ICloudEmulator
    {
        public ImmutableArray<EmulatorService> KnownServices => AzureInventory.Services;

        public string? Region => null;

        public bool IsEnabled => true;

        public bool ShowResources => true;

        public string BackendDisplayName => Name;

        public string EnabledConfigurationKey => string.Empty;

        public Task<HttpClient> ConnectAsync(IHttpClientFactory clients, CancellationToken cancellationToken) => Task.FromResult(clients.CreateClient());

        public Task<ImmutableArray<ServiceInventory>> ReadInventoryAsync(HttpClient client, CancellationToken cancellationToken) => Task.FromResult(ImmutableArray.Create(inventory));

        public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent) => throw new NotSupportedException();
    }

    private sealed class AnswerHandler(Func<string, Task<string?>> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await answer(request.RequestUri!.AbsoluteUri) is { } text
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) }
                : new HttpResponseMessage(HttpStatusCode.InternalServerError);
    }
}
