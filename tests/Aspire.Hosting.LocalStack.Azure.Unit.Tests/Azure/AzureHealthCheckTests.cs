namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public class AzureHealthCheckTests
{
    [Test]
    [Arguments("blobs", true)]
    [Arguments("container", true)]
    [Arguments("queues", true)]
    [Arguments("queue", true)]
    [Arguments("kusto-database", true)]
    [Arguments("blobs", true, true)]
    [Arguments("tables", false)]
    public async Task Only_The_Checks_Of_Aspire_Are_Replaced(string child, bool isReplaced, bool isFromUnknownLibrary = false)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var storage = builder.AddAzureStorage("storage");
        storage.AddBlobs("blobs");
        storage.AddBlobContainer("container");
        storage.AddQueues("queues");
        storage.AddQueue("queue");
        builder.AddResource(new AzureKustoReadWriteDatabaseResource("kusto-database", storage.Resource)).WithHealthCheck("kusto-database_check");

        // Aspire gives tables no check, so this name is free for the user.
        builder.Services.AddHealthChecks()
            .AddCheck("tables_check", static () => HealthCheckResult.Healthy())
            .AddCheck("kusto-database_check", static () => HealthCheckResult.Healthy());
        storage.AddTables("tables").WithHealthCheck("tables_check");
        builder.AddFlociForAzure("floci-az");
        if (isFromUnknownLibrary)
        {
            builder.Services.Configure<HealthCheckServiceOptions>(static options =>
            {
                foreach (var registration in options.Registrations)
                {
                    registration.Factory = static _ => throw new InvalidOperationException("Not replaced");
                }
            });
        }

        await using var app = builder.Build();

        var registrations = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        var check = registrations.Single(registration => registration.Name == $"{child}_check").Factory(app.Services);
        await Assert.That(check is AdoptedStorageChildHealthCheck).IsEqualTo(isReplaced);
    }

    /// <summary>Has the name of Aspire's own type. Its package is only a preview, and it brings a library with a known vulnerability.</summary>
    private sealed class AzureKustoReadWriteDatabaseResource(string name, AzureBicepResource parent) : Resource(name), IResourceWithParent<AzureBicepResource>
    {
        public AzureBicepResource Parent => parent;
    }
}
