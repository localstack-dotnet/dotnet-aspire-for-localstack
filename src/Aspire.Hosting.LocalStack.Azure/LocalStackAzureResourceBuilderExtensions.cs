using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure;
using Aspire.Hosting.LocalStack.Azure.Ats;
using Aspire.Hosting.LocalStack.Azure.Bridge;
using Aspire.Hosting.LocalStack.Azure.LocalStack;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

/// <summary>
/// Provides extension methods for adding LocalStack Azure emulator resources to an Aspire application model.
/// </summary>
public static class LocalStackAzureResourceBuilderExtensions
{
    /// <summary>
    /// Declares a LocalStack Azure emulator and adds its container to the application model in run mode when enabled.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The resource name.</param>
    /// <param name="configure">Optional action applied after binding AppHost configuration.</param>
    /// <returns>A non-null resource builder, even when <see cref="LocalStackAzureResource.IsEnabled"/> is <see langword="false"/>.</returns>
    [AspireExportIgnore(Reason = "AppHosts in TypeScript and Go use the internal addLocalStackForAzure export with AzureEmulatorOptions.")]
    public static IResourceBuilder<LocalStackAzureResource> AddLocalStackForAzure(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name = "localstack-azure",
        Action<LocalStackAzureHostingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var options = new LocalStackAzureHostingOptions();
        builder.Configuration.GetSection(LocalStackAzureConfigurationKeys.Section).Bind(options);
        configure?.Invoke(options);

        var resource = new LocalStackAzureResource(name, options);
        AzureBridge.EnsureRegistered(builder, resource);

        if (!resource.IsEnabled || !builder.ExecutionContext.IsRunMode)
        {
            return builder.CreateResourceBuilder(resource);
        }

        LocalStackActivationImageCapture.Register(builder.Services);

        // The emulator answers ARM requests, and builds the addresses it returns, only for the host and port it advertises.
        var hostEndpoint = new EndpointReference(resource, LocalStackAzureResource.PrimaryEndpointName, KnownNetworkIdentifiers.LocalhostNetwork);
        var resourceBuilder = builder.AddResource(resource)
            .WithImage(LocalStackAzureContainerImageTags.Image)
            .WithImageRegistry(LocalStackAzureContainerImageTags.Registry)
            .WithImageTag(LocalStackAzureContainerImageTags.Tag)
            .WithHttpEndpoint(targetPort: LocalStackAzureContainerImageTags.DefaultContainerPort, name: LocalStackAzureResource.PrimaryEndpointName)
            .WithEnvironment(
                LocalStackAzureConfigurationKeys.LocalStackHost,
                ReferenceExpression.Create($"localhost.localstack.cloud:{hostEndpoint.Property(EndpointProperty.Port)}"))
            // An app in a container uses the advertised port too. The first two are LocalStack's own default.
            .WithEnvironment(
                LocalStackAzureConfigurationKeys.GatewayListen,
                ReferenceExpression.Create($"0.0.0.0:4566,0.0.0.0:443,0.0.0.0:{hostEndpoint.Property(EndpointProperty.Port)}"))
            .WithLifetime(ContainerLifetime.Session)
            .WithExternalHttpEndpoints()
            .ExcludeFromManifest();

        LocalStackAzureIdentityForwarder.Add(resourceBuilder);
        ConfigureHealthCheck(resourceBuilder, builder);
        EmulatorDetails.Show(resourceBuilder, "LocalStack for Azure", resource.PrimaryEndpoint, LocalStackAzureConfigurationKeys.HealthClientName, "/_localstack/info");
        EmulatorInventory.AddCommand(resourceBuilder, "Shows the Azure resources inside the emulator, by service.");
        return resourceBuilder;
    }

