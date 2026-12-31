namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Public resource types of other integrations that this package recognizes by name, so it does not reference
/// those integrations.
/// </summary>
internal static class TypesKnownByName
{
    /// <summary>
    /// The toolkit's Floci AWS emulator. Its base type is shared with the toolkit's Azure and GCP emulators, so only
    /// this type and its subclasses count as an AWS emulator.
    /// </summary>
    internal const string FlociAwsContainerResource = "Aspire.Hosting.ApplicationModel.FlociAwsContainerResource";
}
