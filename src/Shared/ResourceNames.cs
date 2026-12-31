namespace Aspire.Hosting.LocalStack.Shared;

internal static class ResourceNames
{
    private const int MaxLength = 64;

    /// <summary>Shortens the name before the suffix when needed: Aspire limits the length of a name, and refuses two hyphens in a row.</summary>
    internal static string WithSuffix(string name, string suffix) => name[..Math.Min(name.Length, MaxLength - suffix.Length)].TrimEnd('-') + suffix;
}
