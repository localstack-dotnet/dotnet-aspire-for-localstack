using System.Collections.Immutable;
using System.Globalization;
#if !NET11_0_OR_GREATER
using System.Net.Http.Json;
#endif
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.LocalStack.Internal;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Floci;

internal sealed class FlociHealthCheck(
    IHttpClientFactory httpClientFactory,
    Uri initUri,
    ImmutableArray<string> requiredServices = default) : IHealthCheck
{
    internal const string RegistrationNamePrefix = "floci_health";
    internal const string HealthPath = "/_floci/health";

    private readonly Uri _healthUri = new(initUri, HealthPath);

    internal static string RegistrationName(string resourceName) => RegistrationNamePrefix + "_" + resourceName;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var httpClient = httpClientFactory.CreateClient(Constants.LocalStackHealthClientName);

            if (await CheckInitAsync(httpClient, cancellationToken).ConfigureAwait(false) is { } initFailure)
            {
                return initFailure;
            }

            if (!requiredServices.IsDefaultOrEmpty
                && await CheckRequiredServicesAsync(httpClient, cancellationToken).ConfigureAwait(false) is { } serviceFailure)
            {
                return serviceFailure;
            }

            return HealthCheckResult.Healthy("Floci is ready.");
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
    }

    private async Task<HealthCheckResult?> CheckInitAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(initUri, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            return HealthCheckResult.Unhealthy(string.Create(CultureInfo.InvariantCulture, $"Floci init endpoint returned HTTP {(int)response.StatusCode}."));
        }

        JsonNode? payload;
        try
        {
            payload = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return HealthCheckResult.Unhealthy("Floci init endpoint returned malformed JSON.", ex);
        }

        if (payload is not JsonObject initObject)
        {
            return HealthCheckResult.Unhealthy("Floci init endpoint returned malformed JSON.");
        }

        if (FindFailedHooks(initObject["scripts"]) is { Length: > 0 } failedHooks)
        {
            return HealthCheckResult.Unhealthy($"Floci init hook failed: {string.Join(", ", failedHooks)}.");
        }

        var ready = initObject["completed"]?["ready"];
        return ready is JsonValue value && value.TryGetValue<bool>(out var isReady) && isReady
            ? null
            : HealthCheckResult.Unhealthy("Floci has not completed ready initialization.");
    }

    private async Task<HealthCheckResult?> CheckRequiredServicesAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(_healthUri, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            return HealthCheckResult.Unhealthy(string.Create(CultureInfo.InvariantCulture, $"Floci health endpoint returned HTTP {(int)response.StatusCode}."));
        }

        JsonNode? payload;
        try
        {
            payload = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return HealthCheckResult.Unhealthy("Floci health endpoint returned malformed JSON.", ex);
        }

        if (payload?["services"] is not JsonObject servicesNode)
        {
            return HealthCheckResult.Unhealthy("Floci health response did not contain a 'services' object.");
        }

        var failingServices = requiredServices
            .Where(required =>
            {
                var matchingKey = servicesNode
                    .FirstOrDefault(kvp => string.Equals(kvp.Key, required, StringComparison.OrdinalIgnoreCase))
                    .Key;

                return matchingKey is null
                    || servicesNode[matchingKey] is not JsonValue stateValue
                    || !stateValue.TryGetValue<string>(out var state)
                    || !string.Equals(state, "running", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        return failingServices.Count == 0
            ? null
            : HealthCheckResult.Unhealthy($"Floci is unhealthy. The following required services are not enabled: {string.Join(',', failingServices)}");
    }

    /// <summary>Floci keeps a list for each stage. A state that this does not know counts as failed.</summary>
    private static string[] FindFailedHooks(JsonNode? scripts) =>
    [
        .. (scripts as JsonObject ?? []).SelectMany(static stage => stage.Value as JsonArray ?? []).Select(static script => script as JsonObject)
            .Where(static script => script?["state"]?.ToString() is not ("successful" or "running"))
            .Select(static script => script?["script"]?.ToString() ?? "<unnamed>"),
    ];
}
