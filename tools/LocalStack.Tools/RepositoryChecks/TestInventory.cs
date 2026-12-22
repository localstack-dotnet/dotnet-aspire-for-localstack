using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Every test that a normal run executes, as <c>Class.Method</c>. A test in an inactive <c>#if</c> region, one marked
/// <c>[Skip]</c> or <c>[Explicit]</c>, or one that skips itself without a condition, proves nothing and is left out.
/// </summary>
internal sealed class TestInventory
{
    private readonly HashSet<string> _names;

    internal TestInventory(IReadOnlyList<RepositoryFile> files)
    {
        Tests = [.. files.Where(static file => file.IsCSharp && file.Path.StartsWith("tests/", StringComparison.Ordinal)).SelectMany(Read)];
        _names = Tests.Select(static test => test.Name).ToHashSet(StringComparer.Ordinal);
        if (_names.Count == 0)
        {
            throw new InvalidDataException("No [Test] method was found under tests/; the repository checks would pass without checking anything.");
        }
    }

    internal IReadOnlyList<TestMethod> Tests { get; }

    internal bool Contains(string name) => _names.Contains(name);

    private static IEnumerable<TestMethod> Read(RepositoryFile file) =>
        from method in file.Regions[0].Root.DescendantNodes().OfType<MethodDeclarationSyntax>()
        where Has(method, "Test") && method.Parent is TypeDeclarationSyntax
        let type = (TypeDeclarationSyntax)method.Parent!
        where !method.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().Any(static member => Has(member, "Skip") || Has(member, "Explicit")) && !SkipsItself(method)
        select new TestMethod(file.Path, RepositoryFile.LineOf(method.Identifier), $"{type.Identifier.ValueText}.{method.Identifier.ValueText}",
            Attributes(method).Count(static name => name == "Arguments"),
            method.DescendantNodes().OfType<InvocationExpressionSyntax>().Count(static call => Calls(call, "Assert")));

    /// <summary>A skip under a condition, such as the operating system, still runs somewhere.</summary>
    private static bool SkipsItself(MethodDeclarationSyntax method) =>
        method.Body is { } body && body.Statements.OfType<ExpressionStatementSyntax>().Any(static statement => statement.Expression is InvocationExpressionSyntax call && Calls(call, "Skip"));

    private static bool Has(MemberDeclarationSyntax member, string attribute) => Attributes(member).Contains(attribute, StringComparer.Ordinal);

    /// <summary>The attributes by their simple name, however the source spells them.</summary>
    private static IEnumerable<string> Attributes(MemberDeclarationSyntax member) =>
        member.AttributeLists.SelectMany(static list => list.Attributes).Select(static attribute => attribute.Name.ToString().Split('.')[^1])
            .Select(static name => name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name);

    private static bool Calls(InvocationExpressionSyntax call, string type) =>
        call.Expression is MemberAccessExpressionSyntax { Expression: var target } && target.ToString().Split('.')[^1] == type;
}

/// <summary>A test's file, the 1-based line of its name, <c>Class.Method</c>, and how many argument rows and assertions it has.</summary>
internal sealed record TestMethod(string File, int Line, string Name, int Rows, int Assertions);
