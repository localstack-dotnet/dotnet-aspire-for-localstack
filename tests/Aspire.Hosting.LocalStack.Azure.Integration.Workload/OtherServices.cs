using Azure.Data.Tables;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Search.Documents.Models;
using Azure.Security.KeyVault.Secrets;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Workload;

/// <summary>Writes to each service that the AppHost gave to the app and reads it back, with Aspire's standard clients. Any failure ends the app with an error.</summary>
internal static class OtherServices
{
    private static readonly (string Name, Action<IHostApplicationBuilder> AddClient, Func<IServiceProvider, string, Task<string?>> WriteAndReadAsync)[] Services =
    [
        ("queues", static builder => builder.AddAzureQueueServiceClient("queues"), static async (services, text) =>
        {
            QueueClient queue = await services.GetRequiredService<QueueServiceClient>().CreateQueueAsync(text).ConfigureAwait(false);
            await queue.SendMessageAsync(text).ConfigureAwait(false);
            QueueMessage message = await queue.ReceiveMessageAsync().ConfigureAwait(false);
            return message.MessageText;
        }),
        ("tables", static builder => builder.AddAzureTableServiceClient("tables"), static async (services, text) =>
        {
            var table = services.GetRequiredService<TableServiceClient>().GetTableClient(text);
            await table.CreateAsync().ConfigureAwait(false);
            await table.AddEntityAsync(new TableEntity("partition", "row") { ["Text"] = text }).ConfigureAwait(false);
            TableEntity stored = await table.GetEntityAsync<TableEntity>("partition", "row").ConfigureAwait(false);
            return stored.GetString("Text");
        }),
        ("vault", static builder => builder.AddAzureKeyVaultClient("vault"), static async (services, text) =>
        {
            // The AppHost declares the secret "greeting". Without it, this ends the app.
            var vault = services.GetRequiredService<SecretClient>();
            KeyVaultSecret greeting = await vault.GetSecretAsync("greeting").ConfigureAwait(false);
            await vault.SetSecretAsync(text, greeting.Value + text).ConfigureAwait(false);
            KeyVaultSecret stored = await vault.GetSecretAsync(text).ConfigureAwait(false);
            return stored.Value[greeting.Value.Length..];
        }),
        ("search", static builder => builder.AddAzureSearchClient("search"), static async (services, text) =>
        {
            var search = services.GetRequiredService<SearchIndexClient>();
            await search.CreateIndexAsync(new SearchIndex(text, [new SimpleField("id", SearchFieldDataType.String) { IsKey = true }, new SearchableField("text")])).ConfigureAwait(false);
            var documents = search.GetSearchClient(text);
            await documents.UploadDocumentsAsync([new SearchDocument { ["id"] = "1", ["text"] = text }]).ConfigureAwait(false);
            SearchDocument stored = await documents.GetDocumentAsync<SearchDocument>("1").ConfigureAwait(false);
            return stored.GetString("text");
        }),
    ];

    internal static bool IsGiven(IHostApplicationBuilder builder, string name) => builder.Configuration.GetConnectionString(name) is not null;

    internal static void AddClients(IHostApplicationBuilder builder)
    {
        foreach (var service in Services.Where(service => IsGiven(builder, service.Name)))
        {
            service.AddClient(builder);
        }
    }

    internal static async Task UseAsync(IHostApplicationBuilder builder, IServiceProvider services)
    {
        foreach (var service in Services.Where(service => IsGiven(builder, service.Name)))
        {
            // The app on the machine and the one in the container use the same services at the same time.
            var text = $"app{Guid.NewGuid():N}";

            if (await service.WriteAndReadAsync(services, text).ConfigureAwait(false) != text)
            {
                throw new InvalidOperationException($"'{service.Name}' gave back another text.");
            }
        }
    }
}
