using Azure.Provisioning.Storage;

var builder = DistributedApplication.CreateBuilder(args);

// The declaration of the emulator is the only line that depends on a vendor.
switch (builder.Configuration["Playground:Emulator"]?.ToLowerInvariant())
{
    case null or "floci":
        builder.AddFlociForAzure("floci-azure");
        break;
    case var other:
        throw new InvalidOperationException($"Playground:Emulator is '{other}'. Use 'floci': on LocalStack Azure an app cannot sign in yet.");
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

// The page of the Lambda sample, with the Azure tables as its source.
builder.AddDotnetProject("frontend", "../../../aws/lambda/LocalStack.Lambda.Frontend/LocalStack.Lambda.Frontend.csproj")
    .WithReference(tables)
    .WithEnvironment("Frontend__Cloud", "azure")
    .WithEnvironment("ApiGateway__BaseUrl", functions.GetEndpoint("http"))
    .WithExternalHttpEndpoints()
    .WaitFor(functions);

await builder.Build().RunAsync().ConfigureAwait(false);
