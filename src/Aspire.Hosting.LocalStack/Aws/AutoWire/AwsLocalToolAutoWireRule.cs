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

    public bool TryAutoWire(IResource resource, AwsAutoWireContext context)
    {
        if (resource is not (LambdaEmulatorResource or APIGatewayEmulatorResource))
        {
            return false;
        }

        AwsWorkloadAutoWire.LocalTool(resource, context, Reason);
        return true;
    }
}
