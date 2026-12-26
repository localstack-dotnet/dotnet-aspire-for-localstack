// ReSharper disable CheckNamespace

using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Floci;
using Microsoft.Extensions.Logging;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

public static partial class FlociAwsResourceBuilderExtensions
{
    /// <summary>Mounts the host Docker socket for Floci container-based features.</summary>
    /// <param name="builder">The Floci resource builder.</param>
    /// <returns>The Floci resource builder.</returns>
    /// <remarks>
    /// Bind mounts <c>/var/run/docker.sock</c> without injecting <c>DOCKER_HOST</c> or forcing the container user to
    /// root. Set <c>FLOCI_RUN_AS_ROOT=true</c> with <c>WithEnvironment</c> when the host socket requires root access.
    /// On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport("withFlociDockerSocket", MethodName = "withDockerSocket")]
    public static IResourceBuilder<FlociAwsResource> WithDockerSocket(this IResourceBuilder<FlociAwsResource> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        const string socket = "/var/run/docker.sock";
        return builder.Resource.IsEnabled
            ? builder.WithBindMount(socket, socket)
            : builder;
    }

    /// <summary>Sets the Floci container log level through <c>QUARKUS_LOG_LEVEL</c>.</summary>
    /// <param name="builder">The Floci resource builder.</param>
    /// <param name="level">The standard .NET log level to map to Quarkus logging.</param>
    /// <returns>The Floci resource builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="level"/> is not a defined <see cref="LogLevel"/> value on an enabled resource.</exception>
    /// <remarks>
    /// Floci defaults to Quarkus <c>INFO</c> when this method is not called. The last call wins.
    /// On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport("withFlociLogLevel", MethodName = "withLogLevel")]
    public static IResourceBuilder<FlociAwsResource> WithLogLevel(
        this IResourceBuilder<FlociAwsResource> builder, LogLevel level)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (!builder.Resource.IsEnabled)
        {
            return builder;
        }

        return builder.WithEnvironment(FlociConfigurationKeys.LogLevel, level.ToEnvironmentValue());
    }

    /// <summary>Adds a persistent data volume at <c>/app/data</c> and enables Floci persistent storage mode.</summary>
    /// <param name="builder">The Floci resource builder.</param>
    /// <param name="name">The optional name of the volume. When omitted, Aspire generates a stable name from the application and resource names.</param>
    /// <returns>The Floci resource builder.</returns>
    /// <remarks>
    /// Mounts the volume at <c>/app/data</c> and sets <c>FLOCI_STORAGE_MODE=persistent</c> without changing the
    /// container lifetime. On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport("withFlociDataVolume", MethodName = "withDataVolume")]
    public static IResourceBuilder<FlociAwsResource> WithDataVolume(
        this IResourceBuilder<FlociAwsResource> builder, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (!builder.Resource.IsEnabled)
        {
            return builder;
        }

        return builder
            .WithVolume(name ?? VolumeNameGenerator.Generate(builder, "data"), FlociConfigurationKeys.DataDirectory)
            .WithEnvironment(FlociConfigurationKeys.StorageMode, FlociConfigurationKeys.StorageModePersistent);
    }

    /// <summary>Requires the named AWS services to be enabled on Floci before the resource reports healthy.</summary>
    /// <param name="builder">The Floci resource builder.</param>
    /// <param name="services">AWS services from <see cref="AwsEmulatorService"/> to verify as enabled in Floci's status endpoint.</param>
    /// <returns>The Floci resource builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/> on an enabled resource.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An element of <paramref name="services"/> is not a defined <see cref="AwsEmulatorService"/> value on an enabled resource.</exception>
    /// <remarks>
    /// Floci enables services at boot rather than lazy-loading them, so this method writes no service-loading environment
    /// variables and keeps unrelated services enabled. After <c>/_floci/init</c> reports ready, the health check also
    /// verifies that every mapped external status key in <c>/_floci/health</c> reports <c>running</c> (enabled).
    /// Services that Floci does not list, services hidden from <c>/_floci/health</c> (such as <see cref="AwsEmulatorService.Sts"/>),
    /// and unmatched Floci images are rejected before startup. A nonempty call replaces the previous list; an empty call
    /// leaves it unchanged. On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport("withFlociEagerServices", MethodName = "withEagerServices")]
    public static IResourceBuilder<FlociAwsResource> WithEagerServices(
        this IResourceBuilder<FlociAwsResource> builder, params AwsEmulatorService[] services)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (!builder.Resource.IsEnabled)
        {
            return builder;
        }

        AwsServiceRequirements.ValidateArguments(services);

        if (services.Length > 0)
        {
            builder.Resource.SetRequiredServices([.. services]);
        }

        return builder;
    }
}
