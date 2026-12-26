using System.Text.RegularExpressions;

namespace LocalStack.Tools.RepositoryChecks.Snippets;

/// <summary>
/// Reads the C# fences of the documentation. A marker on the line above keeps one out of the compilation: a deliberate
/// fragment anywhere, or an example of the previous major version in the upgrade guide.
/// </summary>
internal static partial class SnippetReader
{
    private const string UpgradeGuide = "docs/UPGRADING.md";
    private const string Fragment = "<!-- snippet: fragment -->";
    private const string Previous = "<!-- snippet: 13.x -->";

    /// <summary>The changelog keeps what past releases said, and the templates under <c>.github/</c> have no example of their own.</summary>
    internal static bool Reads(RepositoryFile file) =>
        file.Path.EndsWith(".md", StringComparison.Ordinal) && file.Path != "CHANGELOG.md" && !file.Path.StartsWith(".github/", StringComparison.Ordinal);

    internal static IReadOnlyList<Snippet> Read(RepositoryFile page, ICollection<Finding> findings)
    {
        var snippets = new List<Snippet>();
        var lines = page.Text.ReplaceLineEndings("\n").Split('\n');
        string? fence = null;
        var start = 0;
        for (var index = 0; index < lines.Length; index++)
        {
            var match = Fence().Match(lines[index]);
            var info = match.Groups["info"].Value.Trim();

            if (fence is not null)
            {
                if (match.Success && info.Length == 0 && match.Groups["fence"].Value.StartsWith(fence, StringComparison.Ordinal))
                {
                    if (IsCompiled(lines, start))
                    {
                        snippets.Add(new Snippet(page.Path, start + 2, string.Join('\n', lines[(start + 1)..index])));
                    }

                    fence = null;
                }

                continue;
            }

            if (match.Success)
            {
                fence = match.Groups["fence"].Value;
                start = index;

                if (info != "csharp" && info.ToUpperInvariant() is "CS" or "C#" or "CSHARP")
                {
                    findings.Add(new Finding(page.Path, index + 1, $"Snippets: write csharp instead of '{info}', so that this example compiles."));
                }
            }
            else if (lines[index].TrimStart().StartsWith("<!-- snippet:", StringComparison.Ordinal) && !IsMarker(page, lines, index))
            {
                findings.Add(new Finding(page.Path, index + 1,
                    $"Snippets: a marker is exactly '{Fragment}', or '{Previous}' in {UpgradeGuide}, and stands directly above a csharp fence. Fix or delete it."));
            }
        }

        return snippets;
    }

    private static bool IsCompiled(string[] lines, int start) =>
        Fence().Match(lines[start]).Groups["info"].Value.Trim() == "csharp" && (start == 0 || lines[start - 1].Trim() is not (Fragment or Previous));

    private static bool IsMarker(RepositoryFile page, string[] lines, int index) =>
        (lines[index].Trim() == Fragment || (lines[index].Trim() == Previous && page.Path == UpgradeGuide))
        && index + 1 < lines.Length && Fence().Match(lines[index + 1]).Groups["info"].Value.Trim() == "csharp";

    [GeneratedRegex("^ *(?<fence>`{3,}|~{3,})(?<info>[^`]*)$", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex Fence();
}

/// <summary>One C# example: its page, the 1-based line of its first code line, and its code.</summary>
internal sealed record Snippet(string Page, int Line, string Code);
