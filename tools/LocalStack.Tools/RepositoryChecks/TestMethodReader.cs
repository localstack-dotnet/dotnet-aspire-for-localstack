using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Reads what a method checks, and what can end it without its checks, as text that two versions of a file can be compared by. An assertion is
/// an outermost call chain in which a name begins with <c>Assert</c>, that verifies a substitute, or that calls a helper
/// which asserts. Its text starts with the conditions it stands under.
/// </summary>
internal static class TestMethodReader
{
    private const string Skip = "Skip";

    /// <summary>Reads a method as a member of the class that runs it, which can be an heir of the class that declares it.</summary>
    internal static TestMethod Read(string file, BaseMethodDeclarationSyntax method, TypeDeclarationSyntax runner, TestHelpers helpers)
    {
        var skips = Calls(method).Where(IsSkip).ToArray();
        var assertions = Assertions(method, helpers).ToArray();
        var role = RoleOf(method);
        var isSwitchedOff = skips.Any(call => IsUnconditional(call, method))
            || (role == TestMethodRole.Test && (HasAround(method, runner, Skip) || HasAround(method, runner, "Explicit") || Rows(method).Any(SkipsRow)));
        return new TestMethod(file, RepositoryFile.LineOf(TestHelpers.IdentifierOf(method)), $"{runner.Identifier.ValueText}.{TestHelpers.IdentifierOf(method).ValueText}", role, isSwitchedOff,
            [.. Rows(method).Select(TextOf), .. assertions.Select(call => WithConditions(call, method))],
            [
                .. skips.Concat<SyntaxNode>(role == TestMethodRole.Hook ? [] : EarlyReturns(method, assertions)).Select(node => WithConditions(node, method)),
                .. role == TestMethodRole.Test ? LimitingAttributes(method, runner).Select(TextOf) : [],
            ],
            [.. Calls(method).SelectMany(call => helpers.Resolve(call, TestHelpers.TypeOf(method))).Distinct(StringComparer.Ordinal)]);
    }

    internal static TestMethodRole RoleOf(BaseMethodDeclarationSyntax method)
    {
        if (IsTest(method))
        {
            return TestMethodRole.Test;
        }

        return method is ConstructorDeclarationSyntax || Has(method, "Before") ? TestMethodRole.Hook : TestMethodRole.Helper;
    }

    internal static bool IsTest(BaseMethodDeclarationSyntax method) => Has(method, "Test");

    /// <summary>Whether a method asserts or skips without the help of another one.</summary>
    internal static bool ChecksItself(BaseMethodDeclarationSyntax method) => Calls(method).Any(static call => IsSkip(call) || Asserts(call));

    internal static IEnumerable<InvocationExpressionSyntax> Calls(BaseMethodDeclarationSyntax method) => method.DescendantNodes().OfType<InvocationExpressionSyntax>();

    private static IEnumerable<InvocationExpressionSyntax> Assertions(BaseMethodDeclarationSyntax method, TestHelpers helpers) =>
        Calls(method).Where(call => IsOutermost(call)
            && (Asserts(call) || CallsIn(call).Any(inner => helpers.Resolve(inner, TestHelpers.TypeOf(method)).Any())));

    private static bool Asserts(InvocationExpressionSyntax call) =>
        NamesIn(call).Any(static name => name.StartsWith("Assert", StringComparison.Ordinal) || name is "Received" or "DidNotReceive");

