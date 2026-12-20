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
}
