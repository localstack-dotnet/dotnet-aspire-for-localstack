using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Every test of the latest stable release still exists with all its argument rows and assertions, or has a line in the
/// list. A line says what the test became, holds the fingerprint of that, and gives the reason. The same holds for a
/// helper that asserts for the tests.
/// </summary>
internal static partial class PublishedTestsCheck
{
    private const string Removed = "removed";
    private const string NoFingerprint = "-";

    /// <summary>The release that the list names. A preview is refused, because its tests are not published.</summary>
    internal static string ReadTag(CommittedList list) =>
        list.Comments.Select(static comment => TagLine().Match(comment)).SingleOrDefault(static match => match.Success)?.Groups["tag"].Value
            ?? throw new InvalidDataException($"{list.Path}: Published tests: write the tag of the latest stable release as one line '# Tag: 1.2.3'.");

    internal static IEnumerable<Finding> Find(TestInventory release, TestInventory today, CommittedList list)
    {
        var entries = list.Entries.ToLookup(static entry => entry.Fields[0], StringComparer.Ordinal);
        foreach (var test in release.Checking.OrderBy(static test => test.Key, StringComparer.Ordinal))
        {
            var current = today.Checking[test.Key].ToArray();
            var lost = Lost(test, current);
            var changed = current.Length == 0 || lost.Count > 0;
            if (changed && !entries.Contains(test.Key))
            {
                yield return Unlisted(test.Key, current, lost, today, list);
            }
            else if (!changed)
            {
                foreach (var entry in entries[test.Key])
                {
                    yield return new Finding(list.Path, entry.Line, $"Published tests: {test.Key} is as it was in the release. Delete this line.");
                }
            }
        }

        foreach (var entry in entries.SelectMany(static group => group.Skip(1)))
        {
            yield return new Finding(list.Path, entry.Line, $"Published tests: {entry.Fields[0]} is listed twice. Write what became of it in one line.");
        }

        foreach (var entry in list.Entries)
        {
            if (Problem(entry, release, today) is { } problem)
            {
                yield return new Finding(list.Path, entry.Line, $"Published tests: {problem}");
            }
        }
    }

    private static Finding Unlisted(string name, TestMethod[] current, List<string> lost, TestInventory today, CommittedList list)
    {
        var what = current.Length == 0
            ? "is gone, renamed or switched off"
            : $"has lost {lost.Count} of its argument rows and assertions, first: {lost[0]}";
        var line = string.Join('\t', name, current.Length == 0 ? "<names today, or removed>" : name, current.Length == 0 ? "<fingerprint, or ->" : Fingerprint([name], today), "<reason>");
        return new Finding(current.Length == 0 ? list.Path : current[0].File, current.Length == 0 ? 1 : current[0].Line,
            $"Published tests: {name} {what}. Restore it. Only the maintainer decides about removing or weakening it. A rename, or a change after that decision, needs this line in {list.Path}: {line}");
    }

    private static string? Problem(CommittedEntry entry, TestInventory release, TestInventory today)
    {
        if (entry.Fields.Count != 4 || entry.Fields.Any(string.IsNullOrWhiteSpace))
        {
            return "write the name in the release, the names today or 'removed', the fingerprint or '-', and the reason, with TAB between them.";
        }

        var (name, names, fingerprint) = (entry.Fields[0], entry.Fields[1].Split(", "), entry.Fields[2]);
        if (!release.Checking.Contains(name))
        {
            return $"the release has no test {name}. Restore the name that this line stood for, or delete the line.";
        }

        if (names is [Removed])
        {
            return today.Checking.Contains(name) || fingerprint != NoFingerprint
                ? $"{name} counts as removed. Write '{NoFingerprint}' as its fingerprint, and name the test here when it still exists."
                : null;
        }

        if (names.FirstOrDefault(current => !today.Checking.Contains(current)) is { } missing)
        {
            return $"{missing} is missing or switched off, and it stands for {name} of the release. Restore it, or write its new name here. Only the maintainer decides about removing it.";
        }

        var expected = Fingerprint(names, today);
        return fingerprint == expected
            ? null
            : $"the argument rows or assertions of {entry.Fields[1]} changed since this line was written. Restore them, or write the fingerprint {expected} here so that the review sees the change. Only the maintainer decides about weakening a published test.";
    }

    private static List<string> Lost(IEnumerable<TestMethod> release, IEnumerable<TestMethod> today)
    {
        var rest = today.SelectMany(static method => method.Checks).ToList();
        return [.. release.SelectMany(static method => method.Checks).Where(check => !rest.Remove(check))];
    }

    /// <summary>A short digest of everything the named tests check, in an order that does not depend on the file.</summary>
    private static string Fingerprint(IEnumerable<string> names, TestInventory today)
    {
        var checks = names.SelectMany(name => today.Checking[name]).SelectMany(static method => method.Checks).Order(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', checks))))[..8];
    }

    [GeneratedRegex(@"^# Tag: (?<tag>v?[0-9]+\.[0-9]+\.[0-9]+)$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TagLine();
}
