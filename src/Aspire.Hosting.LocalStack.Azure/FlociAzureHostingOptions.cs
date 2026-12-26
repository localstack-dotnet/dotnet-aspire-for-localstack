namespace Aspire.Hosting.LocalStack.Azure;

/// <summary>
/// Options for configuring a Floci Azure emulator resource.
/// </summary>
public sealed class FlociAzureHostingOptions
{
    /// <summary>
    /// Gets or sets whether the Floci Azure emulator is enabled.
    /// Defaults to <see langword="true"/>. When disabled, no container resource is added to the application model.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the dashboard shows rows for what is inside the emulator, and asks the emulator for it every few
    /// seconds. Defaults to <see langword="true"/>. The command "List resources" is there in both cases.
    /// </summary>
    public bool ShowResources { get; set; } = true;
}
