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
        var requiredImage = parameter is null ? RequiredActivationImage(resource) : null;
        if (parameter is null && requiredImage is null)
        {
            return;
        }

        if (parameter is not null)
        {
            builder.CreateResourceBuilder(resource).WithReferenceRelationship(parameter);
        }

        // Aspire publishes ResourceEndpointsAllocatedEvent once per run, after every BeforeStart subscriber and before it
        // creates any container. A persistent explicit-start container is created and its environment evaluated without
        // a BeforeResourceStartedEvent, so the callback cannot wait for that event. Added here, it follows every
        // WithEnvironment the AppHost adds by then and sees a raw value.
        builder.Eventing.Subscribe<ResourceEndpointsAllocatedEvent>(resource, (allocated, _) =>
        {
            if (!resource.ActivationCallbackAdded)
            {
                AddActivationCallback(builder.CreateResourceBuilder(resource), parameter, requiredImage,
                    allocated.Services.GetRequiredService<ResourceLoggerService>());
                resource.ActivationCallbackAdded = true;
            }

            return Task.CompletedTask;
        });

        // Each start, including a restart, evaluates the environment again and may warn again.
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(resource, (_, _) =>
        {
            resource.ResetActivationOverrideWarning();
            return Task.CompletedTask;
        });
        resource.ActivationSelected = true;
    }

    private static void AddActivationCallback(IResourceBuilder<LocalStackResource> builder, ParameterResource? parameter,
        LocalStackRuntimeImage? requiredImage, ResourceLoggerService logs)
    {
        if (parameter is not null)
        {
            builder.WithEnvironment(context => Bind(builder.Resource, parameter, logs, context));
        }
        else if (requiredImage is not null)
        {
            builder.WithEnvironment(context => RequireRawToken(builder.Resource, requiredImage, context));
        }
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

    private static LocalStackRuntimeImage? RequiredActivationImage(LocalStackResource resource)
    {
        if (!resource.TryGetLastAnnotation<ContainerImageAnnotation>(out var annotation))
        {
            return null;
        }

        var image = LocalStackRuntimeResolver.FromAnnotation(annotation);
        return LocalStackRuntimeResolver.Classify(image, LocalStackRuntimeCatalog.Production) == LocalStackRuntimeKind.KnownCurrent
            ? image
            : null;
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
                $"Configure {LocalStackConfigurationKeys.AuthToken}, pass a secret parameter with WithAuthToken(...), or call WithLegacyRuntime(). " +
                $"A blank {LocalStackConfigurationKeys.AuthToken} set with WithEnvironment does not count.");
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
