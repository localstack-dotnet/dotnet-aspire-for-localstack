using System.Collections.Immutable;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;
using Aspire.Hosting.LocalStack.Shared;
using Azure.Core;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Asks ARM for the resources of the subscription, and each storage account for its containers, queues and tables. ARM alone is
/// not enough: Floci lists no queues and tables there. Each list asks for one page: Floci answers with everything, LocalStack with up to 5,000 names.
/// </summary>
internal static class AzureInventory
{
    internal const string StorageAccount = "Microsoft.Storage/storageAccounts";
    internal const int MaxAccountsAtOnce = 8;

    internal static readonly EmulatorService Resources = new("resources", "Azure resources", "resource", "Cube", IsRegional: false);

    private static readonly ImmutableArray<Listing> Listings =
    [
        new(new("blobs", "Blob Storage", "container", "Archive", IsRegional: false), "blob", "?comp=list", static answer => ReadXml(answer, "Container")),
        new(new("queues", "Queue Storage", "queue", "MailInbox", IsRegional: false), "queue", "?comp=list", static answer => ReadXml(answer, "Queue")),
        new(new("tables", "Table Storage", "table", "Table", IsRegional: false), "table", "Tables", ReadTables, Accept: "application/json;odata=nometadata"),
    ];

    internal static ImmutableArray<EmulatorService> Services { get; } = [.. Listings.Select(static listing => listing.Service), Resources];

    /// <param name="client">A client that reaches only the emulator.</param>
    /// <param name="emulator">The emulator.</param>
    /// <param name="cancellationToken">Ends the listing.</param>
    internal static async Task<ImmutableArray<ServiceInventory>> ReadAsync(HttpClient client, IAzureEmulatorBackend emulator, CancellationToken cancellationToken)
    {
        var resources = await ReadResourcesAsync(client, emulator, cancellationToken).ConfigureAwait(false);
        // The results are read in the loop below, so that a failure stands in each row that needs them.
        List<(string Name, Task<JsonElement> Endpoints)> accounts = [];
        foreach (var some in resources.Where(static resource => string.Equals(resource.Kind, StorageAccount, StringComparison.OrdinalIgnoreCase)).Chunk(MaxAccountsAtOnce))
        {
            var reads = Array.ConvertAll(some, account => ReadEndpointsAsync(client, emulator, account, cancellationToken));
            accounts.AddRange(some.Zip(reads, static (account, read) => (account.Name, read)));
            Task answered = Task.WhenAll(reads);
            await answered.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        var storageToken = accounts.Count == 0 ? null : AdoptedStorageChildHealthCheck.AcquireTokenAsync(emulator, client, cancellationToken);

        List<ServiceInventory> inventory = [new(Resources, resources)];
        foreach (var listing in Listings)
        {
            List<InventoryItem> items = [];
            List<string> failures = [];
            foreach (var (account, endpoints) in accounts)
            {
                try
                {
                    var accountEndpoints = await endpoints.ConfigureAwait(false);
                    var address = Address(emulator, accountEndpoints, listing.Endpoint, account);
                    var token = await storageToken!.ConfigureAwait(false);
                    var answer = await GetAsync(client, new Uri($"{address}/{listing.Query}"), token, cancellationToken, listing.Accept).ConfigureAwait(false);
                    items.AddRange(listing.Read(answer).Select(name => new InventoryItem(listing.Service.Kind, $"{account}/{name}", $"{address}/{name}")));
                }
                catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
                {
                    failures.Add($"{account}: {failure.Message}");
                }
            }

            inventory.Add(new ServiceInventory(listing.Service, [.. items], failures.Count == 0 ? null : string.Join(' ', failures)));
        }

        return [.. inventory];
    }

    /// <summary>Finds a service of a storage account.</summary>
    internal static async Task<AzureStorageService> FindServiceAsync(HttpClient client, IAzureEmulatorBackend emulator, string account, string service, CancellationToken cancellationToken)
    {
        var resources = await ReadResourcesAsync(client, emulator, cancellationToken).ConfigureAwait(false);
        var found = resources.Single(resource => resource.Name == account && string.Equals(resource.Kind, StorageAccount, StringComparison.OrdinalIgnoreCase));
        var endpoints = await ReadEndpointsAsync(client, emulator, found, cancellationToken).ConfigureAwait(false);
        var address = Address(emulator, endpoints, service, account);
        var token = await AdoptedStorageChildHealthCheck.AcquireTokenAsync(emulator, client, cancellationToken).ConfigureAwait(false);
        return new AzureStorageService(address, token);
    }

    private static async Task<ImmutableArray<InventoryItem>> ReadResourcesAsync(HttpClient client, IAzureEmulatorBackend emulator, CancellationToken cancellationToken)
    {
        var answer = await AskArmAsync(client, emulator, $"/subscriptions/{emulator.DefaultSubscriptionId}/resources?api-version=2021-04-01", cancellationToken).ConfigureAwait(false);
        return [.. answer.GetProperty("value").EnumerateArray().Select(static resource => new InventoryItem(Text(resource, "type"), Text(resource, "name"), Text(resource, "id")))];
    }

    private static async Task<JsonElement> ReadEndpointsAsync(HttpClient client, IAzureEmulatorBackend emulator, InventoryItem account, CancellationToken cancellationToken)
    {
        var answer = await AskArmAsync(client, emulator, $"{account.Address}?api-version=2023-05-01", cancellationToken).ConfigureAwait(false);
        return answer.GetProperty("properties").GetProperty("primaryEndpoints");
    }

    private static string Address(IAzureEmulatorBackend emulator, JsonElement endpoints, string service, string account) =>
        emulator.TranslateAdvertisedStorageEndpoint(Text(endpoints, service), account).AbsoluteUri.TrimEnd('/');

    private static async Task<JsonElement> AskArmAsync(HttpClient client, IAzureEmulatorBackend emulator, string path, CancellationToken cancellationToken)
    {
        var credential = new AzureSyntheticCredentialProvider(emulator.ArmAudience);
        var token = await credential.GetTokenAsync(new TokenRequestContext([$"{emulator.ArmAudience}/.default"]), cancellationToken).ConfigureAwait(false);
        var answer = await GetAsync(client, new Uri(emulator.GetLocalArmEndpoint(), path), token.Token, cancellationToken).ConfigureAwait(false);
        return JsonElement.Parse(answer);
    }

    private static async Task<string> GetAsync(HttpClient client, Uri address, string token, CancellationToken cancellationToken, string? accept = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (accept is not null)
        {
            request.Headers.Accept.ParseAdd(accept);
        }

        request.Headers.Add("x-ms-version", AdoptedStorageChildHealthCheck.StorageApiVersion);
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IEnumerable<string> ReadXml(string answer, string element) => XDocument.Parse(answer).Descendants(element).Select(static entry => entry.Element("Name")!.Value);

    private static IEnumerable<string> ReadTables(string answer) => JsonElement.Parse(answer).GetProperty("value").EnumerateArray().Select(static table => Text(table, "TableName"));

    private static string Text(JsonElement entry, string property) => entry.GetProperty(property).GetString()!;

    /// <param name="Service">The row.</param>
    /// <param name="Endpoint">The name of the service in the addresses of an account.</param>
    /// <param name="Query">Asks for the list, behind the address of the service.</param>
    /// <param name="Read">Reads the names.</param>
    /// <param name="Accept">The form of the answer, where the service has more than one. LocalStack refuses a list of forms.</param>
    private sealed record Listing(EmulatorService Service, string Endpoint, string Query, Func<string, IEnumerable<string>> Read, string? Accept = null);
}
