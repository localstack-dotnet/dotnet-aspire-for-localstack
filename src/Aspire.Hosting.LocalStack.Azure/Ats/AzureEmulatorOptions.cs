namespace Aspire.Hosting.LocalStack.Azure.Ats;

/// <summary>Options of an Azure emulator in AppHosts in TypeScript and Go. Omitted values keep the bound AppHost configuration.</summary>
[AspireDto]
internal sealed class AzureEmulatorOptions
{
    /// <summary>Gets whether the emulator is enabled.</summary>
    public bool? Enabled { get; init; }

    /// <summary>Gets whether the dashboard shows rows for what is inside the emulator.</summary>
    public bool? ShowResources { get; init; }
}
