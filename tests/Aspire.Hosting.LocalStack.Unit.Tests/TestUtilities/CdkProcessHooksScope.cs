using Amazon;
using Amazon.Runtime.Credentials;

namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>
/// Restores the process-wide AWS SDK hooks that CDK stack auto-wiring installs: the credentials generators and the
/// CDK asset upload redirect. Tests that create a scope must also hold the <c>AwsSdkPipelineCustomizer</c> and
/// <c>AwsSdkCredentialsGenerators</c> <see cref="NotInParallelAttribute"/> keys, because the hooks are visible to every
/// test running in the same process.
/// </summary>
internal sealed class CdkProcessHooksScope : IDisposable
{
    private readonly List<DefaultAWSCredentialsIdentityResolver.CredentialsGenerator>? _previousGenerators = AWSConfigs.AWSCredentialsGenerators;

    public void Dispose()
    {
        AWSConfigs.AWSCredentialsGenerators = _previousGenerators;
        CdkAssetUploadRedirect.Deregister();
    }
}