    private static bool IsSkip(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax member && TestHelpers.LastNameOf(member.Expression) == Skip;

    /// <summary>A <c>return</c> before an assertion ends a test like a skip, and the test even counts as passed.</summary>
    private static IEnumerable<ReturnStatementSyntax> EarlyReturns(BaseMethodDeclarationSyntax method, InvocationExpressionSyntax[] assertions) =>
        method.DescendantNodes(static node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<ReturnStatementSyntax>()
            .Where(statement => statement.Expression is null && assertions.Any(call => call.SpanStart > statement.SpanStart));

    /// <summary>The attributes that bring the data of a test.</summary>
    private static IEnumerable<AttributeSyntax> Rows(BaseMethodDeclarationSyntax method) =>
        Attributes(method).Where(static attribute => NameOf(attribute) is "Arguments" or "MethodDataSource");

    private static bool SkipsRow(AttributeSyntax row) =>
        row.ArgumentList?.Arguments.Any(static argument => argument.NameEquals?.Name.Identifier.ValueText == Skip) == true;

    /// <summary>The attributes, also those of the class, that let a test run on some systems only.</summary>
    private static IEnumerable<AttributeSyntax> LimitingAttributes(BaseMethodDeclarationSyntax method, TypeDeclarationSyntax runner) =>
        Around(method, runner).SelectMany(Attributes).Where(static attribute => NameOf(attribute) is "RunOn" or "ExcludeOn");

    /// <summary><c>Skip.When</c> and <c>Skip.Unless</c> bring their condition with them.</summary>
    private static bool IsUnconditional(InvocationExpressionSyntax skip, BaseMethodDeclarationSyntax method) =>
        NamesIn(skip).First() is not ("When" or "Unless") && !Conditions(skip, method).Any();

    /// <summary>The code without comments and layout. A line break inside a token is LF, so that every checkout gives the same text.</summary>
    private static string TextOf(SyntaxNode node) =>
        string.Join(' ', node.DescendantTokens().Select(static token => token.Text.Replace("\r\n", "\n", StringComparison.Ordinal)));

    private static bool IsOutermost(InvocationExpressionSyntax call)
    {
        SyntaxNode node = call;
        while (node.Parent is MemberAccessExpressionSyntax)
        {
            node = node.Parent;
        }

        return node == call || node.Parent is not InvocationExpressionSyntax;
    }

    /// <summary>The names in a call chain, the last one first.</summary>
    private static IEnumerable<string> NamesIn(InvocationExpressionSyntax call) => ChainOf(call).Select(TestHelpers.LastNameOf).OfType<string>();

    private static IEnumerable<InvocationExpressionSyntax> CallsIn(InvocationExpressionSyntax call) => ChainOf(call).OfType<InvocationExpressionSyntax>();

    private static IEnumerable<ExpressionSyntax> ChainOf(InvocationExpressionSyntax call)
    {
        for (ExpressionSyntax? node = call; node is not null;)
        {
            yield return node;
            node = node switch
            {
                InvocationExpressionSyntax inner => inner.Expression,
                MemberAccessExpressionSyntax member => member.Expression,
                _ => null,
            };
        }
    }

    private static string WithConditions(SyntaxNode node, BaseMethodDeclarationSyntax method) => string.Concat(Conditions(node, method).Reverse()) + TextOf(node);

    /// <summary>The conditions around a node, the innermost first. An assertion that moves under one checks less.</summary>
    private static IEnumerable<string> Conditions(SyntaxNode node, BaseMethodDeclarationSyntax method)
    {
        for (var child = node; child != method && child.Parent is { } parent; child = parent)
        {
            if (parent is IfStatementSyntax branch && child == branch.Statement)
            {
                yield return $"if ({TextOf(branch.Condition)}) ";
            }
            else if (parent is ElseClauseSyntax { Parent: IfStatementSyntax other })
            {
                yield return $"else ({TextOf(other.Condition)}) ";
            }
        }
    }

    private static IEnumerable<AttributeSyntax> Attributes(MemberDeclarationSyntax member) => member.AttributeLists.SelectMany(static list => list.Attributes);

    internal static bool Has(MemberDeclarationSyntax member, string attribute) => Attributes(member).Any(candidate => NameOf(candidate) == attribute);

    private static bool HasAround(BaseMethodDeclarationSyntax method, TypeDeclarationSyntax runner, string attribute) =>
        Around(method, runner).Any(member => Has(member, attribute));

    private static IEnumerable<MemberDeclarationSyntax> Around(BaseMethodDeclarationSyntax method, TypeDeclarationSyntax runner) =>
        method.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().Union([runner]);

    /// <summary>The simple name of an attribute, however the source spells it.</summary>
    private static string NameOf(AttributeSyntax attribute)
    {
        var name = attribute.Name.ToString().Split('<')[0].Split('.')[^1];
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }
}