    /// <summary>Declares a LocalStack Azure emulator and adds its container to the application model when enabled.</summary>
    /// <param name="builder">The application builder.</param>
    /// <param name="name">The resource name.</param>
    /// <param name="options">Optional overrides applied after binding AppHost configuration.</param>
    /// <returns>A resource builder, even when the emulator is disabled.</returns>
    [AspireExport("addLocalStackForAzure")]
    internal static IResourceBuilder<LocalStackAzureResource> AddLocalStackForAzureForPolyglot(
        this IDistributedApplicationBuilder builder, [ResourceName] string name, AzureEmulatorOptions? options = null) =>
        builder.AddLocalStackForAzure(name, bound =>
        {
            bound.Enabled = options?.Enabled ?? bound.Enabled;
            bound.ShowResources = options?.ShowResources ?? bound.ShowResources;
        });

    /// <summary>
    /// Makes a workload wait for the LocalStack Azure emulator and records the dashboard relationship once.
    /// Does nothing when the emulator is disabled or in publish mode.
    /// </summary>
    /// <typeparam name="TDestination">The workload resource type.</typeparam>
    /// <param name="builder">The workload resource builder.</param>
    /// <param name="emulator">The LocalStack Azure resource builder returned by <see cref="AddLocalStackForAzure"/>.</param>
    /// <returns>The workload resource builder.</returns>
    [AspireExportIgnore(Reason = "AppHosts in TypeScript and Go use the core withReference dispatcher via IResourceWithCustomWithReference.")]
    public static IResourceBuilder<TDestination> WithReference<TDestination>(
        this IResourceBuilder<TDestination> builder,
        IResourceBuilder<LocalStackAzureResource> emulator)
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

    /// <summary>
    /// Binds a secret parameter to the LocalStack Azure activation token (<c>LOCALSTACK_AUTH_TOKEN</c>).
    /// Does nothing when the emulator is disabled or in publish mode.
    /// </summary>
    /// <param name="builder">The LocalStack Azure resource builder.</param>
    /// <param name="authToken">A secret parameter resource supplying the LocalStack activation token.</param>
    /// <returns>The LocalStack Azure resource builder.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="authToken"/> is not secret.</exception>
    [AspireExport]
    public static IResourceBuilder<LocalStackAzureResource> WithAuthToken(
        this IResourceBuilder<LocalStackAzureResource> builder,
        IResourceBuilder<ParameterResource> authToken)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(authToken);

        if (!builder.Resource.IsEnabled || !builder.ApplicationBuilder.ExecutionContext.IsRunMode)
        {
            return builder;
        }

        if (!authToken.Resource.Secret)
        {
            throw new ArgumentException("The LocalStack activation parameter must be secret.", nameof(authToken));
        }

        builder.Resource.Activation.Parameter = authToken;
        return builder;
    }

    internal static string GetHealthCheckName(string resourceName) =>
        LocalStackAzureConfigurationKeys.HealthCheckNamePrefix + "_" + resourceName;

    private static void ConfigureHealthCheck(
        IResourceBuilder<LocalStackAzureResource> resourceBuilder,
        IDistributedApplicationBuilder builder)
    {
        var healthCheckName = GetHealthCheckName(resourceBuilder.Resource.Name);
        AzureHealthClientRegistration.EnsureRegistered(builder.Services, LocalStackAzureConfigurationKeys.HealthClientName);

        var endpoint = resourceBuilder.Resource.PrimaryEndpoint;
        var registration = new HealthCheckRegistration(
            healthCheckName,
            sp =>
            {
                if (!endpoint.IsAllocated)
                {
                    throw new InvalidOperationException(
                        $"LocalStack Azure endpoint '{LocalStackAzureResource.PrimaryEndpointName}' is not yet allocated.");
                }

                var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
                var baseUrl = endpoint.Url.TrimEnd('/');
                return new LocalStackAzureHealthCheck(httpClientFactory, new Uri($"{baseUrl}/_localstack/health"));
            },
            failureStatus: null,
            tags: ["localstack-azure"]);

        builder.Services.AddHealthChecks().Add(registration);
        resourceBuilder.WithHealthCheck(healthCheckName);
    }
}
