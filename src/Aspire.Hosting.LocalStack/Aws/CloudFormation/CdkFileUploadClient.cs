using System.IO.Compression;
using System.Text.Json;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;

namespace Aspire.Hosting.LocalStack.Aws.CloudFormation;

/// <summary>Uploads the files of a CDK stack to the emulator before CloudFormation deploys the stack.</summary>
/// <remarks>The CDK lists the files beside the template. Aspire.Hosting.AWS 17.0.0 deploys the stack without them.</remarks>
internal sealed class CdkFileUploadClient(AwsEmulatorIdentity identity, AmazonCloudFormationConfig config, string templatePath)
    : AmazonCloudFormationClient(identity.CreateCredentials(), config)
{
    private const string TemplateSuffix = ".template.json";

    /// <summary>Finds the list of files that the CDK writes beside the template of a stack. No other template has one.</summary>
    internal static string? FindFileList(string templatePath)
    {
        if (!templatePath.EndsWith(TemplateSuffix, StringComparison.Ordinal))
        {
            return null;
        }

        var listPath = templatePath[..^TemplateSuffix.Length] + ".assets.json";
        return File.Exists(listPath) ? listPath : null;
    }

    public override async Task<CreateChangeSetResponse> CreateChangeSetAsync(CreateChangeSetRequest request, CancellationToken cancellationToken = default)
    {
        if (FindFileList(templatePath) is { } listPath)
        {
            using var list = JsonDocument.Parse(await File.ReadAllBytesAsync(listPath, cancellationToken).ConfigureAwait(false));
            await UploadAsync(list.RootElement, cancellationToken).ConfigureAwait(false);
        }

        return await base.CreateChangeSetAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task UploadAsync(JsonElement list, CancellationToken cancellationToken)
    {
        if (Items(list, "dockerImages").Any())
        {
            throw new DistributedApplicationException($"The CDK stack '{templatePath}' builds a Docker image. The package uploads files only. Use an image from a registry.");
        }

        // The request to CloudFormation carries the template itself.
        var files = Items(list, "files").Where(file => SourcePath(file) != Path.GetFileName(templatePath)).ToArray();

        if (files.Length == 0)
        {
            return;
        }

        using var sts = new AmazonSecurityTokenServiceClient(identity.CreateCredentials(),
            new AmazonSecurityTokenServiceConfig { ServiceURL = Config.ServiceURL, AuthenticationRegion = identity.Region });
        using var s3 = new AmazonS3Client(identity.CreateCredentials(),
            new AmazonS3Config { ServiceURL = Config.ServiceURL, AuthenticationRegion = identity.Region, ForcePathStyle = true });
        var caller = await sts.GetCallerIdentityAsync(new GetCallerIdentityRequest(), cancellationToken).ConfigureAwait(false);

        foreach (var file in files)
        {
            var path = Path.Combine(Path.GetDirectoryName(templatePath)!, SourcePath(file));
            var isFolder = file.GetProperty("source").TryGetProperty("packaging", out var packaging) && packaging.ValueEquals("zip");

            foreach (var destination in Items(file, "destinations"))
            {
                string Resolve(string name) => destination.GetProperty(name).GetString()!
                    .Replace("${AWS::AccountId}", caller.Account, StringComparison.Ordinal)
                    .Replace("${AWS::Region}", identity.Region, StringComparison.Ordinal);

                var bucket = Resolve("bucketName");
                try
                {
                    Stream content = isFolder ? new MemoryStream() : File.OpenRead(path);
                    await using var _ = content.ConfigureAwait(false);

                    if (isFolder)
                    {
                        await ZipFile.CreateFromDirectoryAsync(path, content, cancellationToken).ConfigureAwait(false);
                        content.Position = 0;
                    }

                    var upload = new PutObjectRequest { BucketName = bucket, Key = Resolve("objectKey"), InputStream = content };
                    await s3.PutObjectAsync(upload, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or AmazonS3Exception)
                {
                    throw new DistributedApplicationException($"Could not upload '{path}' of a CDK stack to the bucket '{bucket}' of the emulator: {exception.Message}", exception);
                }
            }
        }
    }

    private string SourcePath(JsonElement file) => file.GetProperty("source").TryGetProperty("path", out var path)
        ? path.GetString()!
        : throw new DistributedApplicationException($"A command makes a file of the CDK stack '{templatePath}'. The package uploads only files that exist.");

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var items) ? items.EnumerateObject().Select(static item => item.Value) : [];
}
