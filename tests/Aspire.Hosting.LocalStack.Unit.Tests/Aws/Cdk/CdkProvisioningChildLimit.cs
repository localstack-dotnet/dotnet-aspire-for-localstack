using TUnit.Core.Interfaces;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

/// <summary>
/// Caps how many CDK provisioning child processes run at once. Each child starts the jsii runtime,
/// which runs two Node.js processes, and builds a real CDK app. Without a cap the children saturate
/// the machine and miss their fixed start and assertion deadlines.
/// </summary>
internal sealed class CdkProvisioningChildLimit : IParallelLimit
{
    public int Limit => 2;
}
