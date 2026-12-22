using System.Globalization;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>Every test of the latest stable release that still exists, under its current name, keeps existing.</summary>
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

        foreach (var entry in list.Entries.Where(entry => !inventory.Contains(entry.Fields[0])))
        {
            yield return new Finding(list.Path, entry.Line,
                $"Published tests: {entry.Fields[0]} is missing, skipped or explicit. Restore it. If it was renamed or moved, write its new name here and keep the old one in the second field. Only the maintainer decides about removing it.");
        }
    }
}
