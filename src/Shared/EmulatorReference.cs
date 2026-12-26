using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>What <c>WithReference(emulator)</c> does, the same for every emulator.</summary>
internal static class EmulatorReference
{
    /// <summary>
    /// Makes a workload wait for the emulator, draws the dashboard relationship and marks the workload as an explicit
    /// reference. Repeated calls add nothing, and neither does a disabled emulator, or one that is left out of a publish.
    /// </summary>
    internal static void Add<TDestination>(IResourceBuilder<TDestination> workload, ICloudEmulator emulator)
        where TDestination : IResourceWithWaitSupport
    {
        var app = workload.ApplicationBuilder;

        if (!emulator.IsEnabled || (!app.ExecutionContext.IsRunMode && !app.Resources.Contains(emulator)) || References(workload.Resource, emulator))
        {
            return;
        }

        workload.WaitFor(app.CreateResourceBuilder(emulator))
            .WithReferenceRelationship(emulator)
            .WithAnnotation(new CloudEmulatorReferenceAnnotation(emulator));
    }

    internal static bool References(IResource workload, ICloudEmulator emulator) =>
        workload.Annotations.OfType<CloudEmulatorReferenceAnnotation>()
            .Any(annotation => ReferenceEquals(annotation.Emulator, emulator));

    /// <summary>
    /// For an AppHost in TypeScript or Go. Returns <see langword="null"/> when the source is another resource, so that Aspire handles the reference.
    /// </summary>
    internal static IResourceBuilder<TDestination>? TryWithReference<TEmulator, TDestination>(
        IResourceBuilder<TDestination> builder, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name)
        where TEmulator : class, ICloudEmulator
        where TDestination : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(source);

        if (source is not IResourceBuilder<TEmulator> emulator)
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

        Add(builder as IResourceBuilder<IResourceWithWaitSupport> ?? builder.ApplicationBuilder.CreateResourceBuilder(waitTarget), emulator.Resource);
        return builder;
    }
}

/// <summary>Marks a workload that references a cloud emulator explicitly.</summary>
internal sealed record CloudEmulatorReferenceAnnotation(IResource Emulator) : IResourceAnnotation;
