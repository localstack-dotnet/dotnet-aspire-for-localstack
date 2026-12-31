using System.Globalization;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Azure.Floci;

/// <summary>
/// Wraps a deferred Aspire <see cref="IValueProvider"/> (such as a Storage <c>ConnectionStringReference</c>
/// or <c>ReferenceExpression</c>) on a container workload so that host-view Floci Azure URIs
/// (<c>https://127.0.0.1:&lt;allocatedPort&gt;/...</c>) resolve to the container-network authority
/// (<c>https://&lt;flociResourceName&gt;.dev.internal:10000/...</c>) while preserving dependency tracking on the underlying resource.
/// </summary>
internal sealed class FlociContainerEndpointValueProvider(IValueProvider inner, FlociAzureResource floci)
    : IValueProvider, IValueWithReferences
{
    internal IValueProvider Inner => inner;

    public IEnumerable<object> References =>
        inner is IValueWithReferences withReferences ? withReferences.References : [];

    public ValueTask<string?> GetValueAsync(CancellationToken cancellationToken = default) =>
        GetValueAsync(new ValueProviderContext(), cancellationToken);

    public async ValueTask<string?> GetValueAsync(ValueProviderContext context, CancellationToken cancellationToken = default)
    {
        var resolved = await inner.GetValueAsync(context, cancellationToken).ConfigureAwait(false);
        return RewriteHostViewToContainerView(resolved, floci);
    }

    internal static string? RewriteHostViewToContainerView(string? value, FlociAzureResource floci)
    {
        if (string.IsNullOrEmpty(value) || !floci.PrimaryEndpoint.IsAllocated)
        {
            return value;
        }

        var hostPrefix = string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{floci.PrimaryEndpoint.Port}");
        var containerPrefix = string.Create(
            CultureInfo.InvariantCulture,
            $"https://{floci.ContainerHostName}:{FlociAzureContainerImageTags.DefaultContainerPort}");

        return value.Replace(hostPrefix, containerPrefix, StringComparison.OrdinalIgnoreCase);
    }
}
