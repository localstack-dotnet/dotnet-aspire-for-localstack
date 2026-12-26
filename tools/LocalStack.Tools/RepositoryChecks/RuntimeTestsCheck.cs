using System.Text.Json.Nodes;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>A complete runtime run refuses a container test that its list does not name, after all containers ran. This check compares the names first.</summary>
internal static class RuntimeTestsCheck
{
    internal const string Path = ".github/scripts/common_runtime_tests.json";
    private const string Project = "tests/Aspire.Hosting.LocalStack.Integration.Tests/";

    internal static IEnumerable<Finding> Find(RepositoryFile list, TestInventory inventory)
    {
        var manifest = JsonNode.Parse(list.Text)!;
        var listed = manifest["scenarios"]!.AsArray().Concat(manifest["exclusions"]!.AsArray())
            .Select(static row => $"{row!["class"]!.GetValue<string>().Split('.')[^1]}.{row["method"]!.GetValue<string>()}").ToArray();
        var tests = inventory.Tests.Where(static test => test.File.StartsWith(Project, StringComparison.Ordinal)).Select(static test => test.Name).ToArray();
        return tests.Except(listed, StringComparer.Ordinal).Select(static name => new Finding(Path, 1, $"Runtime tests: {name} is missing. Add a line to \"scenarios\" for the test, or for each of its rows."))
            .Concat(listed.Except(tests, StringComparer.Ordinal).Select(static name => new Finding(Path, 1, $"Runtime tests: {name} does not exist or does not run. Remove its lines.")));
    }
}
