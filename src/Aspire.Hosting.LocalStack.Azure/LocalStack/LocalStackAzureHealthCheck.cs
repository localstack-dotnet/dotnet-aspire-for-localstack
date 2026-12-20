using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Azure.LocalStack;

internal sealed class LocalStackAzureHealthCheck(IHttpClientFactory httpClientFactory, Uri uri) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var httpClient = httpClientFactory.CreateClient(LocalStackAzureConfigurationKeys.HealthClientName);
            using var response = await httpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("LocalStack Azure is healthy.")
                : HealthCheckResult.Unhealthy("LocalStack Azure is unhealthy.");
        }
        catch (HttpRequestException ex)
        {
            return HealthCheckResult.Unhealthy("LocalStack Azure health check failed: network error.", ex);
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            return HealthCheckResult.Unhealthy("LocalStack Azure health check timed out.", ex);
        }
        catch (IOException ex)
        {
            return HealthCheckResult.Unhealthy("LocalStack Azure is starting up.", ex);
        }
    }
}
