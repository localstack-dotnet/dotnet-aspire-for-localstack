using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Public CommunityToolkit resource types that the Azure composition guard recognizes by exact full name
/// so this package does not reference the toolkit.
/// </summary>
internal static class CommunityToolkitAzureTypes
{
    /// <summary>
    /// The toolkit's Floci Azure emulator. Its base type is shared with the toolkit's AWS and GCP emulators,
    /// so only this type and its subclasses count as an Azure emulator.
    /// </summary>
    internal const string FlociAzureContainerResource = "Aspire.Hosting.ApplicationModel.FlociAzureContainerResource";

    internal static bool IsOrDerivesFrom(IResource resource, string fullName)
    {
        for (var type = resource.GetType(); type is not null; type = type.BaseType)
        {
            if (string.Equals(type.FullName, fullName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
