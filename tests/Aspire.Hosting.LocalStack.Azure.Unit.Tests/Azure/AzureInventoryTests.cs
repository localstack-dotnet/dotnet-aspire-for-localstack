using System.Net;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public class AzureInventoryTests
{
    [Test]
    public async Task An_Account_That_Does_Not_Answer_Hides_Neither_The_Others_Nor_Itself(CancellationToken cancellationToken)
    {
        var emulator = AzureTestApplicationBuilder.CreateRunBuilder().AddLocalStackForAzure("azure").Resource;
        var endpoint = emulator.PrimaryEndpoint.EndpointAnnotation;
        endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "127.0.0.1", 43210);
        const string storage = "core.azure.localhost.localstack.cloud:43210/";
        using var handler = new AnswerHandler(static address => address switch
        {
            _ when address.Contains("/metadata/identity/", StringComparison.Ordinal) => """{"access_token":"any"}""",
            _ when address.EndsWith("/resources?api-version=2021-04-01", StringComparison.Ordinal) => """{"value":[{"id":"/a/good","name":"good","type":"Microsoft.Storage/storageAccounts"},{"id":"/a/bad","name":"bad","type":"Microsoft.Storage/storageAccounts"},{"id":"/v/keys","name":"keys","type":"Microsoft.KeyVault/vaults"}]}""",
            _ when address.Contains("/a/good?", StringComparison.Ordinal) => $$"""{"properties":{"primaryEndpoints":{"blob":"https://good.blob.{{storage}}","queue":"https://good.queue.{{storage}}","table":"https://good.table.{{storage}}" } } }""",
            $"https://good.blob.{storage}?comp=list" => "<EnumerationResults><Containers><Container><Name>uploads</Name></Container></Containers></EnumerationResults>",
            $"https://good.queue.{storage}?comp=list" => "<EnumerationResults><Queues /></EnumerationResults>",
            $"https://good.table.{storage}Tables" => """{"value":[{"TableName":"Urls"}]}""",
            _ => null,
        });
        using var client = new HttpClient(handler);

        var inventory = await AzureInventory.ReadAsync(client, emulator, cancellationToken);

        const string failure = "bad: Response status code does not indicate success: 500 (Internal Server Error).";
        await Assert.That(inventory.Select(static service => $"{service.Service.Key}: {service.CountWithNames(null)}")).IsEquivalentTo(
        [
            "resources: 3 resources: good (Microsoft.Storage/storageAccounts), bad (Microsoft.Storage/storageAccounts), keys (Microsoft.KeyVault/vaults)",
            $"blobs: 1 container: good/uploads. Not everything could be listed: {failure}",
            $"queues: Could not be listed: {failure}",
            $"tables: 1 table: good/Urls. Not everything could be listed: {failure}",
        ]);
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
            .IsEquivalentTo(showResources ? ["azure-blobs", "azure-queues", "azure-tables", "azure-resources"] : Array.Empty<string>());
        await Assert.That(emulator.Annotations.OfType<ResourceCommandAnnotation>().Any(static command => command.Name is EmulatorInventory.CommandName)).IsTrue();
    }

    private sealed class AnswerHandler(Func<string, string?> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request.RequestUri!.AbsoluteUri) is { } text
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) }
                : new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }
}
