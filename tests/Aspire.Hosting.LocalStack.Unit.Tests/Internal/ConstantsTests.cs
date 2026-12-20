namespace Aspire.Hosting.LocalStack.Unit.Tests.Internal;

public class ConstantsTests
{
    [Test]
    public async Task DefaultContainerPort_Should_Be_4566()
    {
#pragma warning disable TUnitAssertions0005 // These tests intentionally verify constant values
        await Assert.That(Constants.DefaultContainerPort).IsEqualTo(4566);
#pragma warning restore TUnitAssertions0005
    }
}
