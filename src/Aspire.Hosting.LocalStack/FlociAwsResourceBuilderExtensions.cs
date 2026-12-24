// ReSharper disable CheckNamespace

using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;
using Aspire.Hosting.LocalStack;
using Aspire.Hosting.LocalStack.Ats;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Floci;
using Aspire.Hosting.LocalStack.Internal;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

/// <summary>
/// Provides extension methods for adding Floci AWS emulator resources to the application model.
/// </summary>
public static partial class FlociAwsResourceBuilderExtensions
{
    /// <summary>
    /// Declares a Floci AWS emulator and adds its container to the application model when enabled.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="configure">Optional action applied after binding AppHost configuration.</param>
    /// <returns>A resource builder, even when <see cref="FlociAwsResource.IsEnabled"/> is false.</returns>
    /// <remarks>
    /// In run mode, an enabled emulator auto-wires every CloudFormation template, imported CloudFormation stack,
    /// CDK stack and Lambda event source poller in the application model, whichever order they are declared in,
    /// as well as every project, executable, Dockerfile build and signalled container. Startup rejects a second
    /// enabled AWS cloud emulator or DynamoDB Local alongside an enabled Floci AWS resource.
    /// </remarks>
    [AspireExportIgnore(Reason = "Polyglot AppHosts use the internal addFlociForAws export with FlociAwsOptions.")]
    public static IResourceBuilder<FlociAwsResource> AddFlociForAws(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name = "floci",
        Action<FlociAwsHostingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var options = new FlociAwsHostingOptions();
        builder.Configuration.GetSection(FlociConfigurationKeys.Section).Bind(options);
        configure?.Invoke(options);

        var resource = new FlociAwsResource(name, options);
        if (resource.IsEnabled)
        {
            AwsEmulatorIdentityBinding.ValidateOptions(
                "Floci", options.Region, options.AccessKeyId, options.SecretAccessKey, options.SessionToken, options.ConnectionStyle);
        }

        AwsBridge.EnsureRegistered(builder, resource);
        if (!resource.IsEnabled)
        {
            return builder.CreateResourceBuilder(resource);
        }

        var hostEndpoint = new EndpointReference(resource, FlociAwsResource.PrimaryEndpointName, KnownNetworkIdentifiers.LocalhostNetwork);
        var resourceBuilder = builder.AddResource(resource)
            .WithImage(FlociAwsContainerImageTags.Image)
            .WithImageRegistry(FlociAwsContainerImageTags.Registry)
            .WithImageTag(FlociAwsContainerImageTags.Tag)
            .WithHttpEndpoint(targetPort: Constants.DefaultContainerPort, name: FlociAwsResource.PrimaryEndpointName)
            .WithLifetime(ContainerLifetime.Session)
            .WithEnvironment(context => context.EnvironmentVariables[FlociConfigurationKeys.BaseUrl] = hostEndpoint.Property(EndpointProperty.Url))
            .WithEnvironment(context => context.EnvironmentVariables[FlociConfigurationKeys.DefaultRegion] = resource.Identity.Region)
            .WithEnvironment(FlociConfigurationKeys.StorageMode, FlociConfigurationKeys.StorageModeMemory)
            .WithExternalHttpEndpoints()
            .ExcludeFromManifest(); // Floci is for local development only

        resourceBuilder.ConfigureHealthCheck(builder);
        EmulatorDetails.Show(resourceBuilder, "Floci for AWS", resource.PrimaryEndpoint, AwsEmulatorHealthClient.ClientName, "/_floci/info", resource.ResolveRequiredServiceKeys);
        EmulatorCommands.AddTo(resourceBuilder);
        return resourceBuilder;
    }

