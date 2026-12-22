using System.Globalization;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Every test of the latest stable release that still exists, under its current name, keeps existing and keeps its
/// argument rows and assertions. An entry holds the name, both numbers, and the release's names when they differ.
/// </summary>
internal static class PublishedTestsCheck
{
    private const string CountPrefix = "# Listed: ";

    internal static IEnumerable<Finding> Find(TestInventory inventory, CommittedList list)
    {
        var count = string.Create(CultureInfo.InvariantCulture, $"{CountPrefix}{list.Entries.Count}");
        if (list.Entries.Count == 0 || !list.Comments.Contains(count, StringComparer.Ordinal))
        {
            yield return new Finding(list.Path, 1,
                $"Published tests: the list holds {list.Entries.Count} tests and its header does not say '{count}'. Restore the lines that were removed; only the maintainer decides about a published test.");
        }

        foreach (var entry in list.Entries.GroupBy(static entry => entry.Fields[0], StringComparer.Ordinal).SelectMany(static group => group.Skip(1)))
        {
            yield return new Finding(list.Path, entry.Line, $"Published tests: {entry.Fields[0]} is listed twice. Restore the name of the test that this line stood for.");
        }

        var tests = inventory.Tests.ToLookup(static test => test.Name, StringComparer.Ordinal);
        foreach (var entry in list.Entries)
        {
            var test = tests[entry.Fields[0]].ToArray();
            var (rows, assertions) = (test.Sum(static method => method.Rows), test.Sum(static method => method.Assertions));
            if (test.Length > 0 && (rows < list.Number(entry, 1) || assertions < list.Number(entry, 2)))
            {
                yield return new Finding(test[0].File, test[0].Line,
                    $"Published tests: {entry.Fields[0]} has {rows} argument rows and {assertions} assertions, and {list.Path} requires {entry.Fields[1]} and {entry.Fields[2]}. Restore them; only the maintainer decides about weakening it.");
            }
        }

        foreach (var entry in list.Entries.Where(entry => !inventory.Contains(entry.Fields[0])))
        {
            yield return new Finding(list.Path, entry.Line,
                $"Published tests: {entry.Fields[0]} is missing, skipped or explicit. Restore it. If it was renamed or moved, write its new name here and keep the old one in the last field. Only the maintainer decides about removing it.");
        }
    }
}
