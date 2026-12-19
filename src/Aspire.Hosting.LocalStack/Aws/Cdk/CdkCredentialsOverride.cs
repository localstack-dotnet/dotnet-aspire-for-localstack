using Amazon;
namespace Aspire.Hosting.LocalStack.Aws.Cdk;

/// <summary>
/// Installs a process-wide AWS SDK credential generator that returns the AWS cloud emulator identity.
/// </summary>
/// <remarks>
/// The CDK asset uploader builds its own STS and S3 clients and resolves credentials eagerly at
/// construction via the default credential chain, which throws when no real credentials are present
/// and resolves real SSO/profile credentials when they are. Replacing the chain here makes that
/// resolution return the emulator credentials instead. This is process-global by AWS SDK design; with
/// an AWS cloud emulator enabled, AppHost-side AWS credential resolution is the emulator's for the AppHost lifetime.
/// </remarks>
internal static class CdkCredentialsOverride
{
    internal static void Apply(AwsEmulatorIdentity state)
    {
        ArgumentNullException.ThrowIfNull(state);

        AWSConfigs.AWSCredentialsGenerators =
        [
            state.CreateCredentials,
        ];
    }
}
