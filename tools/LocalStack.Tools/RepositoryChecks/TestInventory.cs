using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// The tests under <c>tests/</c>, as <c>Class.Method</c>. The class of a test is the one that runs it.
/// A test in an inactive <c>#if</c> region or in an abstract class without heirs proves nothing and is left out.
/// </summary>
internal sealed class TestInventory
{
    private readonly HashSet<string> _names;

    internal TestInventory(IReadOnlyList<RepositoryFile> files)
    {
        var testFiles = files.Where(static file => file.IsCSharp && file.Path.StartsWith("tests/", StringComparison.Ordinal)).ToArray();
        var classes = new TestClasses(testFiles.SelectMany(static file => file.Regions[0].Root.DescendantNodes().OfType<TypeDeclarationSyntax>()));
        var methods =
            (from file in testFiles
             from method in file.Regions[0].Root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>()
             where method is MethodDeclarationSyntax or ConstructorDeclarationSyntax && method.Parent is TypeDeclarationSyntax
             let declaring = (TypeDeclarationSyntax)method.Parent!
             from runner in TestMethodReader.IsTest(method) ? classes.ThatRunTestsOf(declaring) : [declaring]
             select TestMethodReader.Read(file.Path, method, runner)).ToArray();
        Tests = [.. methods.Where(static method => method is { IsTest: true, IsSwitchedOff: false })];
        SwitchedOff = [.. methods.Where(static method => method.IsSwitchedOff).DistinctBy(static method => (method.File, method.Line))];
        _names = Tests.Select(static test => test.Name).ToHashSet(StringComparer.Ordinal);

        if (_names.Count == 0)
        {
            throw new InvalidDataException("No [Test] method was found under tests/; the repository checks would pass without checking anything.");
        }
    }

    /// <summary>Every test that a normal run executes.</summary>
    internal IReadOnlyList<TestMethod> Tests { get; }

    /// <summary>Every test marked <c>[Skip]</c> or <c>[Explicit]</c>, and every method that skips without a condition.</summary>
    internal IReadOnlyList<TestMethod> SwitchedOff { get; }

    internal bool Contains(string name) => _names.Contains(name);
}

/// <summary>A method under <c>tests/</c>.</summary>
/// <param name="File">The file it is in.</param>
/// <param name="Line">The 1-based line of its name.</param>
/// <param name="Name"><c>Class.Method</c>.</param>
/// <param name="IsTest">Whether it is a test. Another method can still skip the tests that run it.</param>
/// <param name="IsSwitchedOff">Whether it, or one of its argument rows, never runs.</param>
internal sealed record TestMethod(string File, int Line, string Name, bool IsTest, bool IsSwitchedOff);
