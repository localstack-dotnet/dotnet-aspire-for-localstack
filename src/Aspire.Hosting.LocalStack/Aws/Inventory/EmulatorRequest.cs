using System.Net.Http.Headers;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Internal;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>
/// Asks an emulator directly, without a client package for each service. The request names a region and an account and has no
/// valid signature: the emulators read the first two and do not check the third.
/// </summary>
internal static class EmulatorRequest
{
    internal static HttpClient Connect(IAwsEmulatorBackend emulator, IHttpClientFactory clients)
    {
        var client = clients.CreateClient(Constants.LocalStackHealthClientName);
        client.BaseAddress = new Uri(new EndpointReference(emulator, emulator.Edge.EndpointAnnotation, KnownNetworkIdentifiers.LocalhostNetwork).Url);
        return client;
    }

    internal static HttpRequestMessage Get(AwsEmulatorIdentity identity, string signingName, string path) =>
        WithScope(new HttpRequestMessage(HttpMethod.Get, path), identity, signingName);

    internal static HttpRequestMessage Post(AwsEmulatorIdentity identity, string signingName, string path, string body, string contentType, string? target = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body) { Headers = { ContentType = new MediaTypeHeaderValue(contentType) } },
        };

        if (target is not null)
        {
            request.Headers.Add("X-Amz-Target", target);
        }

        return WithScope(request, identity, signingName);
    }

    internal static HttpRequestMessage Put(AwsEmulatorIdentity identity, string signingName, string path, HttpContent content) =>
        WithScope(new HttpRequestMessage(HttpMethod.Put, path) { Content = content }, identity, signingName);

    internal static async Task<string> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        {
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static HttpRequestMessage WithScope(HttpRequestMessage request, AwsEmulatorIdentity identity, string signingName)
    {
        request.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={identity.AccessKeyId}/20260101/{identity.Region}/{signingName}/aws4_request, SignedHeaders=host, Signature=none");
        return request;
    }
}
