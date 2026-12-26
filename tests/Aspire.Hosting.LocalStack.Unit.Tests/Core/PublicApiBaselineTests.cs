namespace Aspire.Hosting.LocalStack.Unit.Tests.Core;

public sealed class PublicApiBaselineTests
{
    [Test]
    public async Task Public_Api_Matches_The_Reviewed_Baseline() =>
        await PublicApiBaseline.AssertUnchangedAsync(typeof(LocalStackResource));
}
