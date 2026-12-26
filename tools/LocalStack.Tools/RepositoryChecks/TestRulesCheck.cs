namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Three rules for tests that no compiler checks. A place that was there before a rule stands in the committed list, as a number for its file and
/// rule, and the number only falls. A new place is a finding.
/// </summary>
internal static class TestRulesCheck
{
    private static readonly TestRule[] Rules =
    [
        new("order", TestRulePlaces.OrderBlind,
            "IsEquivalentTo ignores the order unless the test asks for it, so a wrong order would pass. Say CollectionOrdering.Matching, or CollectionOrdering.Any when no order is promised."),
        new("verdict", TestRulePlaces.OnlyTrueOrFalse,
            "a failure prints only \"false\" and not the values. Use an assertion that knows them, such as Contains, IsEquivalentTo or IsEqualTo."),
        new("clock", TestRulePlaces.RealClock,
            "the real clock decides here. Wait for the event, or give the product a controlled TimeProvider. A limit that only a hang reaches comes from HangGuard."),
    ];

    internal static IEnumerable<Finding> Find(IReadOnlyList<RepositoryFile> files, CommittedList accepted)
    {
        var listed = accepted.Entries.ToDictionary(static entry => (Rule: entry.Fields[0], File: entry.Fields[^2]));
        foreach (var file in files.Where(static file => file.IsCSharp && file.Path.StartsWith("tests/", StringComparison.Ordinal)))
        {
            foreach (var rule in Rules)
            {
                var lines = file.Regions.SelectMany(region => rule.Places(region.Root).Select(place => region.LineOffset + RepositoryFile.LineOf(place))).Order().ToArray();
                listed.Remove((rule.Name, file.Path), out var entry);
                var allowed = entry is null ? 0 : accepted.Number(entry, 2);

                if (lines.Length > allowed)
                {
                    yield return new Finding(file.Path, lines[^1],
                        $"Test rule '{rule.Name}': {rule.Reason} {accepted.Path} allows {allowed} places in this file, and it has {lines.Length}, at the lines {string.Join(", ", lines)}.");
                }
                else if (lines.Length < allowed)
                {
                    yield return new Finding(accepted.Path, entry!.Line,
                        $"Test rule '{rule.Name}': {file.Path} has only {lines.Length} places. {(lines.Length == 0 ? "Delete this line." : $"Replace {allowed} with {lines.Length}.")}");
                }
            }
        }

        foreach (var entry in listed.Values)
        {
            yield return new Finding(accepted.Path, entry.Line, $"Test rule: no file {entry.Fields[^2]}, or no rule '{entry.Fields[0]}'. Delete this line.");
        }
    }
}
