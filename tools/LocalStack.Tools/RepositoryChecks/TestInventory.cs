using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// The methods under <c>tests/</c> that check something, as <c>Class.Method</c>. A test in an inactive <c>#if</c> region
/// proves nothing and is left out.
/// </summary>
internal sealed class TestInventory
{
    private readonly HashSet<string> _names;

    internal TestInventory(IReadOnlyList<RepositoryFile> files)
    {
        var declarations =
            (from file in files
             where file.IsCSharp && file.Path.StartsWith("tests/", StringComparison.Ordinal)
             from method in file.Regions[0].Root.DescendantNodes().OfType<MethodDeclarationSyntax>()
             where method.Parent is TypeDeclarationSyntax
             select (File: file.Path, Method: method, Role: RoleOf(method))).ToArray();
        var helpers = declarations.Where(static item => item.Role == TestMethodRole.Helper && AssertionReader.Read(item.Method, [with(StringComparer.Ordinal)]).Any())
            .Select(static item => item.Method.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        var methods = declarations.Select(item => Read(item.File, item.Method, item.Role, helpers))
            .Where(static method => method.Role != TestMethodRole.Helper || method.Checks.Count > 0).ToArray();
        Tests = [.. methods.Where(static method => method.Role == TestMethodRole.Test)];
        SwitchedOff = [.. methods.Where(static method => method.Role == TestMethodRole.SwitchedOffTest)];
        Checking = methods.Where(static method => method.Role != TestMethodRole.SwitchedOffTest).ToLookup(static method => method.Name, StringComparer.Ordinal);
        _names = Tests.Select(static test => test.Name).ToHashSet(StringComparer.Ordinal);
        if (_names.Count == 0)
        {
            throw new InvalidDataException("No [Test] method was found under tests/; the repository checks would pass without checking anything.");
        }
    }

    /// <summary>Every test that a normal run executes.</summary>
    internal IReadOnlyList<TestMethod> Tests { get; }

    /// <summary>Every test marked <c>[Skip]</c> or <c>[Explicit]</c>, and every one that skips itself without a condition.</summary>
    internal IReadOnlyList<TestMethod> SwitchedOff { get; }

    /// <summary>The tests that run and the helpers that assert for them, by name.</summary>
    internal ILookup<string, TestMethod> Checking { get; }

    internal bool Contains(string name) => _names.Contains(name);

    private static TestMethod Read(string file, MethodDeclarationSyntax method, TestMethodRole role, HashSet<string> helpers) =>
        new(file, RepositoryFile.LineOf(method.Identifier), $"{((TypeDeclarationSyntax)method.Parent!).Identifier.ValueText}.{method.Identifier.ValueText}", role,
            [.. Rows(method), .. AssertionReader.Read(method, helpers)]);

    private static TestMethodRole RoleOf(MethodDeclarationSyntax method)
    {
        if (!Has(method, "Test"))
        {
            return TestMethodRole.Helper;
        }

        var switchedOff = method.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().Any(static member => Has(member, "Skip") || Has(member, "Explicit")) || SkipsItself(method);
        return switchedOff ? TestMethodRole.SwitchedOffTest : TestMethodRole.Test;
    }

    /// <summary>A skip under a condition, such as the operating system, still runs somewhere.</summary>
    private static bool SkipsItself(MethodDeclarationSyntax method) =>
        method.Body is { } body && body.Statements.OfType<ExpressionStatementSyntax>().Any(static statement =>
            statement.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: var target } } && target.ToString().Split('.')[^1] == "Skip");

    /// <summary>The attributes that bring the data of a test.</summary>
    private static IEnumerable<string> Rows(MethodDeclarationSyntax method) =>
        method.AttributeLists.SelectMany(static list => list.Attributes).Where(static attribute => NameOf(attribute) is "Arguments" or "MethodDataSource").Select(AssertionReader.TextOf);

    private static bool Has(MemberDeclarationSyntax member, string attribute) =>
        member.AttributeLists.SelectMany(static list => list.Attributes).Any(candidate => NameOf(candidate) == attribute);

    /// <summary>The simple name of an attribute, however the source spells it.</summary>
    private static string NameOf(AttributeSyntax attribute)
    {
        var name = attribute.Name.ToString().Split('<')[0].Split('.')[^1];
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }
}

internal enum TestMethodRole
{
    Helper,
    Test,
    SwitchedOffTest,
}

/// <summary>
/// A method's file, the 1-based line of its name, <c>Class.Method</c>, and what it checks: the text of each argument row
/// and each assertion.
/// </summary>
internal sealed record TestMethod(string File, int Line, string Name, TestMethodRole Role, IReadOnlyList<string> Checks);
