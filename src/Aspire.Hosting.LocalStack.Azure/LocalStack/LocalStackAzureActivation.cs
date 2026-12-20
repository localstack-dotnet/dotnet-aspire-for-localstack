using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Azure.LocalStack;

internal static partial class LocalStackAzureActivation
{
    internal static void ValidateBeforeStart(
        LocalStackAzureResource resource,
        IDistributedApplicationBuilder builder,
        BeforeStartEvent startEvent)
    {
        if (!builder.ExecutionContext.IsRunMode || resource.ActivationSelected)
        {
            return;
        }

        var parameter = resource.ActivationParameter?.Resource ?? CreateConfiguredParameter(resource, builder, startEvent);
        if (parameter is not null)
        {
            builder.CreateResourceBuilder(resource).WithReferenceRelationship(parameter);
        }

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
            resource.ResetActivationOverrideWarning();
            AddActivationCallbackOnce(builder, resource, parameter, started.Services);
            return Task.CompletedTask;
        });
        resource.ActivationSelected = true;
    }

    private static bool BindsAtEndpointAllocation(LocalStackAzureResource resource) =>
        resource.HasAnnotationOfType<ExplicitStartupAnnotation>();

    private static void AddActivationCallbackOnce(
        IDistributedApplicationBuilder builder,
        LocalStackAzureResource resource,
        ParameterResource? parameter,
        IServiceProvider services)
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
            if (!RequiresActivationToken(resource.PreparedImageReference))
            {
                return;
            }

            builder.CreateResourceBuilder(resource).WithEnvironment(context => RequireRawToken(resource, context));
        }

        resource.ActivationCallbackAdded = true;
    }

    internal static bool RequiresActivationToken(string? preparedImageReference)
    {
        var unqualified = $"{LocalStackAzureContainerImageTags.Image}:{LocalStackAzureContainerImageTags.Tag}";
        var qualified = $"{LocalStackAzureContainerImageTags.Registry}/{unqualified}";
        return preparedImageReference == qualified
            || preparedImageReference == unqualified
            || preparedImageReference == $"index.docker.io/{unqualified}";
    }

    private static ParameterResource? CreateConfiguredParameter(
        LocalStackAzureResource resource,
        IDistributedApplicationBuilder builder,
        BeforeStartEvent startEvent)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration[LocalStackAzureConfigurationKeys.AuthToken]))
        {
            return null;
        }

        var name = ParameterName(resource.Name);
        if (startEvent.Model.Resources.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure resource '{resource.Name}' cannot create activation parameter '{name}' because that resource already exists. " +
                "Use WithAuthToken(parameter) to supply a secret parameter explicitly.");
        }

        return builder.AddParameterFromConfiguration(name, LocalStackAzureConfigurationKeys.AuthToken, secret: true).Resource;
    }

    private static void Bind(
        LocalStackAzureResource resource,
        ParameterResource parameter,
        ResourceLoggerService logs,
        EnvironmentCallbackContext context)
    {
        var variables = context.EnvironmentVariables;
        if (variables.ContainsKey(LocalStackAzureConfigurationKeys.AuthToken) && resource.TryClaimActivationOverrideWarning())
        {
            LogRawTokenReplaced(logs.GetLogger(resource), resource.Name, LocalStackAzureConfigurationKeys.AuthToken);
        }

        variables[LocalStackAzureConfigurationKeys.AuthToken] = parameter;
    }

    private static void RequireRawToken(LocalStackAzureResource resource, EnvironmentCallbackContext context)
    {
        if (!context.EnvironmentVariables.TryGetValue(LocalStackAzureConfigurationKeys.AuthToken, out var raw) || !IsPresent(raw))
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure resource '{resource.Name}' needs an activation token for image " +
                $"{LocalStackAzureContainerImageTags.Image}:{LocalStackAzureContainerImageTags.Tag}. " +
                $"Configure {LocalStackAzureConfigurationKeys.AuthToken} or pass a secret parameter with WithAuthToken(...). " +
                $"A blank {LocalStackAzureConfigurationKeys.AuthToken} set with WithEnvironment does not count.");
        }
    }

    private static bool IsPresent(object? raw) => raw switch
    {
        null => false,
        string text => !string.IsNullOrWhiteSpace(text),
        _ => true,
    };

    internal static string ParameterName(string resourceName)
    {
        var prefixLength = Math.Min(resourceName.Length, MaxResourceNameLength - ParameterNameSuffix.Length);
        var prefix = resourceName[..prefixLength].TrimEnd('-');
        var name = prefix + ParameterNameSuffix;

        return string.Equals(name, resourceName, StringComparison.OrdinalIgnoreCase)
            ? prefix[..^1].TrimEnd('-') + ParameterNameSuffix
            : name;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "LocalStack Azure resource '{ResourceName}' replaces the {Variable} value set with WithEnvironment by the activation token from WithAuthToken or AppHost configuration. Remove the WithEnvironment call.")]
    private static partial void LogRawTokenReplaced(ILogger logger, string resourceName, string variable);

    private const string ParameterNameSuffix = "-auth-token";
    private const int MaxResourceNameLength = 64;
}
