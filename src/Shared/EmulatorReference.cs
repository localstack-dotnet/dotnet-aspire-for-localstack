using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>What <c>withReference(emulator)</c> of an AppHost in TypeScript or Go does, the same for every emulator.</summary>
internal static class EmulatorReference
{
    /// <summary>Returns <see langword="null"/> when the source is another resource, so that Aspire handles the reference.</summary>
    internal static IResourceBuilder<TDestination>? TryWithReference<TEmulator, TDestination>(
        IResourceBuilder<TDestination> builder, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name,
        Func<TEmulator, string> getDisplayName, Action<IResourceBuilder<IResourceWithWaitSupport>, TEmulator> add)
        where TEmulator : class, IResource
        where TDestination : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(source);

        if (source is not IResourceBuilder<TEmulator> emulator)
        {
            return null;
        }

        var displayName = getDisplayName(emulator.Resource);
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

        add(builder as IResourceBuilder<IResourceWithWaitSupport> ?? builder.ApplicationBuilder.CreateResourceBuilder(waitTarget), emulator.Resource);
        return builder;
    }
}
