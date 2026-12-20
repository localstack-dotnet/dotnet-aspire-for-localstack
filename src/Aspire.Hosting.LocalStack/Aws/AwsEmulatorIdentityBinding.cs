using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class AwsEmulatorIdentityBinding
{
    internal static AwsEmulatorIdentity Resolve(
        string? configuredRegion,
        string accessKeyId,
        string secretAccessKey,
        string? sessionToken,
        ResourceAnnotationCollection annotations)
    {
        ArgumentNullException.ThrowIfNull(annotations);

        return new AwsEmulatorIdentity(
            configuredRegion
                ?? annotations.OfType<AwsSdkConfigReferenceAnnotation>().LastOrDefault()?.Config.Region?.SystemName
                ?? AwsEmulatorIdentity.DefaultRegion,
            accessKeyId,
            secretAccessKey,
            sessionToken);
    }

    internal static void ValidateOptions(
        string backendDisplayName,
        string? region,
        string accessKeyId,
        string secretAccessKey,
        string? sessionToken,
        AwsConnectionStyle? connectionStyle)
    {
        List<string> invalid = [];
        if (region is not null && string.IsNullOrWhiteSpace(region))
        {
            invalid.Add("Region");
        }

        if (string.IsNullOrWhiteSpace(accessKeyId))
        {
            invalid.Add("AccessKeyId");
        }

        if (string.IsNullOrWhiteSpace(secretAccessKey))
        {
            invalid.Add("SecretAccessKey");
        }

        if (sessionToken is not null && string.IsNullOrWhiteSpace(sessionToken))
        {
            invalid.Add("SessionToken");
        }

        if (connectionStyle is { } style && !Enum.IsDefined(style))
        {
            invalid.Add("ConnectionStyle");
        }

        if (invalid.Count > 0)
        {
            throw new DistributedApplicationException(
                $"{backendDisplayName} hosting configuration is enabled but the following properties are missing, empty or invalid: {string.Join(", ", invalid)}.");
        }
    }
}
