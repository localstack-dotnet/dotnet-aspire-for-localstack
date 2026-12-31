using Amazon.CloudFormation;

namespace Aspire.Hosting.LocalStack.Aws.CloudFormation;

internal static class AwsCloudFormationClientFactory
{
    /// <summary>
    /// Creates a CloudFormation client for the AppHost that sends every request to the emulator's host URL and signs
    /// it for the emulator region. With a template, it also uploads the files that the CDK lists beside it.
    /// </summary>
    internal static AmazonCloudFormationClient Create(Uri hostUrl, AwsEmulatorIdentity identity, string? templatePath = null)
    {
        var config = new AmazonCloudFormationConfig
        {
            ServiceURL = hostUrl.ToString(),
            AuthenticationRegion = identity.Region,
        };
        return templatePath is null
            ? new AmazonCloudFormationClient(identity.CreateCredentials(), config)
            : new CdkFileUploadClient(identity, config, templatePath);
    }
}
