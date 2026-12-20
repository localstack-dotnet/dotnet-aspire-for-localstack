// ReSharper disable CheckNamespace

using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;
using Aspire.Hosting.LocalStack;
using Aspire.Hosting.LocalStack.Ats;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Container;
using Aspire.Hosting.LocalStack.Internal;
using Aspire.Hosting.LocalStack.LocalStack;
using Aspire.Hosting.Lifecycle;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

/// <summary>
/// Provides extension methods for adding LocalStack resources to the application model.
/// </summary>
public static partial class LocalStackResourceBuilderExtensions
{
    /// <summary>
    /// Declares a LocalStack emulator and adds its container to the application model when enabled.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="configure">Optional action applied after binding AppHost configuration.</param>
    /// <returns>A resource builder, even when <see cref="LocalStackResource.IsEnabled"/> is false.</returns>
    /// <remarks>
    /// Configure the container on the returned builder with Aspire's container methods, such as <c>WithLifetime</c>,
    /// <c>WithImage</c>, <c>WithEndpoint</c> and <c>WithEnvironment</c>, and with the LocalStack methods such as
    /// <c>WithLegacyRuntime</c> and <c>WithAuthToken</c>. In run mode, an enabled emulator auto-wires every
    /// CloudFormation template, imported CloudFormation stack, CDK stack and Lambda event source poller in the
    /// application model, whichever order they are declared in. It also auto-wires every project and executable,
    /// every container that references an AWS resource, an AWS SDK configuration or the emulator, and every container
    /// built from a Dockerfile, each with one connection style. Startup rejects a second AWS cloud emulator or
    /// DynamoDB Local alongside an enabled LocalStack resource before starting resources. When the qualified current
    /// image has no configured activation token, that resource reaches <c>FailedToStart</c> and <c>StartAsync</c> does
    /// not throw.
    /// </remarks>
    [AspireExportIgnore(Reason = "Polyglot AppHosts use the internal addLocalStack export with LocalStackOptions.")]
    public static IResourceBuilder<LocalStackResource> AddLocalStack(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name = "localstack",
        Action<LocalStackHostingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var options = new LocalStackHostingOptions();
        builder.Configuration.GetSection(LocalStackConfigurationKeys.Section).Bind(options);
        configure?.Invoke(options);

        if (builder.Configuration.GetChildren().Any(static section =>
                string.Equals(section.Key, LocalStackConfigurationKeys.LegacySection, StringComparison.OrdinalIgnoreCase)))
        {
            builder.Services.TryAddEventingSubscriber<LocalStackLegacyConfigurationWarning>();
        }

        var resource = new LocalStackResource(name, options);
        if (resource.IsEnabled)
        {
            ValidateHostingOptions(options);
        }

        AwsBridge.EnsureRegistered(builder, resource);
        if (!resource.IsEnabled)
        {
            return builder.CreateResourceBuilder(resource);
        }

        if (builder.ExecutionContext.IsRunMode)
        {
            LocalStackActivationImageCapture.Register(builder.Services);
        }

        var resourceBuilder = builder.AddResource(resource)
            .ConfigureRuntimeImage(LocalStackRuntimeCatalog.Production.Current)
            .WithHttpEndpoint(targetPort: Constants.DefaultContainerPort, name: LocalStackResource.PrimaryEndpointName)
            .WithLifetime(ContainerLifetime.Session)
            .WithLogLevel(LocalStackLogLevel.Error)
            .WithEnvironment(LocalStackConfigurationKeys.SqsEndpointStrategy, LocalStackConfigurationKeys.SqsEndpointStrategyDynamic)
            .WithExternalHttpEndpoints()
            .ExcludeFromManifest(); // LocalStack is for local development only

        resourceBuilder.ConfigureHealthCheck(builder);
        return resourceBuilder;
    }

    /// <summary>
    /// Declares a LocalStack emulator and adds its container to the application model when enabled.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="options">Optional settings applied after binding AppHost configuration. Omitted properties keep their configured values.</param>
    /// <returns>A resource builder, even when <see cref="LocalStackResource.IsEnabled"/> is false.</returns>
    [AspireExport("addLocalStack")]
    internal static IResourceBuilder<LocalStackResource> AddLocalStackForPolyglot(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name,
        LocalStackOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return builder.AddLocalStack(name, options is null ? null : hostingOptions => ApplyPolyglotOptions(hostingOptions, options));
    }

    private static void ApplyPolyglotOptions(LocalStackHostingOptions target, LocalStackOptions source)
    {
        if (source.Enabled is { } enabled)
        {
            target.Enabled = enabled;
        }

        if (source.Region is not null)
        {
            target.Region = source.Region;
        }

        if (source.AccessKeyId is not null)
        {
            target.AccessKeyId = source.AccessKeyId;
        }

        if (source.SecretAccessKey is not null)
        {
            target.SecretAccessKey = source.SecretAccessKey;
        }

        if (source.SessionToken is not null)
        {
            target.SessionToken = source.SessionToken;
        }

        if (source.ConnectionStyle is { } connectionStyle)
        {
            target.ConnectionStyle = connectionStyle;
        }
    }

