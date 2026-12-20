#if !NET11_0_OR_GREATER
using System.Net.Http.Json;
#endif
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.LocalStack.Aws;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Floci;

internal sealed class FlociHealthCheck(IHttpClientFactory httpClientFactory, Uri uri) : IHealthCheck
{
    internal const string RegistrationNamePrefix = "floci_health";

    internal static string RegistrationName(string resourceName) => RegistrationNamePrefix + "_" + resourceName;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var httpClient = httpClientFactory.CreateClient(AwsEmulatorHealthClient.ClientName);
            using var response = await httpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Unhealthy($"Floci init endpoint returned HTTP {(int)response.StatusCode}.");
            }

            var payload = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var ready = payload?["completed"]?["ready"];
            return ready is JsonValue value && value.TryGetValue<bool>(out var isReady) && isReady
                ? HealthCheckResult.Healthy("Floci is ready.")
                : HealthCheckResult.Unhealthy("Floci has not completed ready initialization.");
        }
        catch (HttpRequestException ex)
        {
            return HealthCheckResult.Unhealthy("Floci health check failed: network error.", ex);
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            return HealthCheckResult.Unhealthy("Floci health check timed out.", ex);
        }
        catch (IOException ex)
        {
            return HealthCheckResult.Unhealthy("Floci is starting up.", ex);
        }
        catch (JsonException ex)
        {
            return HealthCheckResult.Unhealthy("Floci init endpoint returned malformed JSON.", ex);
        }
    }
}
