using System.Globalization;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// A committed list of what a check accepts today: one entry a line, with TAB between its fields.
/// Lines that start with <c>#</c> are comments.
/// </summary>
internal sealed class CommittedList(string path, string text)
{
    internal string Path { get; } = path;

    internal IReadOnlyList<CommittedEntry> Entries { get; } =
    [
        .. Lines(text).Where(static line => line.Text is not ([] or ['#', ..])).Select(static line => new CommittedEntry(line.Number, line.Text.Split('\t'))),
    ];

    internal int Number(CommittedEntry entry, int field) =>
        int.TryParse(entry.Fields.ElementAtOrDefault(field), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new InvalidDataException($"{Path}:{entry.Line}: field {field + 1} is no number. Separate the fields with TAB and write the number.");

    private static IEnumerable<Line> Lines(string text) =>
        text.Split('\n').Select(static (line, index) => new Line(index + 1, line.TrimEnd('\r')));

    private sealed record Line(int Number, string Text);
}

/// <summary>One entry of a <see cref="CommittedList"/> with its 1-based line.</summary>
internal sealed record CommittedEntry(int Line, IReadOnlyList<string> Fields);
