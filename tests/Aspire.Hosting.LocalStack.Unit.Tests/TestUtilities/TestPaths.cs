using AssemblyMetadata = System.Reflection.AssemblyMetadataAttribute;

namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>The paths of the programs and folders that a test starts, which its project file writes as metadata of the assembly.</summary>
internal static class TestPaths
{
    internal static string Get(string key) =>
        typeof(TestPaths).Assembly.GetCustomAttributes(typeof(AssemblyMetadata), inherit: false)
            .Cast<AssemblyMetadata>().SingleOrDefault(metadata => metadata.Key == key)?.Value
        ?? throw new InvalidOperationException($"The project of this test sets no AssemblyMetadata '{key}'.");
}
