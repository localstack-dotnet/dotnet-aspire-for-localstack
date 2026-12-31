namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// The lines of C# under <c>tests/</c> that carry no test of the product stay below a ceiling that only falls: every
/// file in a shared infrastructure folder, and every other file that declares no test, wherever it is.
/// </summary>
internal static class TestInfrastructureCheck
{
    /// <summary>How far the lines may fall before the ceiling has to follow, so that a small deletion needs no second edit.</summary>
    internal const int Slack = 100;

    internal static IEnumerable<Finding> Find(IReadOnlyList<RepositoryFile> files, TestInventory inventory, CommittedList ceiling)
    {
        var testFiles = inventory.Tests.Select(static test => test.File).ToHashSet(StringComparer.Ordinal);
        var lines = files
            .Where(file => file.IsCSharp && file.Path.StartsWith("tests/", StringComparison.Ordinal)
                && (!testFiles.Contains(file.Path)
                    || file.Path.Split('/').Any(static folder => folder is "TestInfrastructure" or "TestUtilities" or "Fixtures" or "Support")))
            .Sum(static file => file.LineCount);
        var entry = ceiling.Entries.Single();
        var limit = ceiling.Number(entry, 0);

        if (lines > limit)
        {
            yield return new Finding(ceiling.Path, entry.Line,
                $"Test infrastructure: {lines} lines, the ceiling is {limit}. Delete fixture or helper code that no test needs, or raise the ceiling and give the reason in the pull request.");
        }
        else if (lines < limit - Slack)
        {
            yield return new Finding(ceiling.Path, entry.Line, $"Test infrastructure: shrank to {lines} lines. Replace {limit} with {lines} so that it cannot grow back.");
        }
    }
}
