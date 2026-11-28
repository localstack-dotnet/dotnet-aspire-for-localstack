using Microsoft.Extensions.Configuration;
using Aspire.Hosting.LocalStack.LocalStack;

namespace Aspire.Hosting.LocalStack.Internal;

internal static class LocalStackAuthTokenResolver
{
    internal static LocalStackAuthTokenSource? Resolve(LocalStackContainerOptions options, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configuration);

        if (options.AuthTokenSource is { } explicitSource)
        {
            return explicitSource;
        }

        if (options.AdditionalEnvironmentVariables.TryGetValue(LocalStackConfigurationKeys.AuthToken, out var token))
        {
            return LocalStackAuthTokenSource.FromLiteral(token);
        }

        return ResolveConfiguredToken(configuration);
    }

    internal static LocalStackAuthTokenSource? ResolveConfiguredToken(IConfiguration configuration) =>
        configuration[LocalStackConfigurationKeys.AuthToken] is { } token ? LocalStackAuthTokenSource.FromLiteral(token) : null;
}
