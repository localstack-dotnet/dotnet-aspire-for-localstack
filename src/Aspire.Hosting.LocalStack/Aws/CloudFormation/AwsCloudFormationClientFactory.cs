using Amazon.CloudFormation;

namespace Aspire.Hosting.LocalStack.Aws.CloudFormation;

internal static class AwsCloudFormationClientFactory
{
    /// <summary>
    /// Creates a CloudFormation client for the AppHost that sends every request to the emulator's host URL and signs
    /// it for the emulator region.
    /// </summary>
    internal static AmazonCloudFormationClient Create(Uri hostUrl, AwsEmulatorIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(hostUrl);
        ArgumentNullException.ThrowIfNull(identity);

        var config = new AmazonCloudFormationConfig
        {
            ServiceURL = hostUrl.ToString(),
            AuthenticationRegion = identity.Region,
        };
        return new AmazonCloudFormationClient(identity.CreateCredentials(), config);
    }
}
