namespace LocalStack.Tools.RepositoryChecks;

/// <summary>A test that never runs looks like protection and is none.</summary>
internal static class SwitchedOffTestsCheck
{
    internal static IEnumerable<Finding> Find(TestInventory inventory) =>
        inventory.SwitchedOff.Select(static method => new Finding(method.File, method.Line,
            $"Switched-off tests: {method.Name} switches off a test or one of its rows. Remove the skip or [Explicit] and fix the test. When a test can run only under a condition, such as one operating system, put Skip.Test with the reason inside an if. Only the maintainer decides about a published test."));
}
