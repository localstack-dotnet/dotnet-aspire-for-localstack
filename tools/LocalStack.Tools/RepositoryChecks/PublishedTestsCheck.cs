using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Every test of the latest stable release still exists with all its argument rows and assertions and without a new way
/// around them, or has a line in the list. A line says what the test became, holds the fingerprint of that, and gives the
/// reason. The same holds for a helper that asserts for the tests.
/// </summary>
internal static partial class PublishedTestsCheck
{
    private const string Removed = "removed";
    private const string NoFingerprint = "-";
    private const string SameInOtherWords = "When it checks the same in other words, say so in the reason.";

    /// <summary>The release that the list names. A preview is refused, because its tests are not published.</summary>
    internal static string ReadTag(CommittedList list) =>
        list.Comments.Select(static comment => TagLine().Match(comment)).SingleOrDefault(static match => match.Success)?.Groups["tag"].Value
            ?? throw new InvalidDataException($"{list.Path}: Published tests: write the tag of the latest stable release as one line '# Tag: 1.2.3'.");

    /// <summary>A newer stable release in the clone publishes more tests than the header protects.</summary>
    internal static IEnumerable<Finding> FindNewerRelease(CommittedList list, IEnumerable<string> tags)
    {
        var tag = ReadTag(list);
        var newest = tags.Where(static candidate => StableTag().IsMatch(candidate)).MaxBy(VersionOf);
        if (newest is not null && VersionOf(newest) > VersionOf(tag))
        {
            yield return new Finding(list.Path, 1, $"Published tests: the header names {tag}, and {newest} is released. Write '# Tag: {newest}' and delete every line below it.");
        }

        static Version VersionOf(string tag) => Version.Parse(tag.TrimStart('v'));
    }

    internal static IEnumerable<Finding> Find(TestInventory release, TestInventory today, CommittedList list)
    {
        var entries = list.Entries.ToLookup(static entry => entry.Fields[0], StringComparer.Ordinal);
        foreach (var name in release.Checking.Select(static test => test.Key).Order(StringComparer.Ordinal))
        {
            var difference = Difference(name, release, today);
            if (difference is not null && !entries.Contains(name))
            {
                yield return Unlisted(name, today.Checking[name].FirstOrDefault(), difference, release, today, list);
            }
            else if (difference is null)
            {
                foreach (var entry in entries[name])
                {
                    yield return new Finding(list.Path, entry.Line, $"Published tests: {name} is as it was in the release. Delete this line.");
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

    private static Finding Unlisted(string name, TestMethod? current, string difference, TestInventory release, TestInventory today, CommittedList list)
    {
        var line = string.Join('\t', name, current is null ? "<names today, or removed>" : name, current is null ? "<fingerprint, or ->" : Fingerprint([name], release, today), "<reason>");
        return new Finding(current?.File ?? list.Path, current?.Line ?? 1,
            $"Published tests: {name} {difference}. Restore it. Only the maintainer decides about removing or weakening it, or about a way around it. {SameInOtherWords} A rename, other words, or a change after that decision needs this line in {list.Path}: {line}");
    }

    /// <summary>What the test of today lacks, or a new way around its checks. Null when it protects what it protected.</summary>
    private static string? Difference(string name, TestInventory release, TestInventory today)
    {
        if (!today.Checking.Contains(name))
        {
            return "is gone, renamed or switched off";
        }

        var lost = Missing(release.Checking[name].SelectMany(static method => method.Checks), today.Checking[name].SelectMany(static method => method.Checks));
        if (lost.Count > 0)
        {
            return $"has lost {lost.Count} of its argument rows and assertions, first: {lost[0]}";
        }

        var limits = Missing(today.WithHelpers(name).SelectMany(static method => method.Limits), release.WithHelpers(name).SelectMany(static method => method.Limits));
        return limits.Count > 0 ? $"can now end without its checks: {limits[0]}" : null;
    }

    private static string? Problem(CommittedEntry entry, TestInventory release, TestInventory today)
    {
        if (entry.Fields.Count != 4 || entry.Fields.Any(string.IsNullOrWhiteSpace) || entry.Fields[3] is ['<', ..])
        {
            return "write the name in the release, the names today or 'removed', the fingerprint or '-', and the reason in your own words, with TAB between them.";
        }

        var (name, names, fingerprint) = (entry.Fields[0], entry.Fields[1].Split(", "), entry.Fields[2]);
        if (!release.Checking.Contains(name))
        {
            return $"the release has no test {name}. Restore the name that this line stood for, or delete the line.";
        }

        if (names is [Removed])
        {
            if (today.Checking.Contains(name) || fingerprint != NoFingerprint)
            {
                return $"{name} counts as removed. Write '{NoFingerprint}' as its fingerprint, and name the test here when it still exists.";
            }

            // In the reason a name holds nothing: that test could go without a word.
            return MethodName().Matches(entry.Fields[3]).Select(static match => match.Value).FirstOrDefault(today.Checking.Contains) is { } successor
                ? $"the reason names {successor}. Write that name and the fingerprint {Fingerprint([successor], release, today)} in place of '{Removed}' and '{NoFingerprint}', so that it has to stay."
                : null;
        }

        if (names.FirstOrDefault(current => !today.Checking.Contains(current)) is { } missing)
        {
            return $"{missing} is missing or switched off, and it stands for {name} of the release. Restore it, or write its new name here. Only the maintainer decides about removing it.";
        }

        var expected = Fingerprint(names, release, today);
        return fingerprint == expected
            ? null
            : $"what {entry.Fields[1]} or its helpers check changed since this line was written. Restore it, or write the fingerprint {expected} here so that the review sees the change. Only the maintainer decides about weakening a published test. {SameInOtherWords}";
    }

    private static List<string> Missing(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var rest = actual.ToList();
        return [.. expected.Where(text => !rest.Remove(text))];
    }

    /// <summary>
    /// A short digest of everything the named tests and the helpers they call check, and of the ways around that, in an order
    /// that does not depend on the file. A helper that the release has is compared with the release itself, so a change to it
    /// asks for one line and not for one line of every test that calls it.
    /// </summary>
    private static string Fingerprint(IEnumerable<string> names, TestInventory release, TestInventory today)
    {
        var text = names.SelectMany(name => today.WithHelpers(name, release.Checking)).Distinct().SelectMany(static method => method.Checks.Concat(method.Limits)).Order(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', text))))[..8];
    }

    [GeneratedRegex(@"\b[A-Za-z]\w*\.[A-Za-z]\w*", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex MethodName();

    [GeneratedRegex(@"^# Tag: (?<tag>v?[0-9]+\.[0-9]+\.[0-9]+)$", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex TagLine();

    [GeneratedRegex(@"^v?[0-9]+\.[0-9]+\.[0-9]+$", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex StableTag();
}
