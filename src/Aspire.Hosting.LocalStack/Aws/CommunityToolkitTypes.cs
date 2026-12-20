using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Public CommunityToolkit resource types that the composition guard recognizes by name, so this package
/// does not reference the toolkit.
/// </summary>
internal static class CommunityToolkitTypes
{
    /// <summary>
    /// The toolkit's Floci AWS emulator. Its base type is shared with the toolkit's Azure and GCP emulators, so only
    /// this type and its subclasses count as an AWS emulator.
    /// </summary>
    internal const string FlociAwsContainerResource = "Aspire.Hosting.ApplicationModel.FlociAwsContainerResource";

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
