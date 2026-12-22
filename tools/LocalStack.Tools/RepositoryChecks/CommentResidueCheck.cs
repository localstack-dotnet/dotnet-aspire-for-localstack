using System.Text.RegularExpressions;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// A comment states its reason where it stands: no code of a plan, task, question or finding, and no path of a
/// document. The same codes stay out of test names, apart from the listed ones.
/// </summary>
internal static partial class CommentResidueCheck
{
    internal static IEnumerable<Finding> Find(IReadOnlyList<RepositoryFile> files, TestInventory inventory, CommittedList names)
    {
        foreach (var file in files)
        {
            foreach (var comment in CommentReader.Read(file))
            {
                // An upstream source link is evidence for a workaround, and its path is not ours.
                var text = UpstreamLink().Replace(comment.Text, string.Empty);
                foreach (var match in Code().Matches(text).Concat(DocumentPath().Matches(text)))
                {
                    yield return new Finding(file.Path, comment.Line,
                        $"Comment residue: '{match.Value}' means nothing to a reader of this file. Say the reason itself, or delete the reference.");
                }
            }
        }

        var listed = names.Entries.ToDictionary(static entry => entry.Fields[0], StringComparer.Ordinal);
        foreach (var test in inventory.Tests.Where(test => TestNameCode().IsMatch(test.Name) && !listed.Remove(test.Name)))
        {
            yield return new Finding(test.File, test.Line, $"Comment residue: the test name {test.Name} carries a plan code. Name the behavior it protects.");
        }

        foreach (var entry in listed.Values)
        {
            yield return new Finding(names.Path, entry.Line, $"Comment residue: no test with a plan code is named {entry.Fields[0]}. Delete this line.");
        }
    }

    [GeneratedRegex(@"\b(?:(?:Task|Phase|Plan|Finding|Question|Checkpoint|Workstream) [0-9]+|Q[0-9]{1,3}|AZ-?[0-9]+|W[0-9]{1,2}|X(?!64|86)[0-9]{1,2}[a-z]?|ADR[- ]?[0-9]+)\b|\w* ?§ ?[0-9.]*",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Code();

    [GeneratedRegex(@"[\w./-]+\.md\b|\b(?:docs|internal-docs)/[\w./-]+", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DocumentPath();

    [GeneratedRegex(@"https?://(?!github\.com/localstack-dotnet/)\S+", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UpstreamLink();

    [GeneratedRegex("[._](?:Q[0-9]{1,3}|AZ_?[0-9]+|W[0-9]{1,2}|X(?!64|86)[0-9]{1,2}[a-z]?|(?:Task|Phase|Plan|Finding|Question)_?[0-9]+)(?=_|$)",
        RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TestNameCode();
}
