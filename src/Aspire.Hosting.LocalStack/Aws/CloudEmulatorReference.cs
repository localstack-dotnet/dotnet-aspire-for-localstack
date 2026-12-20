using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class CloudEmulatorReference
{
    internal static IResourceBuilder<TDestination>? TryWithReference<TBackend, TDestination>(
        IResourceBuilder<TDestination> builder, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name)
        where TBackend : class, IAwsEmulatorBackend
        where TDestination : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(source);

        if (source is not IResourceBuilder<TBackend> emulator)
        {
            return null;
        }

        var displayName = emulator.Resource.BackendDisplayName;
        if (connectionName is not null)
        {
            throw new InvalidOperationException($"Reference names are not supported for {displayName} resources.");
        }

        if (optional)
        {
            throw new InvalidOperationException($"Optional references are not supported for {displayName} resources.");
        }

        if (name is not null)
        {
            throw new InvalidOperationException($"Named service references are not supported for {displayName} resources.");
        }

        if (builder.Resource is not IResourceWithWaitSupport waitTarget)
        {
            throw new InvalidOperationException(
                $"The resource '{builder.Resource.Name}' cannot reference {displayName} because it does not support waiting for dependencies.");
        }

        if (emulator.Resource.IsEnabled)
        {
            var waitBuilder = builder as IResourceBuilder<IResourceWithWaitSupport>
                ?? builder.ApplicationBuilder.CreateResourceBuilder(waitTarget);
            Add(waitBuilder, emulator.Resource);
        }

        return builder;
    }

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
