using Amazon.Runtime;

namespace Aspire.Hosting.LocalStack.Aws;

internal sealed record AwsEmulatorIdentity(string Region, string AccessKeyId, string SecretAccessKey, string? SessionToken)
{
    internal const string DefaultRegion = "us-east-1";

    internal AWSCredentials CreateCredentials() => SessionToken is { } token
        ? new SessionAWSCredentials(AccessKeyId, SecretAccessKey, token)
        : new BasicAWSCredentials(AccessKeyId, SecretAccessKey);
}
