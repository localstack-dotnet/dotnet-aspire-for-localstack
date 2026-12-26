using System.Globalization;
using Amazon.S3;
using Amazon.S3.Model;
using LocalStack.Client.Options;
using Microsoft.Extensions.Options;

namespace LocalStack.Lambda.Redirector;

internal interface IS3UrlService
{
    public Task<Uri> GetS3UrlAsync(IAmazonS3 amazonS3, string bucket, string key);
}

internal sealed class S3UrlService(IOptions<LocalStackOptions> localStackOptions) : IS3UrlService
{
    private readonly LocalStackOptions _localStackOptions = localStackOptions.Value;

    public async Task<Uri> GetS3UrlAsync(IAmazonS3 amazonS3, string bucket, string key)
    {
        if (_localStackOptions.UseLocalStack)
        {
            // LocalStack's edge endpoint serves plain HTTP on the local machine; HTTPS is not available there.
#pragma warning disable S5332
            return new Uri(string.Create(CultureInfo.InvariantCulture,
                $"http://{_localStackOptions.Config.LocalStackHost}:{_localStackOptions.Config.EdgePort}/{bucket}/{key}"));
#pragma warning restore S5332
        }

        var request = new GetPreSignedUrlRequest
        {
            BucketName = bucket,
            Key = key,
            Expires = DateTime.UtcNow.AddHours(1)
        };

        var url = await amazonS3.GetPreSignedURLAsync(request).ConfigureAwait(false);
        return new Uri(url);
    }
}
