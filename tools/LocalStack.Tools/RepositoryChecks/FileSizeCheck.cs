namespace LocalStack.Tools.RepositoryChecks;

/// <summary>No C# file is longer than the limit. A file that already was is listed with its size, which only falls.</summary>
internal static class FileSizeCheck
{
    internal const int Limit = 800;

    internal static IEnumerable<Finding> Find(IReadOnlyList<RepositoryFile> files, CommittedList list)
    {
        var listed = list.Entries.ToDictionary(static entry => entry.Fields[0], StringComparer.Ordinal);
        foreach (var file in files.Where(static file => file.IsCSharp && file.LineCount > Limit))
        {
            if (!listed.Remove(file.Path, out var entry))
            {
                yield return new Finding(file.Path, Limit + 1,
                    $"File size: {file.LineCount} lines, the limit is {Limit}. Move a subject with its own name to another file.");
                continue;
            }

            var size = list.Number(entry, 1);

            if (file.LineCount > size)
            {
                yield return new Finding(file.Path, size + 1,
                    $"File size: {file.LineCount} lines, {list.Path} allows {size}. This file only shrinks: put the new code in another file.");
            }
            else if (file.LineCount < size)
            {
                yield return new Finding(list.Path, entry.Line, $"File size: {file.Path} shrank to {file.LineCount} lines. Replace {size} with {file.LineCount}.");
            }
        }

        foreach (var entry in listed.Values)
        {
            yield return new Finding(list.Path, entry.Line, $"File size: {entry.Fields[0]} is gone or has at most {Limit} lines. Delete this line.");
        }
    }
}
