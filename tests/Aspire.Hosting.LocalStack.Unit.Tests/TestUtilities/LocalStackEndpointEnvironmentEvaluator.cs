namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

internal static class LocalStackEndpointEnvironmentEvaluator
{
    internal static async Task<IReadOnlyDictionary<string, string>> EvaluateAsync(
        IResource resource, DistributedApplicationExecutionContext executionContext, IResource consumer,
        NetworkIdentifier networkIdentifier, CancellationToken cancellationToken = default)
    {
        var context = new EnvironmentCallbackContext(executionContext, resource, cancellationToken: cancellationToken);
        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var resolution = new ValueProviderContext { ExecutionContext = executionContext, Caller = consumer, Network = networkIdentifier };
        foreach (var (key, value) in context.EnvironmentVariables)
        {
            values[key] = value is IValueProvider provider
                ? await provider.GetValueAsync(resolution, cancellationToken) ?? string.Empty
                : (string)value;
        }

        return values;
    }
}
