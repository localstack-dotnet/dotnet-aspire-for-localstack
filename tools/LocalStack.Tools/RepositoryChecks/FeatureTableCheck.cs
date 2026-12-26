using System.Text.RegularExpressions;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Each row of the feature table has a valid state for every backend, each note is defined and used in its section,
/// a proven backend names its proof, and each named test exists.
/// </summary>
internal static partial class FeatureTableCheck
{
    internal const string Path = "docs/feature-table.md";
    private static readonly string[] CommandProofs = ["check-export", "check-apphosts", "verify-consumer"];

    internal static IEnumerable<Finding> Find(RepositoryFile table, TestInventory inventory)
    {
        var findings = new List<Finding>();
        var section = new Section();
        var rows = 0;
        var lines = table.Text.ReplaceLineEndings("\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                section.Close(findings);
                section = new Section();
            }
            else if (Note().Match(line) is { Success: true } note)
            {
                section.Notes[note.Groups["id"].Value] = index + 1;
            }
            else if (line is ['|', ..] && !line.StartsWith("| ---", StringComparison.Ordinal))
            {
                var cells = line.Trim().Trim('|').Split('|', StringSplitOptions.TrimEntries);

                if (cells is ["#", "Capability", .., "Proof"])
                {
                    section.Backends = cells[2..^1];
                    continue;
                }

                rows++;
                CheckRow(cells, index + 1, section, inventory, findings);
            }
        }

        section.Close(findings);

        if (rows == 0)
        {
            findings.Add(new Finding(Path, 1, "Feature table: no row was found. Restore the tables or teach this check their new form."));
        }

        return findings;
    }

    private static void CheckRow(string[] cells, int line, Section section, TestInventory inventory, List<Finding> findings)
    {
        if (cells.Length != section.Backends.Length + 3)
        {
            findings.Add(new Finding(Path, line, $"Feature table: the row has {cells.Length} cells, its header has {section.Backends.Length + 3}. Give every backend one state."));
            return;
        }

        var row = $"Feature table: row {cells[0]}";
        var proven = CheckProof(cells[^1], line, row, section, inventory, findings);
        foreach (var (backend, cell) in section.Backends.Zip(cells[2..^1]))
        {
            var state = State().Match(cell);

            if (!state.Success)
            {
                findings.Add(new Finding(Path, line, $"{row}, {backend}: '{cell}' is no state. Write Proven, Planned, 'Partly [n]' or 'Not offered [n]' with the number of a note."));
            }
            else if (state.Groups["note"].Success)
            {
                section.References.Add((state.Groups["note"].Value, line));
            }
            else if (cell == "Proven" && !proven.Contains(backend))
            {
                findings.Add(new Finding(Path, line, $"{row}, {backend}: Proven, but the proof names nothing for this backend. Name its test or change the state."));
            }
        }
    }

    private static HashSet<string> CheckProof(string proof, int line, string row, Section section, TestInventory inventory, List<Finding> findings)
    {
        var proven = new HashSet<string>(StringComparer.Ordinal);

        if (proof == "None")
        {
            return proven;
        }

        foreach (var part in proof.Split(';', StringSplitOptions.TrimEntries))
        {
            var match = Proof().Match(part);
            var backends = match.Groups["backends"].Value.Split(',', StringSplitOptions.TrimEntries);

            if (!match.Success || backends.Except(section.Backends, StringComparer.Ordinal).Any())
            {
                findings.Add(new Finding(Path, line, $"{row}: cannot read the proof '{part}'. Write 'Backend: `Class.Method`, `Class.Method`' with the backends of this table, or None."));
                proven.UnionWith(section.Backends);
                continue;
            }

            proven.UnionWith(backends);
            findings.AddRange(match.Groups["test"].Captures.Select(static capture => capture.Value)
                .Where(test => !CommandProofs.Contains(test, StringComparer.Ordinal) && !inventory.Contains(test))
                .Select(test => new Finding(Path, line, $"{row}: the test {test} does not exist or does not run. Name the test that proves this today, or change the state.")));
        }

        return proven;
    }

    [GeneratedRegex(@"^- \[(?<id>[0-9]+)\] \S", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex Note();

    [GeneratedRegex(@"^(?:Proven|Planned|(?:Partly|Not offered) \[(?<note>[0-9]+)\])$", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex State();

    [GeneratedRegex(@"^(?<backends>[^:`]+): `(?<test>[^`]+)`(?:, `(?<test>[^`]+)`)*$", RegexOptions.None, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex Proof();

    /// <summary>The table and the notes under one heading.</summary>
    private sealed class Section
    {
        internal string[] Backends { get; set; } = [];

        internal Dictionary<string, int> Notes { get; } = [with(StringComparer.Ordinal)];

        internal List<(string Note, int Line)> References { get; } = [];

        internal void Close(List<Finding> findings)
        {
            findings.AddRange(References.Where(reference => !Notes.ContainsKey(reference.Note))
                .Select(static reference => new Finding(Path, reference.Line, $"Feature table: note [{reference.Note}] is not below this table. Write it as '- [{reference.Note}] ...'.")));
            findings.AddRange(Notes.Where(note => References.TrueForAll(reference => reference.Note != note.Key))
                .Select(static note => new Finding(Path, note.Value, $"Feature table: no state uses note [{note.Key}]. Delete the note or refer to it.")));
        }
    }
}
