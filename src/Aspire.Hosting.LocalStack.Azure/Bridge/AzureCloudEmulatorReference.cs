using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

internal static class AzureCloudEmulatorReference
{
    internal static IResourceBuilder<TDestination>? TryWithReference<TBackend, TDestination>(
        IResourceBuilder<TDestination> builder, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name)
        where TBackend : class, IAzureEmulatorBackend
        where TDestination : IResourceWithEnvironment =>
        EmulatorReference.TryWithReference<TBackend, TDestination>(builder, source, connectionName, optional, name,
            static emulator => emulator.BackendDisplayName,
            static (workload, emulator) =>
            {
                if (emulator.IsEnabled && workload.ApplicationBuilder.ExecutionContext.IsRunMode)
                {
                    Add(workload, emulator);
                }
            });

    internal static void Add<TDestination>(IResourceBuilder<TDestination> workload, IAzureEmulatorBackend emulator)
        where TDestination : IResourceWithWaitSupport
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
