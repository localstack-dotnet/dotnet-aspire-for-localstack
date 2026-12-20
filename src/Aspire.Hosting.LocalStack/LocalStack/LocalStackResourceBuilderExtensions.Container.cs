// ReSharper disable CheckNamespace

using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.LocalStack;
using Microsoft.Extensions.Logging;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

public static partial class LocalStackResourceBuilderExtensions
{
    /// <summary>Binds a secret parameter as the LocalStack activation token without resolving its value.</summary>
    /// <param name="builder">The LocalStack resource builder.</param>
    /// <param name="authToken">The secret parameter that supplies <c>LOCALSTACK_AUTH_TOKEN</c>.</param>
    /// <returns>The LocalStack resource builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="authToken"/> is <see langword="null"/> on an enabled resource.</exception>
    /// <exception cref="ArgumentException"><paramref name="authToken"/> is not a secret parameter.</exception>
    /// <remarks>
    /// The parameter wins over AppHost configuration and is bound in run mode only. It also replaces a
    /// <c>LOCALSTACK_AUTH_TOKEN</c> value set with <c>WithEnvironment</c>, and the resource log records a warning
    /// that does not include the value.
    /// On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport]
    public static IResourceBuilder<LocalStackResource> WithAuthToken(
        this IResourceBuilder<LocalStackResource> builder, IResourceBuilder<ParameterResource> authToken)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Resource.IsEnabled)
        {
            ArgumentNullException.ThrowIfNull(authToken);
            if (!authToken.Resource.Secret)
            {
                throw new ArgumentException("The LocalStack activation parameter must be secret.", nameof(authToken));
            }

            if (builder.ApplicationBuilder.ExecutionContext.IsRunMode)
            {
                builder.Resource.ActivationParameter = authToken;
            }
        }

        return builder;
    }

    /// <summary>Selects the qualified legacy LocalStack image, which needs no activation token.</summary>
    /// <param name="builder">The LocalStack resource builder.</param>
    /// <returns>The LocalStack resource builder.</returns>
    /// <remarks>
    /// Registry, image, tag and digest set with Aspire's <c>WithImage*</c> methods win in either call order.
    /// On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport]
    public static IResourceBuilder<LocalStackResource> WithLegacyRuntime(this IResourceBuilder<LocalStackResource> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Resource.IsEnabled && builder.Resource.TryGetLastAnnotation<ContainerImageAnnotation>(out var annotation))
        {
            var catalog = LocalStackRuntimeCatalog.Production;
            var image = LocalStackRuntimeResolver.FromAnnotation(annotation);
            var current = catalog.Current;
            var legacy = catalog.Legacy;
            if (image == current)
            {
                return builder.ConfigureRuntimeImage(legacy);
            }

            // Native Aspire methods can override fields before or after selecting the preset.
            if (string.Equals(image.Tag, current.Tag, StringComparison.Ordinal) &&
                string.Equals(image.Digest, current.Digest, StringComparison.Ordinal) &&
                legacy.Tag is { } legacyTag)
            {
                builder.WithImageTag(legacyTag);
            }
        }

        return builder;
    }

    /// <summary>Eagerly loads the named LocalStack services and requires them to be healthy.</summary>
    /// <param name="builder">The LocalStack resource builder.</param>
    /// <param name="services">LocalStack service names, for example the values of <see cref="Aspire.Hosting.LocalStack.LocalStackServices"/>.</param>
    /// <returns>The LocalStack resource builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/> on an enabled resource.</exception>
    /// <exception cref="ArgumentException">A service name is blank or contains a comma.</exception>
    /// <remarks>
    /// Sets <c>EAGER_SERVICE_LOADING=1</c> and <c>SERVICES</c>, and the health check then requires each service to run.
    /// A nonempty call replaces the previous list; an empty call leaves it unchanged. Setting either variable with
    /// <c>WithEnvironment</c> as well fails environment evaluation, whichever call came first.
    /// On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport]
    public static IResourceBuilder<LocalStackResource> WithEagerServices(
        this IResourceBuilder<LocalStackResource> builder, params string[] services)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Resource.IsEnabled)
        {
            return builder;
        }

        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(static service => string.IsNullOrWhiteSpace(service) || service.Contains(',', StringComparison.Ordinal)))
        {
            throw new ArgumentException("Eager service names must be nonblank and cannot contain commas.", nameof(services));
        }

        if (services.Length > 0)
        {
            if (builder.Resource.EagerServices.IsEmpty)
            {
                // Inspect bindings after the AppHost has added its model callbacks, whichever call came first.
                builder.ApplicationBuilder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
                {
                    builder.WithEnvironment(context => ApplyEagerServices(builder.Resource, context));
                    return Task.CompletedTask;
                });
            }

            builder.Resource.SetEagerServices([.. services]);
        }

        return builder;
    }

    private static void ApplyEagerServices(LocalStackResource resource, EnvironmentCallbackContext context)
    {
        var variables = context.EnvironmentVariables;
        var keys = new[] { LocalStackConfigurationKeys.Services, LocalStackConfigurationKeys.EagerServiceLoading };
        if (Array.Find(keys, variables.ContainsKey) is { } key)
        {
            throw new InvalidOperationException(
                $"Cannot set '{key}' when using WithEagerServices. This environment variable is managed automatically.");
        }

        variables[LocalStackConfigurationKeys.Services] = string.Join(',', resource.EagerServices);
        variables[LocalStackConfigurationKeys.EagerServiceLoading] = "1";
    }

    /// <summary>Mounts the host Docker socket for LocalStack container-based features such as Lambda.</summary>
    /// <param name="builder">The LocalStack resource builder.</param>
    /// <returns>The LocalStack resource builder.</returns>
    /// <remarks>
    /// Bind mounts the socket and sets <c>DOCKER_HOST</c>; neither is set without this call.
    /// On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport]
    public static IResourceBuilder<LocalStackResource> WithDockerSocket(this IResourceBuilder<LocalStackResource> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        const string socket = "/var/run/docker.sock";
        return builder.Resource.IsEnabled
            ? builder.WithBindMount(socket, socket).WithEnvironment(LocalStackConfigurationKeys.DockerHost, "unix://" + socket)
            : builder;
    }

    /// <summary>Sets the LocalStack container log level through <c>LS_LOG</c>.</summary>
    /// <param name="builder">The LocalStack resource builder.</param>
    /// <param name="level">The standard .NET log level written to <c>LS_LOG</c>; <see cref="LogLevel.Error"/> by default.</param>
    /// <returns>The LocalStack resource builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="level"/> is <see cref="LogLevel.Critical"/>, <see cref="LogLevel.None"/>, or not a defined <see cref="LogLevel"/> value on an enabled resource.</exception>
    /// <remarks>
    /// Use <c>WithEnvironment("LS_LOG", "trace-internal")</c> for LocalStack-only levels. The last call wins.
    /// On a disabled resource the call does nothing.
    /// </remarks>
    [AspireExport]
    public static IResourceBuilder<LocalStackResource> WithLogLevel(
        this IResourceBuilder<LocalStackResource> builder, LogLevel level)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Resource.IsEnabled
            ? builder.WithEnvironment(LocalStackConfigurationKeys.LogLevel, level.ToEnvironmentValue())
            : builder;
    }

    /// <summary>Adds a persistent data volume at <c>/var/lib/localstack</c> and enables LocalStack persistence.</summary>
    /// <param name="builder">The LocalStack resource builder.</param>
    /// <param name="name">The optional name of the volume. When omitted, Aspire generates a stable name from the application and resource names.</param>
    /// <returns>The LocalStack resource builder.</returns>
    /// <remarks>
    /// Mounts the volume at <c>/var/lib/localstack</c> and sets <c>PERSISTENCE=1</c> without changing the
    /// container lifetime. Persistence depends on the selected LocalStack image and license entitlement.
    /// On a disabled resource the call does nothing.
    /// </remarks>
    public static IResourceBuilder<LocalStackResource> WithDataVolume(
        this IResourceBuilder<LocalStackResource> builder, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Resource.IsEnabled)
        {
            return builder;
        }

        return builder
            .WithVolume(name ?? VolumeNameGenerator.Generate(builder, "data"), LocalStackConfigurationKeys.DataDirectory)
            .WithEnvironment(LocalStackConfigurationKeys.Persistence, LocalStackConfigurationKeys.PersistenceEnabled);
    }
}
