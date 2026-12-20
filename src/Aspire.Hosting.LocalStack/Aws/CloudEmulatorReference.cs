using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class CloudEmulatorReference
{
    /// <summary>
    /// Makes a workload wait for the emulator, draws the dashboard relationship and marks the workload as an explicit
    /// reference. Repeated calls add nothing.
    /// </summary>
    internal static void Add<TDestination>(IResourceBuilder<TDestination> workload, IAwsEmulatorBackend emulator)
        where TDestination : IResourceWithEnvironment, IResourceWithWaitSupport
    {
        if (References(workload.Resource, emulator))
        {
            return;
        }

        workload.WaitFor(workload.ApplicationBuilder.CreateResourceBuilder(emulator))
            .WithReferenceRelationship(emulator)
            .WithAnnotation(new CloudEmulatorReferenceAnnotation(emulator));
    }

    internal static bool References(IResource workload, IAwsEmulatorBackend emulator) =>
        workload.Annotations.OfType<CloudEmulatorReferenceAnnotation>()
            .Any(annotation => ReferenceEquals(annotation.Emulator, emulator));
}
