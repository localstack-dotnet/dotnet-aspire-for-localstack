using Azure.Data.Tables;
using LocalStack.Functions.UrlShortener;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// The normal clients of Azure. Nothing here knows that there is an emulator.
var builder = FunctionsApplication.CreateBuilder(args);
builder.ConfigureFunctionsWebApplication();
builder.AddServiceDefaults();
builder.AddAzureBlobServiceClient("blobs");
builder.AddAzureQueueServiceClient("queues");
builder.AddAzureTableServiceClient("tables");
var app = builder.Build();

// Aspire has no method that declares a table in the AppHost. No function runs before the tables exist.
var tables = app.Services.GetRequiredService<TableServiceClient>();
await tables.CreateTableIfNotExistsAsync(StorageNames.Links).ConfigureAwait(false);
await tables.CreateTableIfNotExistsAsync(StorageNames.Analytics).ConfigureAwait(false);

await app.RunAsync().ConfigureAwait(false);
