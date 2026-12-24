using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>What the bridge of each cloud asks every emulator.</summary>
internal interface ICloudEmulator : IEmulatorWithInventory
{
    public bool IsEnabled { get; }

    /// <summary>Gets whether the dashboard has a row for each service that holds something.</summary>
    public bool ShowResources { get; }

    public string BackendDisplayName { get; }

    /// <summary>Gets the enablement configuration key for diagnostics only.</summary>
    public string EnabledConfigurationKey { get; }

    public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent);
}