    /// <summary>Makes a workload wait for the LocalStack emulator and draws the dashboard relationship to it.</summary>
    /// <typeparam name="TDestination">The workload resource type.</typeparam>
    /// <param name="builder">The workload resource builder.</param>
    /// <param name="emulator">The LocalStack resource builder returned by <c>AddLocalStack</c>.</param>
    /// <returns>The workload resource builder.</returns>
    /// <remarks>
    /// A referenced container is auto-wired with its connection style; projects and executables are auto-wired with
    /// or without the call. The call adds no connection string and does nothing when the emulator is disabled.
    /// Calling it again with the same emulator adds nothing.
    /// </remarks>
    [AspireExportIgnore(Reason = "Polyglot AppHosts use the core withReference dispatcher via IResourceWithCustomWithReference<LocalStackResource>.")]
    public static IResourceBuilder<TDestination> WithReference<TDestination>(
        this IResourceBuilder<TDestination> builder, IResourceBuilder<LocalStackResource> emulator)
        where TDestination : IResourceWithEnvironment, IResourceWithWaitSupport
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(emulator);

        if (emulator.Resource.IsEnabled)
        {
            CloudEmulatorReference.Add(builder, emulator.Resource);
        }

        return builder;
    }

    /// <summary>Uses the AWS SDK configuration as a fallback source for the LocalStack region.</summary>
    /// <param name="builder">The LocalStack resource builder.</param>
    /// <param name="awsConfig">The configuration whose region to use when no explicit region is set.</param>
    /// <returns>The LocalStack resource builder.</returns>
    [AspireExport("withAWSSDKConfigReference")]
    public static IResourceBuilder<LocalStackResource> WithReference(
        this IResourceBuilder<LocalStackResource> builder, IAWSSDKConfig awsConfig)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(awsConfig);

        return builder.Resource.IsEnabled
            ? builder.WithAnnotation(new AwsSdkConfigReferenceAnnotation(awsConfig), ResourceAnnotationMutationBehavior.Replace)
            : builder;
    }

    private static void ValidateHostingOptions(LocalStackHostingOptions options)
    {
        List<string> invalid = [];
        if (options.Region is not null && string.IsNullOrWhiteSpace(options.Region))
        {
            invalid.Add(nameof(options.Region));
        }

        if (string.IsNullOrWhiteSpace(options.AccessKeyId))
        {
            invalid.Add(nameof(options.AccessKeyId));
        }

        if (string.IsNullOrWhiteSpace(options.SecretAccessKey))
        {
            invalid.Add(nameof(options.SecretAccessKey));
        }

        if (options.SessionToken is not null && string.IsNullOrWhiteSpace(options.SessionToken))
        {
            invalid.Add(nameof(options.SessionToken));
        }

        if (options.ConnectionStyle is { } style && !Enum.IsDefined(style))
        {
            invalid.Add(nameof(options.ConnectionStyle));
        }

        if (invalid.Count > 0)
        {
            throw new DistributedApplicationException(
                $"LocalStack hosting configuration is enabled but the following properties are missing, empty or invalid: {string.Join(", ", invalid)}.");
        }
    }

    private static IResourceBuilder<LocalStackResource> ConfigureRuntimeImage(
        this IResourceBuilder<LocalStackResource> builder,
        LocalStackRuntimeImage image)
    {
        builder.WithImage(image.Image).WithImageRegistry(image.Registry);
        if (image.Digest is { } digest)
        {
            return builder.WithImageSHA256(digest);
        }

        return image.Tag is { } tag ? builder.WithImageTag(tag) : builder;
    }

    private static void ConfigureHealthCheck(
        this IResourceBuilder<LocalStackResource> resourceBuilder,
        IDistributedApplicationBuilder builder)
    {
        var healthCheckName = GetHealthCheckName(resourceBuilder.Resource.Name);
        ConfigureHealthClient(builder.Services);

        var resource = resourceBuilder.Resource;
        var endpoint = resource.PrimaryEndpoint;
        var registration = new HealthCheckRegistration(
            healthCheckName,
            sp =>
            {
                if (!endpoint.IsAllocated)
                {
                    throw new InvalidOperationException($"LocalStack endpoint '{LocalStackResource.PrimaryEndpointName}' not yet allocated.");
                }

                var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
                var baseUrl = endpoint.Url.TrimEnd('/');
                var healthCheckUrl = new Uri($"{baseUrl}{Constants.LocalStackHealthPath}");

                return new LocalStackHealthCheck(httpClientFactory, healthCheckUrl, resource.EagerServices);
            },
            failureStatus: null,
            tags: ["localstack", "lazy"]);
        resource.HealthCheckRegistration = registration;
        builder.Services.AddHealthChecks().Add(registration);

        // Associate the health check with the resource
        resourceBuilder.WithHealthCheck(healthCheckName);
    }

    internal static string GetHealthCheckName(string resourceName) => Constants.LocalStackHealthCheckName + "_" + resourceName;

    private static void ConfigureHealthClient(IServiceCollection services)
    {
        // Each emulator has its own health check; the named client and its log filters are shared.
        if (services.Any(static descriptor => descriptor.ServiceType == typeof(LocalStackHealthClientRegistration)))
        {
            return;
        }

        services.AddSingleton(new LocalStackHealthClientRegistration());
        services.AddHttpClient(Constants.LocalStackHealthClientName, client => client.Timeout = TimeSpan.FromSeconds(5));
        services.AddLogging(logging =>
        {
            logging.AddFilter($"System.Net.Http.HttpClient.{Constants.LocalStackHealthClientName}.ClientHandler", LogLevel.Warning);
            logging.AddFilter($"System.Net.Http.HttpClient.{Constants.LocalStackHealthClientName}.LogicalHandler", LogLevel.Warning);
        });
    }

    private sealed class LocalStackHealthClientRegistration;
}
