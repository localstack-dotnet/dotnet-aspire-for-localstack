using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;

namespace Aspire.Hosting.LocalStack.Integration.Probe;

/// <summary>Writes one object through a client and reads it back. Callers decide first whether the client may send.</summary>
internal static class S3RoundTrip
{
    private const string Key = "probe.txt";
    private const string Body = "connection-style-roundtrip";

    internal static string NewBucketName() => $"probe-{Guid.NewGuid():N}";

    internal static async Task<RoundTripReport> RunAsync(IAmazonS3 client, string bucket, CancellationToken cancellationToken)
    {
        await client.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, cancellationToken).ConfigureAwait(false);
        await client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = Key, ContentBody = Body }, cancellationToken)
            .ConfigureAwait(false);
        using var response = await client.GetObjectAsync(bucket, Key, cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(response.ResponseStream);
        var content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        var exists = await AmazonS3Util.DoesS3BucketExistV2Async(client, bucket).ConfigureAwait(false);
        return new RoundTripReport(bucket, content, exists);
    }
}
