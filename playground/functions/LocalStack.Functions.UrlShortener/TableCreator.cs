using Azure.Data.Tables;
using Microsoft.Extensions.Hosting;

namespace LocalStack.Functions.UrlShortener;

/// <summary>Creates the two tables before the first function runs. Aspire has no method that declares a table in the AppHost.</summary>
internal sealed class TableCreator(TableServiceClient tables) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await tables.CreateTableIfNotExistsAsync(StorageNames.Links, cancellationToken).ConfigureAwait(false);
        await tables.CreateTableIfNotExistsAsync(StorageNames.Analytics, cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