    /// <summary>Declares a Floci AWS emulator and adds its container to the application model when enabled.</summary>
    /// <param name="builder">The application builder.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="options">Optional overrides applied after binding AppHost configuration.</param>
    /// <returns>A resource builder, even when the emulator is disabled.</returns>
    [AspireExport("addFlociForAws")]
    internal static IResourceBuilder<FlociAwsResource> AddFlociForAwsForPolyglot(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name,
        FlociAwsOptions? options = null) =>
        builder.AddFlociForAws(name, options is null ? null : boundOptions =>
        {
            boundOptions.Enabled = options.Enabled ?? boundOptions.Enabled;
            boundOptions.Region = options.Region ?? boundOptions.Region;
            boundOptions.AccessKeyId = options.AccessKeyId ?? boundOptions.AccessKeyId;
            boundOptions.SecretAccessKey = options.SecretAccessKey ?? boundOptions.SecretAccessKey;
            boundOptions.SessionToken = options.SessionToken ?? boundOptions.SessionToken;
            boundOptions.ConnectionStyle = options.ConnectionStyle ?? boundOptions.ConnectionStyle;
            boundOptions.ShowResources = options.ShowResources ?? boundOptions.ShowResources;
        });

    /// <summary>Makes a workload wait for the Floci AWS emulator and draws the dashboard relationship to it.</summary>
    /// <typeparam name="TDestination">The workload resource type.</typeparam>
    /// <param name="builder">The workload resource builder.</param>
    /// <param name="emulator">The Floci resource builder returned by <c>AddFlociForAws</c>.</param>
    /// <returns>The workload resource builder.</returns>
    /// <remarks>
    /// A referenced container is auto-wired with its connection style; projects and executables are auto-wired with
    /// or without the call. The call adds no connection string and does nothing when the emulator is disabled.
    /// Calling it again with the same emulator adds nothing.
    /// </remarks>
    [AspireExportIgnore(Reason = "Polyglot AppHosts use the core withReference dispatcher via IResourceWithCustomWithReference<FlociAwsResource>.")]
    public static IResourceBuilder<TDestination> WithReference<TDestination>(
        this IResourceBuilder<TDestination> builder, IResourceBuilder<FlociAwsResource> emulator)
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

    /// <summary>Uses the AWS SDK configuration as a fallback source for the Floci region.</summary>
    /// <param name="builder">The Floci resource builder.</param>
    /// <param name="awsConfig">The configuration whose region to use when no explicit region is set.</param>
    /// <returns>The Floci resource builder.</returns>
    [AspireExport("withFlociAwsSdkConfigReference", MethodName = "withAWSSDKConfigReference")]
    public static IResourceBuilder<FlociAwsResource> WithReference(
        this IResourceBuilder<FlociAwsResource> builder, IAWSSDKConfig awsConfig)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(awsConfig);

        return builder.Resource.IsEnabled
            ? builder.WithAnnotation(new AwsSdkConfigReferenceAnnotation(awsConfig), ResourceAnnotationMutationBehavior.Replace)
            : builder;
    }

    private static void ConfigureHealthCheck(
        this IResourceBuilder<FlociAwsResource> resourceBuilder,
        IDistributedApplicationBuilder builder)
    {
        var healthCheckName = FlociHealthCheck.RegistrationName(resourceBuilder.Resource.Name);
        AwsEmulatorHealthClient.EnsureRegistered(builder.Services);

        var resource = resourceBuilder.Resource;
        var endpoint = resourceBuilder.GetEndpoint(FlociAwsResource.PrimaryEndpointName); // Not the public object: it keeps the first answer of IsAllocated, also a "no".
        var registration = new HealthCheckRegistration(
            healthCheckName,
            sp =>
            {
                if (!endpoint.IsAllocated)
                {
                    throw new InvalidOperationException($"Floci endpoint '{FlociAwsResource.PrimaryEndpointName}' not yet allocated.");
                }

                var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
                var baseUrl = endpoint.Url.TrimEnd('/');
                var healthCheckUrl = new Uri($"{baseUrl}/_floci/init");

                return new FlociHealthCheck(httpClientFactory, healthCheckUrl, resource.ResolveRequiredServiceKeys());
            },
            failureStatus: null,
            tags: ["floci"]);
        builder.Services.AddHealthChecks().Add(registration);

        resourceBuilder.WithHealthCheck(healthCheckName);
    }
}
