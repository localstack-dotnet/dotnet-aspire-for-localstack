using Azure.Provisioning.Storage;

var builder = DistributedApplication.CreateBuilder(args);

// The declaration of the emulator is the only line that depends on a vendor.
switch (builder.Configuration["Playground:Emulator"]?.ToLowerInvariant())
{
    case null or "floci":
        builder.AddFlociForAzure("floci-azure");
        break;
    case var other:
        throw new InvalidOperationException($"Playground:Emulator is '{other}'. Use 'floci': this example was not tried on LocalStack Azure.");
}

// From here on, everything is the same with real Azure.
// Where "aspire deploy" puts the two apps. It does nothing when you run the AppHost.
builder.AddAzureContainerAppEnvironment("apps");

var storage = builder.AddAzureStorage("storage");
storage.AddBlobContainer("qr-codes");
storage.AddQueue("qr-jobs");
storage.AddQueue("url-analytics-events");
var tables = storage.AddTables("tables");

var functions = builder.AddAzureFunctionsProject("functions", "../LocalStack.Functions.UrlShortener/LocalStack.Functions.UrlShortener.csproj")
    .WithHostStorage(storage)
    .WithReference(storage.AddBlobs("blobs"))
    .WithReference(storage.AddQueues("queues"))
    .WithReference(tables)
    // The three roles that Aspire gives by default, and the one that the host needs for its own storage.
    .WithRoleAssignments(storage, StorageBuiltInRole.StorageBlobDataContributor, StorageBuiltInRole.StorageQueueDataContributor,
        StorageBuiltInRole.StorageTableDataContributor, StorageBuiltInRole.StorageAccountContributor)
    .WithHttpHealthCheck("/health")
    .WithExternalHttpEndpoints();

builder.AddDotnetProject("frontend", "../LocalStack.Functions.Frontend/LocalStack.Functions.Frontend.csproj")
    .WithReference(tables)
    .WithEnvironment("Functions__BaseUrl", functions.GetEndpoint("http"))
    .WithExternalHttpEndpoints()
    .WaitFor(functions);

await builder.Build().RunAsync().ConfigureAwait(false);
