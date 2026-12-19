using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>
/// Auto-wires a container only on a signal: it selects a connection style, references the emulator, has a
/// relationship to an AWS resource (the AWS integration's reference adds a wait relationship), references an AWS SDK
/// configuration, or is built from a Dockerfile, which makes it application code. Other containers get nothing.
/// </summary>
internal sealed class SignalledContainerAutoWireRule : IAwsAutoWireRule
{
    internal const string EmulatorReferenceReason = "emulator reference";
    internal const string AwsResourceReason = "referenced AWS resource";
    internal const string SdkConfigReason = "AWS SDK configuration reference";
    internal const string DockerfileReason = "Dockerfile build";

    public bool Applies(IResource resource) => Signal(resource) is not null;

    public void AutoWire(IResource resource, AwsAutoWireContext context) =>
        AwsWorkloadAutoWire.ConnectionStyle(resource, context, Signal(resource)!);

    private static string? Signal(IResource resource)
    {
        if (resource is not ContainerResource container)
        {
            return null;
        }

        var annotations = container.Annotations;
        if (annotations.OfType<AwsConnectionStyleAnnotation>().Any())
        {
            return AwsWorkloadAutoWire.OverrideReason;
        }

        if (annotations.OfType<CloudEmulatorReferenceAnnotation>().Any())
        {
            return EmulatorReferenceReason;
        }

        if (annotations.OfType<ResourceRelationshipAnnotation>().Any(relationship => relationship.Resource is IAWSResource))
        {
            return AwsResourceReason;
        }

        if (AwsUpstreamTypes.HasAnnotation(container, AwsUpstreamTypes.SdkResourceAnnotation))
        {
            return SdkConfigReason;
        }

        return annotations.OfType<DockerfileBuildAnnotation>().Any() ? DockerfileReason : null;
    }
}
