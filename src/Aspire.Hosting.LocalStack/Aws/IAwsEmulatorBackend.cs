using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws;

internal interface IAwsEmulatorBackend : IResourceWithEndpoints, IResourceWithWaitSupport
{
    public bool IsEnabled { get; }

    public EndpointReference Edge { get; }

    public AwsEmulatorIdentity Identity { get; }

    /// <summary>Gets the connection style every auto-wired workload gets unless it selects its own; null selects by workload type.</summary>
    public AwsConnectionStyle? ConnectionStyle { get; }

    public string BackendDisplayName { get; }

    /// <summary>Gets the enablement configuration key for diagnostics only.</summary>
    public string EnabledConfigurationKey { get; }

    public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent);
}
