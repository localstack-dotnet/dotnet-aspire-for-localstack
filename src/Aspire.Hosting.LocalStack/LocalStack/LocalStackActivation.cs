using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal static partial class LocalStackActivation
{
    internal static void ValidateBeforeStart(
        LocalStackResource resource, IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        if (!builder.ExecutionContext.IsRunMode || resource.ActivationCallbackAdded)
        {
            return;
        }

        var resourceBuilder = builder.CreateResourceBuilder(resource);
        if ((resource.ActivationParameter?.Resource ?? CreateConfiguredParameter(resource, builder, startEvent)) is { } parameter)
        {
            // Aspire restarts a resource by evaluating its environment again, so the override warning resets per start.
            builder.Eventing.Subscribe<BeforeResourceStartedEvent>(resource, (_, _) =>
            {
                resource.ResetActivationOverrideWarning();
                return Task.CompletedTask;
            });
            resourceBuilder.WithReferenceRelationship(parameter);

            // Added at BeforeStart, after the AppHost's own environment callbacks, so a raw value they set is visible here.
            resourceBuilder.WithEnvironment(context => Bind(resource, parameter, context));
        }
        else if (RequiredActivationImage(resource) is { } image)
        {
            resourceBuilder.WithEnvironment(context => RequireRawToken(resource, image, context));
        }
        else
        {
            return;
        }

        resource.ActivationCallbackAdded = true;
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

    private static void Bind(LocalStackResource resource, ParameterResource parameter, EnvironmentCallbackContext context)
    {
        var variables = context.EnvironmentVariables;
        if (variables.ContainsKey(LocalStackConfigurationKeys.AuthToken) && resource.TryClaimActivationOverrideWarning())
        {
            LogRawTokenReplaced(context.Logger, resource.Name, LocalStackConfigurationKeys.AuthToken);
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
