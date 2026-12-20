using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Internal contract implemented by each Azure cloud emulator backend.
/// </summary>
internal interface IAzureEmulatorBackend : IResource
{
    public bool IsEnabled { get; }

    public EndpointReference ArmEndpoint { get; }

    public string BackendDisplayName { get; }

    public string EnabledConfigurationKey { get; }

    public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent);
}
