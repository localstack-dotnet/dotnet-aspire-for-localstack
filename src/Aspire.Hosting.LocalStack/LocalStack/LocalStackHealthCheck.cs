using System.Collections.Immutable;
using System.Globalization;
#if !NET11_0_OR_GREATER
using System.Net.Http.Json;
#endif
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.LocalStack.Internal;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal sealed class LocalStackHealthCheck(IHttpClientFactory httpClientFactory, Uri uri, ImmutableArray<string> services) : IHealthCheck
{
    private readonly Uri _readyInitUri = new(uri, Constants.LocalStackReadyInitPath);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var httpClient = httpClientFactory.CreateClient(Constants.LocalStackHealthClientName);
            using var response = await httpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Unhealthy("LocalStack is unhealthy.");
            }

            if (services.Length > 0 && await CheckEagerServicesAsync(response, cancellationToken).ConfigureAwait(false) is { } serviceFailure)
            {
                return serviceFailure;
            }

            if (await CheckReadyStageInitAsync(httpClient, cancellationToken).ConfigureAwait(false) is { } initFailure)
            {
                return initFailure;
            }

            return services.Length == 0
                ? HealthCheckResult.Healthy("LocalStack is healthy")
                : HealthCheckResult.Healthy("LocalStack is healthy.");
        }
        catch (HttpRequestException ex)
        {
            // Catches network errors including HttpIOException (response ended prematurely during startup)
            return HealthCheckResult.Unhealthy("LocalStack health check failed: network error", ex);
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            return HealthCheckResult.Unhealthy("LocalStack health check timed out", ex);
        }
        catch (IOException ex)
        {
            // Catches IO errors (e.g., response ended prematurely) during startup
            return HealthCheckResult.Unhealthy("LocalStack is starting up", ex);
        }
    }

    private async Task<HealthCheckResult?> CheckEagerServicesAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        JsonNode? responseJson;
        try
        {
            responseJson = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return HealthCheckResult.Unhealthy("LocalStack health response was not valid JSON.", ex);
        }

        if (responseJson?["services"] is not JsonObject servicesNode)
        {
            return HealthCheckResult.Unhealthy("LocalStack health response did not contain a 'services' object.");
        }

        var failingServices = services
            .Where(s =>
            {
                var matchingKey = servicesNode
                    .FirstOrDefault(kvp => string.Equals(kvp.Key, s, StringComparison.OrdinalIgnoreCase))
                    .Key;

                return matchingKey is null
                    || servicesNode[matchingKey] is not JsonValue stateValue
                    || !stateValue.TryGetValue<string>(out var state)
                    || !string.Equals(state, "running", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        if (failingServices.Count == 0)
        {
            return null;
        }

        var reason = $"The following required services are not running: {string.Join(',', failingServices)}";
        return HealthCheckResult.Unhealthy($"LocalStack is unhealthy. {reason}");
    }

    private async Task<HealthCheckResult?> CheckReadyStageInitAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        using var initResponse = await httpClient.GetAsync(_readyInitUri, cancellationToken).ConfigureAwait(false);

        if (!initResponse.IsSuccessStatusCode)
        {
            return HealthCheckResult.Unhealthy(
                string.Create(CultureInfo.InvariantCulture, $"LocalStack ready-stage init check failed: {Constants.LocalStackReadyInitPath} returned HTTP {(int)initResponse.StatusCode}."));
        }

        JsonNode? initJson;
        try
        {
            initJson = await initResponse.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return HealthCheckResult.Unhealthy($"LocalStack ready-stage init response from {Constants.LocalStackReadyInitPath} was not valid JSON.", ex);
        }

        if (initJson is not JsonObject initObject
            || initObject["completed"] is not JsonValue completedValue
            || !completedValue.TryGetValue<bool>(out var completed)
            || initObject["scripts"] is not JsonArray scripts)
        {
            return HealthCheckResult.Unhealthy(
                $"LocalStack ready-stage init response from {Constants.LocalStackReadyInitPath} did not contain boolean 'completed' and array 'scripts'.");
        }

        if (!completed)
        {
            return HealthCheckResult.Unhealthy("LocalStack ready-stage init scripts are still running.");
        }

        var failedScripts = new List<string>();
        foreach (var entry in scripts)
        {
            var script = entry as JsonObject;

            if (script?["state"] is JsonValue state && state.TryGetValue<string>(out var value) && value == "SUCCESSFUL")
            {
                continue;
            }

            failedScripts.Add(script?["name"] is JsonValue name && name.TryGetValue<string>(out var text) && !string.IsNullOrEmpty(text)
                ? text
                : "<unnamed>");
        }

        return failedScripts.Count == 0
            ? null
            : HealthCheckResult.Unhealthy($"LocalStack ready-stage init script failed: {string.Join(", ", failedScripts)}.");
    }
}
