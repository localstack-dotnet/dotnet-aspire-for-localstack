using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Azure.LocalStack;

/// <summary>
/// Replaces stock Azure Storage child health checks on LocalStack Azure so Aspire's default
/// <c>DefaultAzureCredential</c> path never runs developer fallback or public MSAL instance discovery.
/// LocalStack Azure <c>2026.12.0</c> does not expose a native Managed Identity route.
/// </summary>
internal sealed class LocalStackAzureUnsupportedHealthCheck(string emulatorName, string childResourceName) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Unhealthy(
            $"Adopted Azure resource '{childResourceName}' on LocalStack Azure '{emulatorName}' has no local Managed Identity route for AppHost health checks on localstack/localstack-azure:{LocalStackAzureContainerImageTags.Tag}; DefaultAzureCredential fallback is blocked."));
}
