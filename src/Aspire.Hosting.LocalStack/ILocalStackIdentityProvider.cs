using Aspire.Hosting.LocalStack.Aws;

namespace Aspire.Hosting.LocalStack;

internal interface ILocalStackIdentityProvider
{
    public bool IsEnabled { get; }

    public AwsEmulatorIdentity Identity { get; }
}
