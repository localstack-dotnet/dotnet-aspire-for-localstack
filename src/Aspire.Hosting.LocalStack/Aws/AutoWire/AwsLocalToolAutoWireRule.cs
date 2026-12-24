using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.Lambda;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>
/// Auto-wires the Lambda test tool and the API Gateway emulator. They run the developer's code with their own bundled
/// AWS SDK, so they get the emulator's credentials and region and never an endpoint setting.
/// </summary>
internal sealed class AwsLocalToolAutoWireRule : IAwsAutoWireRule
{
    internal const string Reason = "AWS local tool";

    public bool Applies(IResource resource, IReadOnlyCollection<IResource> modelResources) => resource is LambdaEmulatorResource or APIGatewayEmulatorResource;

    public void AutoWire(IResource resource, AwsAutoWireContext context) => AwsWorkloadAutoWire.LocalTool(resource, context, Reason);
}
