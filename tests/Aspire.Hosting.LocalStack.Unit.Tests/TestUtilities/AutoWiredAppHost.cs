using Aspire.Hosting.LocalStack.Unit.Tests.Aws;

namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>Starts an AppHost as far as the auto-wired connection settings, without DCP.</summary>
internal static class AutoWiredAppHost
{
    /// <summary>Builds the AppHost, wires its workloads and allocates the emulator endpoints.</summary>
    internal static async Task<DistributedApplication> StartAsync(IDistributedApplicationBuilder builder, IResourceBuilder<LocalStackResource> localStack)
    {
        var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        return app;
    }
}
