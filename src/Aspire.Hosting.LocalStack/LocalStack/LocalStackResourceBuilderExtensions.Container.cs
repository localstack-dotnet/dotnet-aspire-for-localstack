// ReSharper disable CheckNamespace

using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Container;
using Aspire.Hosting.LocalStack.Internal;
using Aspire.Hosting.LocalStack.LocalStack;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

public static partial class LocalStackResourceBuilderExtensions
{
    /// <summary>Binds a secret parameter as the LocalStack activation token without resolving its value.</summary>
    public static IResourceBuilder<LocalStackResource> WithAuthToken(
        this IResourceBuilder<LocalStackResource> builder, IResourceBuilder<ParameterResource> authToken)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Resource.IsEnabled)
        {
            var source = LocalStackAuthTokenSource.FromParameter(authToken);
            if (builder.ApplicationBuilder.ExecutionContext.IsRunMode)
            {
                LocalStackActivationSetup.BindCallerParameter(builder, source);
            }
        }

        return builder;
    }

    /// <summary>Selects the legacy LocalStack runtime. Apply native image overrides after selecting a preset.</summary>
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
                builder.WithEnvironment(context =>
                {
                    var variables = context.EnvironmentVariables;
                    if (variables.ContainsKey(LocalStackConfigurationKeys.Services) ||
                        variables.ContainsKey(LocalStackConfigurationKeys.EagerServiceLoading))
                    {
                        throw new InvalidOperationException(
                            $"Cannot set '{LocalStackConfigurationKeys.Services}' or '{LocalStackConfigurationKeys.EagerServiceLoading}' " +
                            "when using WithEagerServices. These environment variables are managed automatically.");
                    }

                    variables[LocalStackConfigurationKeys.Services] = string.Join(',', builder.Resource.EagerServices);
                    variables[LocalStackConfigurationKeys.EagerServiceLoading] = "1";
                });
            }

            builder.Resource.SetEagerServices([.. services]);
        }

        return builder;
    }

    /// <summary>Mounts the host Docker socket for LocalStack container-based features.</summary>
    public static IResourceBuilder<LocalStackResource> WithDockerSocket(this IResourceBuilder<LocalStackResource> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        const string socket = "/var/run/docker.sock";
        return builder.Resource.IsEnabled
            ? builder.WithBindMount(socket, socket).WithEnvironment(LocalStackConfigurationKeys.DockerHost, "unix://" + socket)
            : builder;
    }

    /// <summary>Sets the LocalStack container log level.</summary>
    public static IResourceBuilder<LocalStackResource> WithLogLevel(
        this IResourceBuilder<LocalStackResource> builder, LocalStackLogLevel level)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Resource.IsEnabled
            ? builder.WithEnvironment(LocalStackConfigurationKeys.LogLevel, level.ToEnvironmentValue())
            : builder;
    }
}
