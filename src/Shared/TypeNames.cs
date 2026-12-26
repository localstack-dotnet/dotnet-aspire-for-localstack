using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>Recognizes a public type of an integration that the package does not reference.</summary>
internal static class TypeNames
{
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
