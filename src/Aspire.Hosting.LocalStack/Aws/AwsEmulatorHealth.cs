using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Internal;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class AwsEmulatorHealth
{
    /// <param name="emulator">The emulator.</param>
    /// <param name="name">The name of the check.</param>
    /// <param name="tags">The tags of the check.</param>
    /// <param name="create">Makes the check for the address of the emulator on this machine, which has no slash at its end.</param>
    internal static HealthCheckRegistration AddCheck<T>(IResourceBuilder<T> emulator, string name, string[] tags, Func<IHttpClientFactory, string, IHealthCheck> create)
        where T : ContainerResource, IAwsEmulatorBackend
    {
        var services = emulator.ApplicationBuilder.Services;
        EmulatorHttpClient.Add(services, Constants.LocalStackHealthClientName);
        var registration = new HealthCheckRegistration(
            name, provider => create(provider.GetRequiredService<IHttpClientFactory>(), emulator.Resource.Edge.Url.TrimEnd('/')), failureStatus: null, tags);
        services.AddHealthChecks().Add(registration);
        emulator.WithHealthCheck(name);
        return registration;
    }
}
