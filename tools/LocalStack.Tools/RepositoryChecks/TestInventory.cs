using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Every test that a normal run executes, as <c>Class.Method</c>. A test in an inactive <c>#if</c> region, or one
/// marked <c>[Skip]</c> or <c>[Explicit]</c>, proves nothing and is left out.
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
        where !method.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().Any(static member => Has(member, "Skip") || Has(member, "Explicit"))
        select new TestMethod(file.Path, RepositoryFile.LineOf(method.Identifier), $"{type.Identifier.ValueText}.{method.Identifier.ValueText}");

    private static bool Has(MemberDeclarationSyntax member, string attribute) =>
        member.AttributeLists.SelectMany(static list => list.Attributes).Any(candidate => candidate.Name.ToString() == attribute);
}

/// <summary>A test's file, the 1-based line of its name, and <c>Class.Method</c>.</summary>
internal sealed record TestMethod(string File, int Line, string Name);
