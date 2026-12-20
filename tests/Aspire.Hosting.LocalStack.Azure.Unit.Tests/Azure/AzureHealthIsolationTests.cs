namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public class AzureHealthIsolationTests
{
    [Test]
    public async Task Health_Replacement_Targets_Only_Adopted_Account_And_Preserves_Azurite_And_User_Checks()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var userCheckCalls = 0;
        var adoptedReplacementCalls = 0;

        builder.Services.AddHealthChecks().AddCheck("user-neighbor-check", () =>
        {
            Interlocked.Increment(ref userCheckCalls);
            return HealthCheckResult.Healthy("user-ok");
        });

        var adoptedStorage = builder.AddAzureStorage("adopted-storage");
        var adoptedBlobs = adoptedStorage.AddBlobs("adopted-blobs");
        var azuriteStorage = builder.AddAzureStorage("azurite-storage").RunAsEmulator();
        var azuriteBlobs = azuriteStorage.AddBlobs("azurite-blobs");
        builder.AddFlociForAzure("floci-az");

        AzureHealthCheckIsolation.ReplaceRegistration(
            builder.Services,
            $"{adoptedBlobs.Resource.Name}_check",
            _ => new DelegateHealthCheck(() =>
            {
                Interlocked.Increment(ref adoptedReplacementCalls);
                return HealthCheckResult.Healthy("adopted-local-ok");
            }));

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var healthService = app.Services.GetRequiredService<HealthCheckService>();
        var adoptedReport = await healthService.CheckHealthAsync(
            reg => string.Equals(reg.Name, $"{adoptedBlobs.Resource.Name}_check", StringComparison.Ordinal));
        var userReport = await healthService.CheckHealthAsync(
            reg => string.Equals(reg.Name, "user-neighbor-check", StringComparison.Ordinal));

        var azuriteRegistration = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value.Registrations.Single(reg => string.Equals(reg.Name, $"{azuriteBlobs.Resource.Name}_check", StringComparison.Ordinal));

        await Assert.That(adoptedReport.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(adoptedReport.Entries[$"{adoptedBlobs.Resource.Name}_check"].Description).IsEqualTo("adopted-local-ok");
        await Assert.That(adoptedReplacementCalls).IsEqualTo(1);

        await Assert.That(userReport.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(userReport.Entries["user-neighbor-check"].Description).IsEqualTo("user-ok");
        await Assert.That(userCheckCalls).IsEqualTo(1);

        // Azurite's stock check registration stays untouched (still throws uninitialized connection string when invoked directly).
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(azuriteRegistration.Factory(app.Services)));
    }

    private sealed class DelegateHealthCheck(Func<HealthCheckResult> check) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(check());
    }
}
