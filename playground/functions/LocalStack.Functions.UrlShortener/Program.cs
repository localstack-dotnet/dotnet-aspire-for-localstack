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
builder.Services.AddHostedService<TableCreator>();

await builder.Build().RunAsync().ConfigureAwait(false);
