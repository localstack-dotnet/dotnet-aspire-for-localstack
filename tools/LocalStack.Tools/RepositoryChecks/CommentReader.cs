using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Reads the comments of the repository's code and configuration files, one line at a time.
/// <list type="bullet">
/// <item>C# is parsed, so a string never reads as a comment; an inactive <c>#if</c> region is read too.</item>
/// <item>MSBuild and other XML files give their XML comments.</item>
/// <item>Analyzer configs give full-line <c>#</c> and <c>;</c> comments.</item>
/// <item>Workflows, scripts and other configuration give their <c>#</c> comments: a <c>#</c> at the start of a
/// line or after a space, outside a quoted string.</item>
/// <item>JavaScript is lexed: strings, template literals and regular expression literals are skipped.</item>
/// </list>
/// Any other file has no comments to read.
/// </summary>
internal static class CommentReader
{
    private const char NoCharacter = '\0';

    private static readonly string[] XmlExtensions = [".csproj", ".props", ".targets", ".slnx", ".config", ".xml"];
    private static readonly string[] AnalyzerConfigExtensions = [".editorconfig", ".globalconfig"];
    private static readonly string[] HashExtensions = [".yml", ".yaml", ".gitattributes", ".gitignore", ".ps1", ".sh", "BannedSymbols.txt"];
    private static readonly string[] ScriptExtensions = [".js", ".mjs", ".ts"];

    internal static IEnumerable<SourceLine> Read(RepositoryFile file)
    {
        if (file.IsCSharp)
        {
            return CSharp(file);
        }

        // Every other reader counts line feeds only.
        var text = file.Text.ReplaceLineEndings("\n");
        if (Has(file, XmlExtensions))
        {
            return XDocument.Parse(text, LoadOptions.SetLineInfo).DescendantNodes().OfType<XComment>()
                .SelectMany(static comment => Lines(comment.Value, ((IXmlLineInfo)comment).LineNumber));
        }

        if (Has(file, AnalyzerConfigExtensions))
        {
            return Lines(text, 1).Where(static line => line.Text.AsSpan().TrimStart() is ['#' or ';', ..]);
        }

        if (Has(file, HashExtensions))
        {
            return HashComments(text);
        }

        return Has(file, ScriptExtensions) ? ScriptComments(text) : [];
    }

    private static bool Has(RepositoryFile file, string[] extensions) =>
        extensions.Any(extension => file.Path.EndsWith(extension, StringComparison.Ordinal));

    private static IEnumerable<SourceLine> CSharp(RepositoryFile file) =>
        from region in file.Regions
        from trivia in region.Root.DescendantTrivia(descendIntoTrivia: true)
        where trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia
            or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia
        from line in Lines(trivia.ToFullString(), region.LineOffset + trivia.GetLocation().GetLineSpan().StartLinePosition.Line + 1)
        select line;

    /// <summary>The <c>#</c> comment of each line, outside quotes opened at a token boundary; a midword apostrophe is ordinary text.</summary>
    private static List<SourceLine> HashComments(string text)
    {
        var result = new List<SourceLine>();
        foreach (var line in Lines(text, 1))
        {
            char? quote = null;
            for (var position = 0; position < line.Text.Length; position++)
            {
                var character = line.Text[position];
                var previous = position == 0 ? ' ' : line.Text[position - 1];
                if (quote is not null)
                {
                    quote = character == quote ? null : quote;
                }
                else if (character is '"' or '\'' && (char.IsWhiteSpace(previous) || previous is ':' or '=' or '[' or ','))
                {
                    quote = character;
                }
                else if (character == '#' && char.IsWhiteSpace(previous))
                {
                    result.Add(line with { Text = line.Text[position..] });
                    break;
                }
            }
        }

        return result;
    }

    private static List<SourceLine> ScriptComments(string text)
    {
        var result = new List<SourceLine>();
        var line = 1;
        var index = 0;
        var previous = NoCharacter;
        while (index < text.Length)
        {
            var character = text[index];
            var next = index + 1 < text.Length ? text[index + 1] : NoCharacter;
            int end;
            if (character == '/' && next is '/' or '*')
            {
                end = next == '/' ? IndexOrLength(text, "\n", index) : Math.Min(IndexOrLength(text, "*/", index + 2) + 2, text.Length);
                result.AddRange(Lines(text[index..end], line));
            }
            else if (character is '"' or '\'' or '`' || (character == '/' && StartsRegex(previous)))
            {
                end = LiteralEnd(text, index, character);
                previous = 'a';
            }
            else
            {
                end = index + 1;
                previous = char.IsWhiteSpace(character) ? previous : character;
            }

            line += text.AsSpan(index, end - index).Count('\n');
            index = end;
        }

        return result;
    }

    private static int IndexOrLength(string text, string value, int start)
    {
        var found = text.IndexOf(value, start, StringComparison.Ordinal);
        return found < 0 ? text.Length : found;
    }

    /// <summary>A <c>/</c> starts a regular expression literal, not a division, after an operator, an opening bracket or the start of the file.</summary>
    private static bool StartsRegex(char previous) => previous == NoCharacter || "(,=:[!&|?{};+-*%<>~^".Contains(previous, StringComparison.Ordinal);

    /// <summary>The index after the literal that opens at <paramref name="start"/>; only a template literal spans lines.</summary>
    private static int LiteralEnd(string text, int start, char delimiter)
    {
        var inClass = false;
        var index = start + 1;
        while (index < text.Length)
        {
            var character = text[index];
            if (character == '\n' && delimiter != '`')
            {
                return index;
            }
            else if (delimiter == '/' && character is '[' or ']')
            {
                inClass = character == '[';
            }
            else if (character == delimiter && !inClass)
            {
                return index + 1;
            }

            index += character == '\\' ? 2 : 1;
        }

        return text.Length;
    }

    private static IEnumerable<SourceLine> Lines(string text, int firstLine) =>
        text.Split('\n').Select((part, offset) => new SourceLine(firstLine + offset, part.TrimEnd('\r')));
}

/// <summary>One comment line with its 1-based line number.</summary>
internal sealed record SourceLine(int Line, string Text);
