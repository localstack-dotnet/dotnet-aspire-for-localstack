using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>
/// Asks an emulator directly, without a client package for each service. The request names a region and an account and has no
/// valid signature: the emulators read the first two and do not check the third.
/// </summary>
internal static class EmulatorRequest
{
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

    internal static async Task<string> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        {
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>True when the emulator did not answer, or not in the expected form.</summary>
    internal static bool IsFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested &&
        exception is HttpRequestException or TaskCanceledException or JsonException or XmlException or KeyNotFoundException or InvalidOperationException;

    private static HttpRequestMessage WithScope(HttpRequestMessage request, AwsEmulatorIdentity identity, string signingName)
    {
        request.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={identity.AccessKeyId}/20260101/{identity.Region}/{signingName}/aws4_request, SignedHeaders=host, Signature=none");
        return request;
    }
}
