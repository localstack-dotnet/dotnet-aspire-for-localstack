using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Internal;

internal static class LocalStackIdentityProviderExtensions
{
    public static ILocalStackIdentityProvider GetIdentityProvider(this ILocalStackResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        if (resource is ILocalStackIdentityProvider provider)
        {
            return provider;
        }

        throw new InvalidOperationException("LocalStack wiring requires a resource created by AddLocalStack.");
    }
}
