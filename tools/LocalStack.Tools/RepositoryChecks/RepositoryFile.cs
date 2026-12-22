using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>A repository file by its relative path, with its C# syntax parsed once for every check.</summary>
internal sealed class RepositoryFile(string path, string text)
{
    /// <summary>"FileBasedProgram" accepts the <c>#:</c> directives of a file-based app; without it they are parse errors.</summary>
    private static readonly CSharpParseOptions ParseOptions =
        new CSharpParseOptions(LanguageVersion.Preview).WithFeatures([new KeyValuePair<string, string>("FileBasedProgram", "true")]);

    private readonly Lazy<IReadOnlyList<SourceRegion>> _regions = new(() => ReadRegions(text));

    internal string Path { get; } = path;

    internal string Text { get; } = text;

    internal bool IsCSharp => Path.EndsWith(".cs", StringComparison.Ordinal);

    internal int LineCount => Text.AsSpan().Count('\n') + (Text.Length == 0 || Text[^1] == '\n' ? 0 : 1);

    /// <summary>The active code first, then each inactive <c>#if</c> region parsed as C# of its own.</summary>
    internal IReadOnlyList<SourceRegion> Regions => _regions.Value;

    internal static int LineOf(SyntaxNodeOrToken node) => node.GetLocation()!.GetLineSpan().StartLinePosition.Line + 1;

    private static List<SourceRegion> ReadRegions(string text)
    {
        var regions = new List<SourceRegion> { Parse(text, 0) };
        for (var index = 0; index < regions.Count; index++)
        {
            var region = regions[index];
            foreach (var trivia in region.Root.DescendantTrivia().Where(static trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia)))
            {
                regions.Add(Parse(trivia.ToString(), region.LineOffset + trivia.GetLocation().GetLineSpan().StartLinePosition.Line));
            }
        }

        return regions;
    }

    private static SourceRegion Parse(string text, int lineOffset) =>
        new(CSharpSyntaxTree.ParseText(text, ParseOptions).GetCompilationUnitRoot(), lineOffset);
}

/// <summary>A parsed part of a C# file and the number of file lines before it.</summary>
internal sealed record SourceRegion(CompilationUnitSyntax Root, int LineOffset);
