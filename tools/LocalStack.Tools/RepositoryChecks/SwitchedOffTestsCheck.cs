namespace LocalStack.Tools.RepositoryChecks;

/// <summary>A test that never runs looks like protection and is none.</summary>
internal static class SwitchedOffTestsCheck
{
    internal static IEnumerable<Finding> Find(TestInventory inventory) =>
        inventory.SwitchedOff.Select(static test => new Finding(test.File, test.Line,
            $"Switched-off tests: {test.Name} never runs. Remove [Skip] or [Explicit] and fix the test. When it can run only under a condition, such as one operating system, put Skip.Test with the reason inside an if. Only the maintainer decides about a published test."));
}
