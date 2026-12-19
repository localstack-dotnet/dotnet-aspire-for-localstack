using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Annotations;
using Aspire.Hosting.LocalStack.Aws;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Internal;

internal static class LocalStackEndpointConflictWarning
{
    internal static void Register(IResourceWithEnvironment resource, ResourceLoggerService loggerService)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(loggerService);

        if (resource.Annotations.Any(static annotation => annotation is LocalStackEndpointConflictWarningAnnotation))
        {
            return;
        }

        var logger = loggerService.GetLogger(resource);
        var callback = new EnvironmentCallbackAnnotation(context => WarnIfConflict(context, resource.Name, logger));
        resource.Annotations.Add(new LocalStackEndpointConflictWarningAnnotation(callback));
        resource.Annotations.Add(callback);
    }

    private static void WarnIfConflict(EnvironmentCallbackContext context, string resourceName, ILogger logger)
    {
        if (!IsLocalStackClientProxyEnabled(context.EnvironmentVariables) || !HasNativeEndpoint(context.EnvironmentVariables))
        {
            return;
        }

        logger.LogWarning(
            "Resource '{ResourceName}' has both LocalStack.Client proxy routing and native AWS SDK endpoint routing configured. " +
            "Choose either LocalStack.Client proxy routing or native AWS SDK endpoint routing for this workload; remove the other configuration path. " +
            "See the package limitation documentation for details.",
            resourceName);
    }

    private static bool IsLocalStackClientProxyEnabled(Dictionary<string, object> environmentVariables)
    {
        foreach (var (key, value) in environmentVariables)
        {
            if (string.Equals(key, LocalStackClientSettings.UseLocalStack, StringComparison.OrdinalIgnoreCase) &&
                bool.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var enabled))
            {
                return enabled;
            }
        }

        return false;
    }

    private static bool HasNativeEndpoint(Dictionary<string, object> environmentVariables)
        => environmentVariables.Keys.Any(static key =>
            string.Equals(key, AwsSdkSettings.EndpointUrl, StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith(AwsSdkSettings.EndpointUrlPrefix, StringComparison.OrdinalIgnoreCase));
}
