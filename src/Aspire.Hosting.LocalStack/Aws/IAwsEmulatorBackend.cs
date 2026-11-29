using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws;

internal interface IAwsEmulatorBackend : IResourceWithEndpoints, IResourceWithWaitSupport
{
    public bool IsEnabled { get; }

    public EndpointReference Edge { get; }

    public AwsEmulatorIdentity Identity { get; }

    public string BackendDisplayName { get; }

    /// <summary>Gets the enablement configuration key for diagnostics only.</summary>
    public string EnabledConfigurationKey { get; }

    public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent);
}
