using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Replaces only the health check registration belonging to an adopted Azure child resource,
/// preserving neighboring user checks and per-service emulator checks such as Azurite.
/// </summary>
internal static class AzureHealthCheckIsolation
{
    internal static void ReplaceRegistration(
        IServiceCollection services,
        string healthCheckName,
        Func<IServiceProvider, IHealthCheck> replacementFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(healthCheckName);
        ArgumentNullException.ThrowIfNull(replacementFactory);

        services.PostConfigure<HealthCheckServiceOptions>(options =>
            ReplaceRegistration(options, healthCheckName, replacementFactory));
    }

    internal static bool ReplaceRegistration(
        HealthCheckServiceOptions options,
        string healthCheckName,
        Func<IServiceProvider, IHealthCheck> replacementFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(healthCheckName);
        ArgumentNullException.ThrowIfNull(replacementFactory);

        var existing = options.Registrations.FirstOrDefault(
            registration => string.Equals(registration.Name, healthCheckName, StringComparison.Ordinal));
        if (existing is null)
        {
            return false;
        }

        options.Registrations.Remove(existing);
        options.Registrations.Add(new HealthCheckRegistration(
            existing.Name,
            replacementFactory,
            existing.FailureStatus,
            existing.Tags,
            existing.Timeout));
        return true;
    }
}
