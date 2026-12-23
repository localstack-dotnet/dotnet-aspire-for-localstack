using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// The methods under <c>tests/</c> that check something, as <c>Class.Method</c>. The class of a test is the one that runs it.
/// A test in an inactive <c>#if</c> region or in an abstract class without heirs proves nothing and is left out.
/// </summary>
internal sealed class TestInventory
{
    private readonly HashSet<string> _names;
    private readonly ILookup<string, TestMethod> _helpers;
    private readonly ILookup<string, TestMethod> _hooks;

    internal TestInventory(IReadOnlyList<RepositoryFile> files)
    {
        var testFiles = files.Where(static file => file.IsCSharp && file.Path.StartsWith("tests/", StringComparison.Ordinal)).ToArray();
        var declarations =
            (from file in testFiles
             from method in file.Regions[0].Root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>()
             where method is MethodDeclarationSyntax or ConstructorDeclarationSyntax && method.Parent is TypeDeclarationSyntax
             select (File: file.Path, Method: method)).ToArray();
        var helpers = new TestHelpers([.. declarations.Select(static item => item.Method).OfType<MethodDeclarationSyntax>()]);
        var classes = new TestClasses(testFiles.SelectMany(static file => file.Regions[0].Root.DescendantNodes().OfType<TypeDeclarationSyntax>()));
        var methods =
            (from item in declarations
             from runner in classes.ThatRun(TestMethodReader.RoleOf(item.Method), (TypeDeclarationSyntax)item.Method.Parent!)
             select TestMethodReader.Read(item.File, item.Method, runner, helpers)).ToArray();
        _helpers = methods.Where(static method => method.Role == TestMethodRole.Helper).ToLookup(static method => method.Name, StringComparer.Ordinal);
        _hooks = methods.Where(static method => method.Role == TestMethodRole.Hook).ToLookup(static method => method.Name.Split('.')[0], StringComparer.Ordinal);
        Tests = [.. methods.Where(static method => method is { Role: TestMethodRole.Test, IsSwitchedOff: false })];
        SwitchedOff = [.. methods.Where(static method => method.IsSwitchedOff).DistinctBy(static method => (method.File, method.Line))];
        Checking = methods.Where(static method => !method.IsSwitchedOff && (method.Role == TestMethodRole.Test || method.Checks.Count > 0))
            .ToLookup(static method => method.Name, StringComparer.Ordinal);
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

    /// <summary>The tests that run and the helpers that assert for them, by name.</summary>
    internal ILookup<string, TestMethod> Checking { get; }

    internal bool Contains(string name) => _names.Contains(name);

    /// <summary>The methods with a name, the hooks around them, and every checking helper that these call.</summary>
    /// <param name="name">The name of the methods.</param>
    /// <param name="others">Hooks and helpers to leave out, with everything that only they reach.</param>
    internal IReadOnlyCollection<TestMethod> WithHelpers(string name, ILookup<string, TestMethod>? others = null)
    {
        var found = new HashSet<TestMethod>(ReferenceEqualityComparer.Instance);
        var hooks = Checking[name].Any(static method => method.Role == TestMethodRole.Test) ? _hooks[name.Split('.')[0]] : [];
        var open = new Queue<TestMethod>(Checking[name].Concat(hooks.Where(IsIncluded)));
        while (open.TryDequeue(out var method))
        {
            if (!found.Add(method))
            {
                continue;
            }

            foreach (var helper in method.Calls.SelectMany(call => _helpers[call]).Where(IsIncluded))
            {
                open.Enqueue(helper);
            }
        }

        return found;

        bool IsIncluded(TestMethod method) => others?.Contains(method.Name) != true;
    }
}

internal enum TestMethodRole
{
    Helper,
    Hook,
    Test,
}

/// <summary>A method under <c>tests/</c>.</summary>
/// <param name="File">The file it is in.</param>
/// <param name="Line">The 1-based line of its name.</param>
/// <param name="Name"><c>Class.Method</c>.</param>
/// <param name="Role">What it is for the test framework. A constructor is a hook.</param>
/// <param name="IsSwitchedOff">Whether it, or one of its argument rows, never runs.</param>
/// <param name="Checks">The text of each argument row and each assertion.</param>
/// <param name="Limits">The text of each statement and attribute that can end or skip the test without its checks.</param>
/// <param name="Calls">The helpers it calls that assert or skip, as <c>Class.Method</c>.</param>
internal sealed record TestMethod(string File, int Line, string Name, TestMethodRole Role, bool IsSwitchedOff,
    IReadOnlyList<string> Checks, IReadOnlyList<string> Limits, IReadOnlyList<string> Calls);
