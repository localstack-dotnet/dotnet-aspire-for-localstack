using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Internal;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal static class LocalStackActivation
{
    internal static void ValidateBeforeStart(
        LocalStackResource resource, IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        if (!builder.ExecutionContext.IsRunMode || resource.ActivationBound)
        {
            return;
        }

        if (resource.ActivationParameter is { } callerParameter)
        {
            Bind(resource, builder, callerParameter);
            return;
        }

        if (!string.IsNullOrWhiteSpace(builder.Configuration[LocalStackConfigurationKeys.AuthToken]))
        {
            var name = ParameterName(resource.Name);
            if (startEvent.Model.Resources.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new DistributedApplicationException(
                    $"LocalStack resource '{resource.Name}' cannot create activation parameter '{name}' because that resource already exists. " +
                    "Use WithAuthToken(parameter) to supply a secret parameter explicitly.");
            }

            var parameter = builder.AddParameterFromConfiguration(name, LocalStackConfigurationKeys.AuthToken, secret: true);
            Bind(resource, builder, parameter);
            return;
        }

        if (resource.TryGetLastAnnotation<ContainerImageAnnotation>(out var annotation))
        {
            var image = LocalStackRuntimeResolver.FromAnnotation(annotation);
            if (LocalStackRuntimeResolver.Classify(image, LocalStackRuntimeCatalog.Production) == LocalStackRuntimeKind.KnownCurrent)
            {
                throw new DistributedApplicationException(
                    $"LocalStack resource '{resource.Name}' needs an activation token for image {image.Image}:{image.Tag}. " +
                    $"Configure {LocalStackConfigurationKeys.AuthToken}, pass a secret parameter with WithAuthToken(...), or call WithLegacyRuntime().");
            }
        }
    }

    private static void Bind(
        LocalStackResource resource, IDistributedApplicationBuilder builder, IResourceBuilder<ParameterResource> parameter)
    {
        builder.CreateResourceBuilder(resource).WithEnvironment(LocalStackConfigurationKeys.AuthToken, parameter);
        resource.ActivationBound = true;
    }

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

    private const string ParameterNameSuffix = "-auth-token";

    /// <summary>The longest resource name Aspire accepts.</summary>
    private const int MaxResourceNameLength = 64;
}
