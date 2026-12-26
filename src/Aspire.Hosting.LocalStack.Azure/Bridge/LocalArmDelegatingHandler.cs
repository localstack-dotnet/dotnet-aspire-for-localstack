using System.Globalization;
using System.Net;
using System.Text;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Lets a request of Aspire's provisioner go only to the emulator, and no redirect to anywhere else. Aspire gets the outputs of a deployment
/// only after <see cref="AzureDeploymentOutputs"/> has checked them.
/// </summary>
internal sealed class LocalArmDelegatingHandler : DelegatingHandler
{
    private readonly Uri _expectedArmEndpoint;
    private readonly string _backendDisplayName;
    private readonly AzureDeploymentOutputs _outputs;

    internal LocalArmDelegatingHandler(
        HttpMessageHandler innerHandler,
        Uri expectedArmEndpoint,
        string backendDisplayName,
        Func<string, string, Uri> translateStorageEndpoint,
        Func<Uri, string?, Uri?> translateServiceAddress)
        : base(innerHandler)
    {
        if (!ArmTargetGuard.IsAllowedLocalArmUri(expectedArmEndpoint))
        {
            throw new AzureDeploymentRejectedException(
                $"{backendDisplayName} refused non-local ARM endpoint '{expectedArmEndpoint.GetLeftPart(UriPartial.Authority)}'.");
        }

        _expectedArmEndpoint = expectedArmEndpoint;
        _backendDisplayName = backendDisplayName;
        _outputs = new AzureDeploymentOutputs(expectedArmEndpoint, backendDisplayName, translateStorageEndpoint, translateServiceAddress);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ValidateOutboundRequestUri(request.RequestUri);

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        ValidateRedirectIfPresent(request.RequestUri!, response);

        if (response.IsSuccessStatusCode && IsDeploymentResourceRequest(request.Method, request.RequestUri!))
        {
            await TranslateOutputsAsync(response, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    private void ValidateOutboundRequestUri(Uri? requestUri)
    {
        if (requestUri is null || !ArmTargetGuard.IsAllowedLocalArmRequestUri(requestUri))
        {
            throw new AzureDeploymentRejectedException(
                $"{_backendDisplayName} blocked outbound ARM request to non-local destination.");
        }

        if (!string.Equals(requestUri.Host, _expectedArmEndpoint.Host, StringComparison.OrdinalIgnoreCase)
            || requestUri.Port != _expectedArmEndpoint.Port)
        {
            throw new AzureDeploymentRejectedException(
                $"{_backendDisplayName} blocked outbound ARM request to unexpected authority '{requestUri.Authority}' (expected '{_expectedArmEndpoint.Authority}').");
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
            ?? throw new AzureDeploymentRejectedException(
                string.Create(CultureInfo.InvariantCulture, $"{_backendDisplayName} rejected ARM redirect response {(int)response.StatusCode} without a Location header."));

        AzureEndpointTranslator.ValidateRedirectTarget(currentUri, location, _backendDisplayName);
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

    private async Task TranslateOutputsAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var deployment = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (_outputs.Translate(deployment) is { } translated)
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "application/json";
            response.Content = new StringContent(translated, Encoding.UTF8, mediaType);
        }
    }
}
