using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

internal static class AzureCloudEmulatorReference
{
    internal static void Add<TDestination>(IResourceBuilder<TDestination> workload, IAzureEmulatorBackend emulator)
        where TDestination : IResourceWithEnvironment, IResourceWithWaitSupport
    {
        if (References(workload.Resource, emulator))
        {
            return;
        }

        workload.WaitFor(workload.ApplicationBuilder.CreateResourceBuilder(emulator))
            .WithReferenceRelationship(emulator)
            .WithAnnotation(new AzureCloudEmulatorReferenceAnnotation(emulator));
    }

    internal static bool References(IResource workload, IAzureEmulatorBackend emulator) =>
        workload.Annotations.OfType<AzureCloudEmulatorReferenceAnnotation>()
            .Any(annotation => ReferenceEquals(annotation.Emulator, emulator));
}
