using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>
/// Auto-wires every project and executable. A host process inherits the AppHost's environment and the developer's
/// identity, so it is auto-wired without a reference, and without a wait or a dashboard relationship.
/// </summary>
internal sealed class HostProcessAutoWireRule : IAwsAutoWireRule
{
    internal const string Reason = "host process";

    public bool TryAutoWire(IResource resource, AwsAutoWireContext context)
    {
        if (resource is not (ProjectResource or ExecutableResource))
        {
            return false;
        }

        AwsWorkloadAutoWire.ConnectionStyle(resource, context, Reason);
        return true;
    }
}
