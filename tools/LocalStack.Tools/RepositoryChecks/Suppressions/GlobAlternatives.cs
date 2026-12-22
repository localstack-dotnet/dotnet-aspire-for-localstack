namespace LocalStack.Tools.RepositoryChecks.Suppressions;

/// <summary>
/// Expands the brace groups of an <c>.editorconfig</c> glob into one glob for each alternative, nested groups included.
/// A group without a comma, such as a numeric range, stays as written, and so does a character class.
/// </summary>
internal static class GlobAlternatives
{
    internal static IReadOnlyList<string> Expand(string glob)
    {
        if (FirstGroup(glob) is not { } group)
        {
            return [glob];
        }

        var (open, close) = group;
        var alternatives = SplitTopLevel(glob[(open + 1)..close]);
        if (alternatives.Count > 1)
        {
            return [.. alternatives.SelectMany(alternative => Expand(glob[..open] + alternative + glob[(close + 1)..]))];
        }

        return [.. Expand(alternatives[0]).SelectMany(body => Expand(glob[(close + 1)..]).Select(tail => glob[..open] + "{" + body + "}" + tail))];
    }

    private static (int Open, int Close)? FirstGroup(string glob)
    {
        var open = -1;
        foreach (var (index, character, depth) in Scan(glob))
        {
            if (character == '{' && depth == 1)
            {
                open = index;
            }
            else if (character == '}' && depth == 0 && open >= 0)
            {
                return (open, index);
            }
        }

        return null;
    }

    private static List<string> SplitTopLevel(string body)
    {
        var parts = new List<string>();
        var start = 0;
        foreach (var (index, character, depth) in Scan(body))
        {
            if (character == ',' && depth == 0)
            {
                parts.Add(body[start..index]);
                start = index + 1;
            }
        }

        parts.Add(body[start..]);
        return parts;
    }

    /// <summary>The characters outside escapes and character classes, with the brace depth after each.</summary>
    private static IEnumerable<(int Index, char Character, int Depth)> Scan(string glob)
    {
        var depth = 0;
        var index = 0;
        while (index < glob.Length)
        {
            var character = glob[index];
            var classLength = character == '[' ? glob.AsSpan(index).IndexOf(']') + 1 : 0;
            if (character == '\\' || classLength > 0)
            {
                index += Math.Max(classLength, 2);
                continue;
            }

            depth += character switch { '{' => 1, '}' when depth > 0 => -1, _ => 0 };
            yield return (index, character, depth);
            index++;
        }
    }
}
