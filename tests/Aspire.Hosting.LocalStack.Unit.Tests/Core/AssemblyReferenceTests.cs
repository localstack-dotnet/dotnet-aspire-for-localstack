namespace Aspire.Hosting.LocalStack.Unit.Tests.Core;

public sealed class AssemblyReferenceTests
{
    [Test]
    public async Task Package_Does_Not_Reference_LocalStack_Client()
    {
        var references = typeof(LocalStackResource).Assembly.GetReferencedAssemblies().Select(reference => reference.Name).ToArray();

        await Assert.That(references).IsNotEmpty();
        await Assert.That(references.Any(name => name is not null && name.StartsWith("LocalStack.Client", StringComparison.Ordinal))).IsFalse();
    }
}
