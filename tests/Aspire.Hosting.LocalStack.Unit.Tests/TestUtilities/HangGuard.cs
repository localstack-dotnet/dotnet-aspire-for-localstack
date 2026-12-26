namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>
/// Ends a test that hangs. Only a hang reaches the limit, so it decides no verdict: a test that means a limit of the product gives the product a
/// controlled <see cref="TimeProvider"/>.
/// </summary>
internal static class HangGuard
{
    /// <summary>A token that also ends with <paramref name="cancellationToken"/>.</summary>
    internal static CancellationTokenSource After(TimeSpan limit, CancellationToken cancellationToken = default)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(limit);
        return source;
    }
}
