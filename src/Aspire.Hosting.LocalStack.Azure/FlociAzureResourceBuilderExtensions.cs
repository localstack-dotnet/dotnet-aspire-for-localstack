using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure;
using Aspire.Hosting.LocalStack.Azure.Ats;
using Aspire.Hosting.LocalStack.Azure.Bridge;
using Aspire.Hosting.LocalStack.Azure.Floci;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

/// <summary>
/// Provides extension methods for adding Floci Azure emulator resources to an Aspire application model.
/// </summary>
public static class FlociAzureResourceBuilderExtensions
{
    /// <summary>
    /// Declares a Floci Azure emulator and adds its container to the application model in run mode when enabled.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The resource name.</param>
    /// <param name="configure">Optional action applied after binding AppHost configuration.</param>
    /// <returns>A non-null resource builder, even when <see cref="FlociAzureResource.IsEnabled"/> is <see langword="false"/>.</returns>
    [AspireExportIgnore(Reason = "AppHosts in TypeScript and Go use the internal addFlociForAzure export with AzureEmulatorOptions.")]
    public static IResourceBuilder<FlociAzureResource> AddFlociForAzure(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name = "floci-azure",
        Action<FlociAzureHostingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var options = new FlociAzureHostingOptions();
        builder.Configuration.GetSection(FlociAzureConfigurationKeys.Section).Bind(options);
        configure?.Invoke(options);

        var resource = new FlociAzureResource(name, options);
        AzureBridge.EnsureRegistered(builder, resource);

        if (!resource.IsEnabled || !builder.ExecutionContext.IsRunMode)
        {
            return builder.CreateResourceBuilder(resource);
        }

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, FlociAzureCaBundleLifetime>());

        var resourceBuilder = builder.AddResource(resource)
            .WithImage(FlociAzureContainerImageTags.Image)
            .WithImageRegistry(FlociAzureContainerImageTags.Registry)
            .WithImageTag(FlociAzureContainerImageTags.Tag)
            .WithHttpEndpoint(targetPort: FlociAzureContainerImageTags.DefaultContainerPort, name: FlociAzureResource.PrimaryEndpointName)
            .WithEnvironment(FlociAzureConfigurationKeys.TlsEnabled, "true")
            .WithEnvironment(FlociAzureConfigurationKeys.Port, FlociAzureContainerImageTags.DefaultContainerPort.ToString(CultureInfo.InvariantCulture))
            .WithEnvironment(FlociAzureConfigurationKeys.Hostname, resource.ContainerHostName)
            .WithEnvironment(FlociAzureConfigurationKeys.ManagedIdentityHeaderSecret, resource.ManagedIdentityHeaderSecret)
            .WithLifetime(ContainerLifetime.Session)
            .WithExternalHttpEndpoints()
            .ExcludeFromManifest();

        FlociAzureDeveloperCertificate.Configure(resourceBuilder);
        ConfigureHealthCheck(resourceBuilder, builder);
        EmulatorDetails.Show(resourceBuilder, "Floci for Azure", resource.PrimaryEndpoint, FlociAzureConfigurationKeys.HealthClientName, "/_floci/info");
        EmulatorInventory.AddCommand(resourceBuilder, "Shows the Azure resources inside the emulator, by service.");
        return resourceBuilder;
    }

    /// <summary>Declares a Floci Azure emulator and adds its container to the application model when enabled.</summary>
    /// <param name="builder">The application builder.</param>
    /// <param name="name">The resource name.</param>
    /// <param name="options">Optional overrides applied after binding AppHost configuration.</param>
    /// <returns>A resource builder, even when the emulator is disabled.</returns>
    [AspireExport("addFlociForAzure")]
    internal static IResourceBuilder<FlociAzureResource> AddFlociForAzureForPolyglot(
        this IDistributedApplicationBuilder builder, [ResourceName] string name, AzureEmulatorOptions? options = null) =>
        builder.AddFlociForAzure(name, bound =>
        {
            bound.Enabled = options?.Enabled ?? bound.Enabled;
            bound.ShowResources = options?.ShowResources ?? bound.ShowResources;
        });

    /// <summary>
    /// Makes a workload wait for the Floci Azure emulator and records the dashboard relationship once.
    /// Does nothing when the emulator is disabled or in publish mode.
    /// </summary>
    /// <typeparam name="TDestination">The workload resource type.</typeparam>
    /// <param name="builder">The workload resource builder.</param>
    /// <param name="emulator">The Floci Azure resource builder returned by <see cref="AddFlociForAzure"/>.</param>
    /// <returns>The workload resource builder.</returns>
    [AspireExportIgnore(Reason = "AppHosts in TypeScript and Go use the core withReference dispatcher via IResourceWithCustomWithReference.")]
    public static IResourceBuilder<TDestination> WithReference<TDestination>(
        this IResourceBuilder<TDestination> builder,
        IResourceBuilder<FlociAzureResource> emulator)
        where TDestination : IResourceWithEnvironment, IResourceWithWaitSupport
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(emulator);

        if (emulator.Resource.IsEnabled && builder.ApplicationBuilder.ExecutionContext.IsRunMode)
        {
            AzureCloudEmulatorReference.Add(builder, emulator.Resource);
        }

        return builder;
    }

    internal static string GetHealthCheckName(string resourceName) =>
        FlociAzureConfigurationKeys.HealthCheckNamePrefix + "_" + resourceName;

    private static void ConfigureHealthCheck(
        IResourceBuilder<FlociAzureResource> resourceBuilder,
        IDistributedApplicationBuilder builder)
    {
        var healthCheckName = GetHealthCheckName(resourceBuilder.Resource.Name);
        AzureHealthClientRegistration.EnsureRegistered(builder.Services, FlociAzureConfigurationKeys.HealthClientName);

        var endpoint = resourceBuilder.Resource.PrimaryEndpoint;
        var registration = new HealthCheckRegistration(
            healthCheckName,
            sp =>
            {
                if (!endpoint.IsAllocated)
                {
                    throw new InvalidOperationException(
                        $"Floci Azure endpoint '{FlociAzureResource.PrimaryEndpointName}' is not yet allocated.");
                }

                var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
                var baseUrl = endpoint.Url.TrimEnd('/');
                return new FlociAzureHealthCheck(httpClientFactory, new Uri($"{baseUrl}/_floci/health"));
            },
            failureStatus: null,
            tags: ["floci-azure"]);

        builder.Services.AddHealthChecks().Add(registration);
        resourceBuilder.WithHealthCheck(healthCheckName);
    }
}
