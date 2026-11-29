// ReSharper disable CheckNamespace

using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;
using Aspire.Hosting.AWS.CDK;
using Aspire.Hosting.AWS.CloudFormation;
using Aspire.Hosting.LocalStack;
using Aspire.Hosting.LocalStack.Annotations;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.CDK;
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
    /// Configures all AWS resources in the application to use the specified LocalStack instance.
    /// Automatically detects CloudFormation templates and CDK stacks and handles CDK bootstrap if needed.
    /// This method scans all resources in the application and automatically configures AWS resources and
    /// projects that reference AWS resources to use LocalStack for local development.
    /// </summary>
    /// <param name="builder">The distributed application builder.</param>
    /// <param name="localStack">The LocalStack resource to connect all AWS resources to. If null or disabled, no configuration is applied.</param>
    /// <returns>The distributed application builder for fluent chaining.</returns>
    /// <remarks>
    /// This method performs the following operations:
    /// <list type="bullet">
    /// <item><description>Detects all CloudFormation template and CDK stack resources</description></item>
    /// <item><description>Creates a CDK bootstrap resource automatically if CDK stacks are present</description></item>
    /// <item><description>Configures all AWS resources to use LocalStack endpoints</description></item>
    /// <item><description>Sets up proper dependency ordering for CDK bootstrap</description></item>
    /// <item><description>Automatically configures projects that reference AWS resources</description></item>
    /// <item><description>Adds annotation tracking to prevent duplicate configuration</description></item>
    /// </list>
    /// </remarks>
    public static IDistributedApplicationBuilder UseLocalStack(this IDistributedApplicationBuilder builder, IResourceBuilder<ILocalStackResource>? localStack)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (localStack is null || !localStack.Resource.GetIdentityProvider().IsEnabled)
        {
            return builder;
        }

        SubscribeToEndpointConflictWarning(builder);

        // Check if we have any CDK stacks (IStackResource) - if so, we need CDK bootstrap
        var hasStackResources = builder.Resources
            .OfType<IStackResource>()
            .Any();

        IResourceBuilder<ICloudFormationTemplateResource>? cdkBootstrap = null;

        if (hasStackResources)
        {
            // Create a CDK bootstrap resource once for all CDK stacks
            cdkBootstrap = builder.AddAWSCDKBootstrapCloudFormationTemplateForLocalStack(localStack)
                           ?? throw new InvalidOperationException("Failed to create CDK bootstrap CloudFormation template resource.");

            // Move the CDK bootstrap resource to be right after LocalStack for proper startup ordering
            var localStackIndex = builder.Resources.IndexOf(localStack.Resource);
            if (localStackIndex >= 0 && localStackIndex < builder.Resources.Count - 1)
            {
                var cdkBootstrapResource = cdkBootstrap.Resource;
                if (builder.Resources.Remove(cdkBootstrapResource))
                {
                    var insertIndex = Math.Min(localStackIndex + 1, builder.Resources.Count);
                    builder.Resources.Insert(insertIndex, cdkBootstrapResource);
                }
            }
        }

        foreach (var resource in builder.Resources)
        {
            if (resource is LocalStackResource || resource.Annotations.Any(annotation => annotation is LocalStackEnabledAnnotation))
            {
                continue;
            }

            if (resource is ICloudFormationTemplateResource awsResource)
            {
                var awsResourceBuilder = builder.CreateResourceBuilder(awsResource);
                awsResourceBuilder.WithReference(localStack);

                if (awsResource is IStackResource && cdkBootstrap != null)
                {
                    awsResourceBuilder.WaitFor(cdkBootstrap);
                }
            }
            else if (resource is ExecutableResource eventSourceResource &&
                     (AwsUpstreamTypes.Is(eventSourceResource, AwsUpstreamTypes.SqsEventSourceResource) ||
                      AwsUpstreamTypes.Is(eventSourceResource, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource)))
            {
                builder.CreateResourceBuilder(eventSourceResource).WithReference(localStack);
            }
            else if (resource.Annotations.Any(a =>
                         a is ResourceRelationshipAnnotation { Resource: ICloudFormationTemplateResource } rra
                         && AwsUpstreamTypes.HasAnnotation(rra.Resource, AwsUpstreamTypes.CloudFormationReferenceAnnotation))
                     && resource is IResourceWithEnvironment and IResourceWithWaitSupport)
            {
                switch (resource)
                {
                    case ProjectResource pr:
                        builder.CreateResourceBuilder(pr).WithReference(localStack);
                        break;
                    case ExecutableResource er:
                        builder.CreateResourceBuilder(er).WithReference(localStack);
                        break;
                }
            }
        }

        return builder;
    }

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
    /// <c>WithLegacyRuntime</c> and <c>WithAuthToken</c>. In run mode, startup rejects two enabled LocalStack resources
    /// or an enabled LocalStack resource alongside DynamoDB Local, and rejects the qualified current image when no
    /// activation token is configured.
    /// </remarks>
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

        var resourceBuilder = builder.AddResource(resource)
            .ConfigureRuntimeImage(LocalStackRuntimeCatalog.Production.Current)
            .WithHttpEndpoint(targetPort: Constants.DefaultContainerPort, name: LocalStackResource.PrimaryEndpointName)
            .WithLifetime(ContainerLifetime.Session)
            .WithLogLevel(LocalStackLogLevel.Error)
            .WithEnvironment(LocalStackConfigurationKeys.SqsEndpointStrategy, LocalStackConfigurationKeys.SqsEndpointStrategyDynamic)
            .WithExternalHttpEndpoints()
            .ExcludeFromManifest(); // LocalStack is for local development only

        resourceBuilder.ConfigureHealthCheck(builder);

        // Configure callback for dynamic resource configuration
        var callback = LocalStackConnectionStringAvailableCallback.CreateCallback(builder);
        resourceBuilder.OnConnectionStringAvailable(callback);

        return resourceBuilder;
    }

    /// <summary>Uses the AWS SDK configuration as a fallback source for the LocalStack region.</summary>
    /// <param name="builder">The LocalStack resource builder.</param>
    /// <param name="awsConfig">The configuration whose region to use when no explicit region is set.</param>
    /// <returns>The LocalStack resource builder.</returns>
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

        if (invalid.Count > 0)
        {
            throw new DistributedApplicationException(
                $"LocalStack hosting configuration is enabled but the following properties are missing or empty: {string.Join(", ", invalid)}.");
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

    /// <summary>
    /// Creates a CDK bootstrap CloudFormation template resource for LocalStack CDK environments.
    /// This template contains the necessary infrastructure for AWS CDK bootstrapping in LocalStack.
    /// </summary>
    /// <param name="builder">The distributed application builder.</param>
    /// <param name="localStackBuilder">The LocalStack resource to target.</param>
    /// <param name="templatePath">Optional custom path to the CDK bootstrap template. If null, uses the embedded template.</param>
    /// <returns>A CloudFormation template resource builder for the CDK bootstrap stack.</returns>
    public static IResourceBuilder<ICloudFormationTemplateResource>? AddAWSCDKBootstrapCloudFormationTemplateForLocalStack(
        this IDistributedApplicationBuilder builder,
        IResourceBuilder<ILocalStackResource>? localStackBuilder,
        string? templatePath = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (localStackBuilder is null || !localStackBuilder.Resource.GetIdentityProvider().IsEnabled)
        {
            return null;
        }

        var cdkBootstrapTemplate = templatePath ?? CdkBootstrapManager.GetBootstrapTemplatePath();
        var addAwsCloudFormationTemplate = builder
            .AddAWSCloudFormationTemplate("CDKBootstrap", cdkBootstrapTemplate)
            .WithReference(localStackBuilder);

        addAwsCloudFormationTemplate.ExcludeFromManifest();

        return addAwsCloudFormationTemplate;
    }

    private static void SubscribeToEndpointConflictWarning(IDistributedApplicationBuilder builder)
    {
        builder.OnBeforeStart((beforeStartEvent, _) =>
        {
            var loggerService = beforeStartEvent.Services.GetRequiredService<ResourceLoggerService>();

            foreach (var resource in beforeStartEvent.Model.Resources
                         .OfType<IResourceWithEnvironment>()
                         .Where(static resource => resource.Annotations.Any(static annotation => annotation is LocalStackEnabledAnnotation)))
            {
                LocalStackEndpointConflictWarning.Register(resource, loggerService);
            }

            return Task.CompletedTask;
        });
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
                var healthCheckUrl = new Uri($"{baseUrl}/_localstack/health");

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
