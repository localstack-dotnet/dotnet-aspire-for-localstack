using Amazon.Runtime;
using Amazon.S3;
using Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

namespace Aspire.Hosting.LocalStack.Integration.Probe;

/// <summary>
/// A one-shot mode for the egress guard's own test: sends one request to a host that is neither loopback nor an emulator and
/// reports whether the guard stopped it before any network I/O.
/// </summary>
internal static class EgressGuardCheck
{
    internal const string Argument = "--egress-guard-check";

    /// <returns>Zero when the guard stopped the request, one when the request reached the transport.</returns>
    internal static async Task<int> RunAsync()
    {
        HttpClient.DefaultProxy = new System.Net.WebProxy();
        // .NET resolves a *.localhost name to loopback without DNS and the guard rejects it, so a missing guard only makes this
        // request fail to connect on this machine; it never leaves it.
        using var client = new AmazonS3Client(new BasicAWSCredentials("probe-access-key", "probe-secret-key"), new AmazonS3Config
        {
            ServiceURL = "https://egress-guard-check.localhost:9/",
            AuthenticationRegion = "eu-central-1",
            ForcePathStyle = true,
            MaxErrorRetry = 0,
        });
        try
        {
            await client.ListBucketsAsync().ConfigureAwait(false);
            Console.WriteLine($"The request to {client.Config.ServiceURL} was answered.");
        }
        catch (EgressBlockedException exception)
        {
            Console.WriteLine($"Blocked: {exception.Message}");
            return 0;
        }
        catch (Exception exception) when (exception is AmazonServiceException or HttpRequestException)
        {
            Console.WriteLine($"The request reached the transport: {exception.GetType().Name}");
        }

        return 1;
    }
}
