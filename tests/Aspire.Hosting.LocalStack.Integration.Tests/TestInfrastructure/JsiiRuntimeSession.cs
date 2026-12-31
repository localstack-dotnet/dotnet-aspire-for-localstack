using Amazon.JSII.Runtime.Services;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Gives the CDK runtime of a test host its own package cache, and ends that runtime with the test session. The runtime
/// itself never does, and leaves about 60 MB in the temp folder: https://github.com/aws/jsii/issues/5386.
/// </summary>
internal sealed class JsiiRuntimeSession : IServiceProvider
{
    internal const string PackageCacheRootKey = "JSII_RUNTIME_PACKAGE_CACHE_ROOT";

    private static readonly JsiiRuntimeSession Current = new();

    private readonly Lazy<ServiceProvider> _runtime = new(static () => ServiceContainer.BuildServiceProvider());

    /// <summary>
    /// The folder in the build output that every process of a test run shares, for each target framework. The runtime refuses its
    /// default folder when a parent of the home folder belongs to neither the user nor root, as in a container without root.
    /// </summary>
    internal static string PackageCachePath { get; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "jsii-package-cache"));

    [Before(TestSession)]
    public static void Begin()
    {
        Environment.SetEnvironmentVariable(PackageCacheRootKey, PackageCachePath);
        ServiceContainer.ServiceProviderOverride = Current;
    }

    [After(TestSession)]
    public static async Task EndAsync()
    {
        if (Current._runtime.IsValueCreated)
        {
            await Current._runtime.Value.DisposeAsync();
        }
    }

    public object? GetService(Type serviceType) => _runtime.Value.GetService(serviceType);
}
