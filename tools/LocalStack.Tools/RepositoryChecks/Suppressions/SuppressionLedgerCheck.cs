using System.Globalization;

namespace LocalStack.Tools.RepositoryChecks.Suppressions;

/// <summary>
/// Compares every suppression in the repository with the committed ledger. What hides a suppression is a mistake and cannot be
/// listed: a section declared twice, a section that matches no file, and a rule that one file suppresses twice.
/// </summary>
internal static class SuppressionLedgerCheck
{
    internal static IEnumerable<Finding> Find(IReadOnlyList<RepositoryFile> files, CommittedList ledger)
    {
        var suppressions = SuppressionReader.Read(files).ToArray();
        foreach (var hidden in SuppressionShape.Find(files, suppressions))
        {
            yield return new Finding(hidden.File, hidden.Line,
                $"Suppression ledger: '{hidden.Entry}' hides a suppression, and no line in {ledger.Path} allows it. Keep one section, delete the one without a file, or suppress the rule in one way only.");
        }

        var actual = suppressions.ToLookup(static suppression => suppression.Entry, StringComparer.Ordinal);
        var listed = ledger.Entries.ToLookup(static entry => entry.Fields[0], StringComparer.Ordinal);

        foreach (var group in actual.Where(group => group.Count() > listed[group.Key].Count()))
        {
            foreach (var suppression in group.Skip(listed[group.Key].Count()))
            {
                yield return new Finding(suppression.File, suppression.Line,
                    $"Suppression ledger: '{suppression.Entry}' is not in {ledger.Path}. When it lowers a check, fix the code instead: a new suppression is the maintainer's decision. For a stricter setting, or after that decision, add this text as a line there.");
            }
        }

        foreach (var entry in listed.SelectMany(group => group.Skip(actual[group.Key].Count())))
        {
            yield return new Finding(ledger.Path, entry.Line, $"Suppression ledger: nothing matches '{entry.Fields[0]}' any more. Delete this line.");
        }
    }

    /// <summary>One spelling for a rule: upper case, and a bare compiler warning number as the compiler names it.</summary>
    internal static string NormalizeRule(string id) =>
        id.Trim() is { Length: > 0 } trimmed && trimmed.All(char.IsAsciiDigit)
            ? string.Create(CultureInfo.InvariantCulture, $"CS{int.Parse(trimmed, CultureInfo.InvariantCulture):D4}")
            : id.Trim().ToUpperInvariant();
}
