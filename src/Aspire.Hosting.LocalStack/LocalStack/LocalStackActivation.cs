using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal static partial class LocalStackActivation
{
    internal static void ValidateBeforeStart(
        LocalStackResource resource, IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        if (!builder.ExecutionContext.IsRunMode || resource.ActivationSelected)
        {
            return;
        }

        // The configured parameter must be in the model before start, so the source is chosen here.
        var parameter = resource.ActivationParameter?.Resource ?? CreateConfiguredParameter(resource, builder, startEvent);
        if (parameter is not null)
        {
            builder.CreateResourceBuilder(resource).WithReferenceRelationship(parameter);
        }

        // The callback must follow every WithEnvironment the AppHost adds in time, so it is added as late as each path
        // allows: from the first start event, which follows ConnectionStringAvailableEvent. An explicit-start container
        // can be created, and its environment evaluated, before any start event; it binds when its endpoints are
        // allocated, which Aspire does once per run after every BeforeStart subscriber and before creating containers.
        builder.Eventing.Subscribe<ResourceEndpointsAllocatedEvent>(resource, (allocated, _) =>
        {
            if (BindsAtEndpointAllocation(resource))
            {
                AddActivationCallbackOnce(builder, resource, parameter, allocated.Services);
            }

            return Task.CompletedTask;
        });
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(resource, (started, _) =>
        {
            // Each start, including a restart, evaluates the environment again and may warn again.
            resource.ResetActivationOverrideWarning();
            AddActivationCallbackOnce(builder, resource, parameter, started.Services);
            return Task.CompletedTask;
        });
        resource.ActivationSelected = true;
    }

    /// <summary>
    /// Aspire creates a persistent explicit-start container at application start, before any start event. Aspire has no
    /// public API for a resource's effective lifetime, so every explicit-start resource binds at endpoint allocation.
    /// </summary>
    private static bool BindsAtEndpointAllocation(LocalStackResource resource) =>
        resource.HasAnnotationOfType<ExplicitStartupAnnotation>();

    private static void AddActivationCallbackOnce(IDistributedApplicationBuilder builder, LocalStackResource resource,
        ParameterResource? parameter, IServiceProvider services)
    {
        if (resource.ActivationCallbackAdded)
        {
            return;
        }

        if (parameter is not null)
        {
            var logs = services.GetRequiredService<ResourceLoggerService>();
            builder.CreateResourceBuilder(resource).WithEnvironment(context => Bind(resource, parameter, logs, context));
        }
        else
        {
            // Capture runs synchronously before the orchestrator can allocate endpoints or start resources.
            // A no-op callback added now could discard settings Aspire already gathered during BeforeStart.
            var current = LocalStackRuntimeCatalog.Production.Current;
            if (!RequiresActivationToken(resource.PreparedImageReference, current))
            {
                return;
            }

            builder.CreateResourceBuilder(resource).WithEnvironment(context => RequireRawToken(resource, current, context));
        }

        resource.ActivationCallbackAdded = true;
    }

    internal static bool RequiresActivationToken(string? preparedImageReference, LocalStackRuntimeImage current)
    {
        // Docker Hub is the default registry for an unqualified reference.
        var unqualifiedReference = $"{current.Image}:{current.Tag}";
        var qualifiedReference = $"{current.Registry}/{unqualifiedReference}";
        return preparedImageReference == qualifiedReference || preparedImageReference == unqualifiedReference
            || (current.Registry == "docker.io" && preparedImageReference == $"index.docker.io/{unqualifiedReference}");
    }

    private static ParameterResource? CreateConfiguredParameter(
        LocalStackResource resource, IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration[LocalStackConfigurationKeys.AuthToken]))
        {
            return null;
        }

        var name = ParameterName(resource.Name);
        if (startEvent.Model.Resources.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DistributedApplicationException(
                $"LocalStack resource '{resource.Name}' cannot create activation parameter '{name}' because that resource already exists. " +
                "Use WithAuthToken(parameter) to supply a secret parameter explicitly.");
        }

        return builder.AddParameterFromConfiguration(name, LocalStackConfigurationKeys.AuthToken, secret: true).Resource;
    }

    private static void Bind(
        LocalStackResource resource, ParameterResource parameter, ResourceLoggerService logs, EnvironmentCallbackContext context)
    {
        // The first evaluation of a start is Aspire's dependency discovery, whose context has no logger, and its
        // result is cached. The resource's own log is the one place the warning reliably reaches.
        var variables = context.EnvironmentVariables;
        if (variables.ContainsKey(LocalStackConfigurationKeys.AuthToken) && resource.TryClaimActivationOverrideWarning())
        {
            LogRawTokenReplaced(logs.GetLogger(resource), resource.Name, LocalStackConfigurationKeys.AuthToken);
        }

        variables[LocalStackConfigurationKeys.AuthToken] = parameter;
    }

    private static void RequireRawToken(LocalStackResource resource, LocalStackRuntimeImage image, EnvironmentCallbackContext context)
    {
        if (!context.EnvironmentVariables.TryGetValue(LocalStackConfigurationKeys.AuthToken, out var raw) || !IsPresent(raw))
        {
            throw new DistributedApplicationException(
                $"LocalStack resource '{resource.Name}' needs an activation token for image {image.Image}:{image.Tag}. " +
                $"Configure {LocalStackConfigurationKeys.AuthToken}, pass a secret parameter with WithAuthToken(...), " +
                "call WithLegacyRuntime(), or switch to the token-free Floci backend with AddFlociForAws(). " +
                $"A blank {LocalStackConfigurationKeys.AuthToken} set with WithEnvironment does not count. " +
                "Prefer WithAuthToken(...) or configuration; a WithEnvironment value set after the package adds this check does not count.");
        }
    }

    /// <summary>
    /// A literal counts when it is not blank. A parameter or expression counts without being resolved, because its
    /// value is only known once Aspire resolves it.
    /// </summary>
    private static bool IsPresent(object? raw) => raw switch
    {
        null => false,
        string text => !string.IsNullOrWhiteSpace(text),
        _ => true,
    };

    internal static string ParameterName(string resourceName)
    {
        // Aspire rejects consecutive hyphens, so a truncated prefix that ends in one drops it before the suffix.
        var prefixLength = Math.Min(resourceName.Length, MaxResourceNameLength - ParameterNameSuffix.Length);
        var prefix = resourceName[..prefixLength].TrimEnd('-');
        var name = prefix + ParameterNameSuffix;

        // Aspire compares resource names ignoring case. A name that already ends in the suffix would map to itself,
        // so the prefix gives up one more character.
        return string.Equals(name, resourceName, StringComparison.OrdinalIgnoreCase)
            ? prefix[..^1].TrimEnd('-') + ParameterNameSuffix
            : name;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "LocalStack resource '{ResourceName}' replaces the {Variable} value set with WithEnvironment by the activation token from WithAuthToken or AppHost configuration. Remove the WithEnvironment call.")]
    private static partial void LogRawTokenReplaced(ILogger logger, string resourceName, string variable);

    private const string ParameterNameSuffix = "-auth-token";

    /// <summary>The longest resource name Aspire accepts.</summary>
    private const int MaxResourceNameLength = 64;
}
