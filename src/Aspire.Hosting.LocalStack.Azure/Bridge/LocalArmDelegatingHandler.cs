using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Enforces local-only ARM destinations, validates redirects, and validates/translates ARM deployment outputs
/// through <see cref="AzureEndpointTranslator"/> before Aspire's provisioner populates resource outputs
/// or completes <c>ProvisioningTaskCompletionSource</c>.
/// </summary>
internal sealed class LocalArmDelegatingHandler : DelegatingHandler
{
    private static readonly string[] StorageOutputKeys =
    [
        "blobEndpoint",
        "queueEndpoint",
        "tableEndpoint",
        "dataLakeEndpoint",
    ];

    private static readonly string[] EndpointOutputKeySuffixes =
    [
        "Endpoint",
        "Uri",
        "Url",
    ];

    private static readonly string[] RecognizedAzureHostHints =
    [
        ".windows.net",
        ".azure.com",
        ".azure.net",
        ".localstack.cloud",
    ];

    private readonly Uri _expectedArmEndpoint;
    private readonly string _backendDisplayName;
    private readonly Func<string, string, Uri> _translateStorageEndpoint;
    private readonly Func<Uri, string?, Uri?> _translateServiceAddress;

    internal LocalArmDelegatingHandler(
        HttpMessageHandler innerHandler,
        Uri expectedArmEndpoint,
        string backendDisplayName,
        Func<string, string, Uri> translateStorageEndpoint,
        Func<Uri, string?, Uri?> translateServiceAddress)
        : base(innerHandler)
    {
        ArgumentNullException.ThrowIfNull(expectedArmEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendDisplayName);
        ArgumentNullException.ThrowIfNull(translateStorageEndpoint);
        ArgumentNullException.ThrowIfNull(translateServiceAddress);

        if (!ArmTargetGuard.IsAllowedLocalArmUri(expectedArmEndpoint))
        {
            throw new AzureOutputValidationException(
                $"{backendDisplayName} refused non-local ARM endpoint '{expectedArmEndpoint.GetLeftPart(UriPartial.Authority)}'.");
        }

        _expectedArmEndpoint = expectedArmEndpoint;
        _backendDisplayName = backendDisplayName;
        _translateStorageEndpoint = translateStorageEndpoint;
        _translateServiceAddress = translateServiceAddress;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ValidateOutboundRequestUri(request.RequestUri);

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        ValidateRedirectIfPresent(request.RequestUri!, response);

        if (response.IsSuccessStatusCode && IsDeploymentResourceRequest(request.Method, request.RequestUri!))
        {
            await ValidateAndTranslateDeploymentOutputsAsync(response, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    private void ValidateOutboundRequestUri(Uri? requestUri)
    {
        if (requestUri is null || !ArmTargetGuard.IsAllowedLocalArmRequestUri(requestUri))
        {
            throw new AzureOutputValidationException(
                $"{_backendDisplayName} blocked outbound ARM request to non-local destination.");
        }

        if (!string.Equals(requestUri.Host, _expectedArmEndpoint.Host, StringComparison.OrdinalIgnoreCase)
            || requestUri.Port != _expectedArmEndpoint.Port)
        {
            throw new AzureOutputValidationException(
                $"{_backendDisplayName} blocked outbound ARM request to unexpected authority '{requestUri.Host}:{requestUri.Port}' (expected '{_expectedArmEndpoint.Host}:{_expectedArmEndpoint.Port}').");
        }
    }

    private void ValidateRedirectIfPresent(Uri currentUri, HttpResponseMessage response)
    {
        if (response.StatusCode is not (HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect))
        {
            return;
        }

        var location = response.Headers.Location
            ?? throw new AzureOutputValidationException(
                $"{_backendDisplayName} rejected ARM redirect response {(int)response.StatusCode} without a Location header.");

        try
        {
            AzureEndpointTranslator.ValidateRedirectTarget(currentUri, location, _backendDisplayName);
        }
        catch (DistributedApplicationException ex)
        {
            throw new AzureOutputValidationException(ex.Message, ex);
        }
    }

    private static bool IsDeploymentResourceRequest(HttpMethod method, Uri requestUri)
    {
        if (method != HttpMethod.Get && method != HttpMethod.Put)
        {
            return false;
        }

        var path = requestUri.AbsolutePath;
        const string marker = "/providers/Microsoft.Resources/deployments/";
        var markerIndex = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return false;
        }

        var remainder = path[(markerIndex + marker.Length)..].TrimEnd('/');
        return remainder.Length > 0 && !remainder.Contains('/', StringComparison.Ordinal);
    }

    private async Task ValidateAndTranslateDeploymentOutputsAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var rawJson = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return;
        }

        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(rawJson);
        }
        catch (JsonException)
        {
            return; // The Azure client reads the same body, fails on it, and Aspire publishes no output.
        }

        if (rootNode is not JsonObject rootObject
            || rootObject["properties"] is not JsonObject properties
            || !string.Equals(properties["provisioningState"]?.GetValue<string>(), "Succeeded", StringComparison.OrdinalIgnoreCase)
            || properties["outputs"] is not JsonObject outputs
            || outputs.Count == 0)
        {
            return;
        }

        var expectedAccountName = ExtractStringOutputValue(outputs, "name");
        var replacements = new List<(JsonValue Node, string Value)>();

        foreach (var entry in outputs)
        {
            if (entry.Value is not JsonObject outputObject
                || !outputObject.TryGetPropertyValue("value", out var valueNode)
                || valueNode is null)
            {
                continue;
            }

            CollectUriOutputReplacements(valueNode, entry.Key, expectedAccountName, replacements);
        }

