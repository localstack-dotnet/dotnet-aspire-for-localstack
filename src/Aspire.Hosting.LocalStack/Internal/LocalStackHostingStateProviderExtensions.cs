using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Internal;

internal static class LocalStackHostingStateProviderExtensions
{
    public static LocalStackHostingState GetHostingState(this ILocalStackResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        if (resource is ILocalStackHostingStateProvider provider)
        {
            return provider.HostingState;
        }

        throw new InvalidOperationException("LocalStack wiring requires a resource created by AddLocalStack.");
    }
}
