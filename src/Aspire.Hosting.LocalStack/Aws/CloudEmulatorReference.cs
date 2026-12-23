using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class CloudEmulatorReference
{
    internal static IResourceBuilder<TDestination>? TryWithReference<TBackend, TDestination>(
        IResourceBuilder<TDestination> builder, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name)
        where TBackend : class, IAwsEmulatorBackend
        where TDestination : IResourceWithEnvironment =>
        EmulatorReference.TryWithReference<TBackend, TDestination>(builder, source, connectionName, optional, name,
            static emulator => emulator.BackendDisplayName,
            static (workload, emulator) =>
            {
                if (emulator.IsEnabled)
                {
                    Add(workload, emulator);
                }
            });

    /// <summary>
    /// Makes a workload wait for the emulator, draws the dashboard relationship and marks the workload as an explicit
    /// reference. Repeated calls add nothing.
    /// </summary>
    internal static void Add<TDestination>(IResourceBuilder<TDestination> workload, IAwsEmulatorBackend emulator)
        where TDestination : IResourceWithWaitSupport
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
