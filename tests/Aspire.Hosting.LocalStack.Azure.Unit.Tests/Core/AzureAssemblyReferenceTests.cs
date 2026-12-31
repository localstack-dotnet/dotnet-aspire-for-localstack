namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Core;

public sealed class AzureAssemblyReferenceTests
{
    [Test]
    public async Task Azure_Package_Does_Not_Reference_Aws_Client_Or_Typed_Azure_Service_Packages()
    {
        var references = typeof(LocalStackAzureResource).Assembly
            .GetReferencedAssemblies()
            .Select(static reference => reference.Name)
            .OfType<string>()
            .ToArray();

        await Assert.That(references).IsNotEmpty();
        await Assert.That(references).Contains("Aspire.Hosting");
        await Assert.That(references).Contains("Aspire.Hosting.Azure");
        await Assert.That(references.Where(static name =>
            name.StartsWith("Aspire.Hosting.AWS", StringComparison.Ordinal)
            || string.Equals(name, "Aspire.Hosting.LocalStack", StringComparison.Ordinal)
            || name.StartsWith("LocalStack.Client", StringComparison.Ordinal)
            || name.StartsWith("Aspire.Hosting.Azure.Storage", StringComparison.Ordinal)
            || name.StartsWith("CommunityToolkit.Aspire.Hosting.Floci", StringComparison.Ordinal)))
            .IsEmpty();
    }
}