        if (replacements.Count > 0)
        {
            foreach (var (node, value) in replacements)
            {
                node.ReplaceWith(value);
            }

            var updatedJson = rootObject.ToJsonString();
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "application/json";
            response.Content = new StringContent(updatedJson, Encoding.UTF8, mediaType);
        }
    }

    private void CollectUriOutputReplacements(
        JsonNode? node,
        string key,
        string? account,
        List<(JsonValue Node, string Value)> replacements)
    {
        switch (node)
        {
            case JsonObject properties:
                foreach (var (property, value) in properties)
                {
                    CollectUriOutputReplacements(value, property, account, replacements);
                }

                break;
            case JsonArray items:
                foreach (var item in items)
                {
                    CollectUriOutputReplacements(item, key, account, replacements);
                }

                break;
            case JsonValue value when value.TryGetValue<string>(out var text) && IsEndpointOrUriOutput(key, text):
                var translated = ValidateAndTranslateOutput(key, text, account);
                if (!string.Equals(text, translated, StringComparison.Ordinal))
                {
                    replacements.Add((value, translated));
                }

                break;
        }
    }

    /// <summary>The output is an address or a connection string, such as <c>Endpoint=https://…;Key=…</c>. Each address in it has to pass.</summary>
    private string ValidateAndTranslateOutput(string outputKey, string rawValue, string? expectedAccountName)
    {
        if (!IsEndpointOrUriOutput(outputKey: string.Empty, rawValue))
        {
            return ValidateAndTranslateUriOutput(outputKey, rawValue, expectedAccountName);
        }

        return string.Join(';', rawValue.Split(';').Select(part =>
        {
            var start = part.AsSpan(0, Math.Max(part.IndexOf("://", StringComparison.Ordinal), 0)).LastIndexOf('=') + 1;
            return IsEndpointOrUriOutput(outputKey: string.Empty, part)
                ? part[..start] + ValidateAndTranslateUriOutput(outputKey, part[start..], expectedAccountName)
                : part;
        }));
    }

    private string ValidateAndTranslateUriOutput(string outputKey, string rawValue, string? expectedAccountName)
    {
        if (string.IsNullOrWhiteSpace(rawValue)
            || !Uri.TryCreate(rawValue, UriKind.Absolute, out var uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new AzureOutputValidationException(
                $"{_backendDisplayName} rejected invalid ARM output URI for '{outputKey}'.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new AzureOutputValidationException(
                $"{_backendDisplayName} rejected ARM output URI for '{outputKey}' containing userinfo, query, or fragment.");
        }

        // In a list such as "https://a/,https://b/", everything after the first address reads as its path.
        if (IsEndpointOrUriOutput(outputKey: string.Empty, uri.AbsolutePath))
        {
            throw new AzureOutputValidationException($"{_backendDisplayName} rejected ARM output '{outputKey}' because another address follows the first one.");
        }

        if (IsStorageEndpointOutput(outputKey, uri.Host))
        {
            if (string.IsNullOrWhiteSpace(expectedAccountName) || !AzureEndpointTranslator.IsValidStorageAccountName(expectedAccountName))
            {
                throw new AzureOutputValidationException(
                    $"{_backendDisplayName} rejected storage output '{outputKey}' because the deployment did not provide a valid storage account name.");
            }

            try
            {
                return _translateStorageEndpoint(rawValue, expectedAccountName).AbsoluteUri;
            }
            catch (DistributedApplicationException ex)
            {
                throw new AzureOutputValidationException(ex.Message, ex);
            }
        }

        // The address of the emulator itself, or a name under it, such as a vault of LocalStack, on the port of this emulator.
        if (ArmTargetGuard.IsAllowedLocalArmUri(uri)
            && $".{uri.Host}".EndsWith($".{_expectedArmEndpoint.Host}", StringComparison.OrdinalIgnoreCase)
            && uri.Port == _expectedArmEndpoint.Port)
        {
            return uri.AbsoluteUri;
        }

        return _translateServiceAddress(uri, expectedAccountName)?.AbsoluteUri
            ?? throw new AzureOutputValidationException(
                $"{_backendDisplayName} rejected unrecognized public or non-local host '{uri.Host}' on ARM output '{outputKey}'.");
    }

    private static bool IsEndpointOrUriOutput(string outputKey, string value)
    {
        if (EndpointOutputKeySuffixes.Any(suffix => outputKey.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (value.Contains("://", StringComparison.Ordinal))
        {
            return true;
        }

        return RecognizedAzureHostHints.Any(hint => value.Contains(hint, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsStorageEndpointOutput(string outputKey, string host)
    {
        if (StorageOutputKeys.Any(key => string.Equals(key, outputKey, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return host.Contains(".blob.", StringComparison.OrdinalIgnoreCase)
            || host.Contains(".queue.", StringComparison.OrdinalIgnoreCase)
            || host.Contains(".table.", StringComparison.OrdinalIgnoreCase)
            || host.Contains(".dfs.", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractStringOutputValue(JsonObject outputs, string key)
    {
        if (!outputs.TryGetPropertyValue(key, out var node)
            || node is not JsonObject obj
            || !obj.TryGetPropertyValue("value", out var valueNode)
            || valueNode is not JsonValue jsonValue
            || !jsonValue.TryGetValue<string>(out var text))
        {
            return null;
        }

        return text;
    }
}
