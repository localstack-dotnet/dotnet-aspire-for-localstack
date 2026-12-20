using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Azure.Floci;

internal sealed class FlociAzureHealthCheck(IHttpClientFactory httpClientFactory, Uri uri) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var httpClient = httpClientFactory.CreateClient(FlociAzureConfigurationKeys.HealthClientName);
            using var response = await httpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("Floci Azure is healthy.")
                : HealthCheckResult.Unhealthy("Floci Azure is unhealthy.");
        }
        catch (HttpRequestException ex)
        {
            return HealthCheckResult.Unhealthy("Floci Azure health check failed: network error.", ex);
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            return HealthCheckResult.Unhealthy("Floci Azure health check timed out.", ex);
        }
        catch (IOException ex)
        {
            return HealthCheckResult.Unhealthy("Floci Azure is starting up.", ex);
        }
    }
}
