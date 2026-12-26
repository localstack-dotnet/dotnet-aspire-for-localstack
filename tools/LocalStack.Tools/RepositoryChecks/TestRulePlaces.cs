using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>Finds the places in a test file that break one of the rules of <see cref="TestRulesCheck"/>.</summary>
internal static class TestRulePlaces
{
    /// <summary>An assertion about a collection that does not say whether the order counts.</summary>
    internal static IEnumerable<SyntaxNode> OrderBlind(SyntaxNode root) =>
        from call in Calls(root)
        where NameOf(call) == "IsEquivalentTo"
            && !call.ArgumentList.DescendantNodes().OfType<SimpleNameSyntax>().Any(static name => name.Identifier.ValueText == "CollectionOrdering")
        select NameNode(call);

    /// <summary>An assertion that a question about a collection is true or false, without a <c>Because</c>.</summary>
    internal static IEnumerable<SyntaxNode> OnlyTrueOrFalse(SyntaxNode root) =>
        from call in Calls(root)
        where call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Assert" }, Name.Identifier.ValueText: "That" }
            && call.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsTrue" or "IsFalse", Parent: InvocationExpressionSyntax { Parent: not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Because" } } }
            && call.ArgumentList.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(static question => NameOf(question)
                is "Any" or "All" or "SequenceEqual" or "SetEquals" or "ReferenceEquals" or "DeepEquals" or "TrueForAll" or "Contains" or "ContainsKey" || IsExistsOfCollection(question))
        select call;

    /// <summary>A wait or a limit that the real clock ends, and a measured time.</summary>
    internal static IEnumerable<SyntaxNode> RealClock(SyntaxNode root) =>
        root.DescendantNodes().Where(static node => !IsInHangGuard(node) && node switch
        {
            IdentifierNameSyntax { Identifier.ValueText: "Stopwatch" } => true,
            ObjectCreationExpressionSyntax { Type: IdentifierNameSyntax { Identifier.ValueText: "CancellationTokenSource" }, ArgumentList.Arguments.Count: 1 } => true,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CancelAfter" } } => true,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Delay", Expression: IdentifierNameSyntax { Identifier.ValueText: "Task" } } } wait => !IsEndlessOrControlled(wait),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Sleep", Expression: IdentifierNameSyntax { Identifier.ValueText: "Thread" } } } wait => !IsEndlessOrControlled(wait),
            _ => false,
        });

    /// <summary>A wait until <c>Timeout.Infinite</c>, or with a duration, a clock and a token. A clock without a token looks like a token, so it stays a finding.</summary>
    private static bool IsEndlessOrControlled(InvocationExpressionSyntax wait) => wait.ArgumentList.Arguments
        is { Count: 3 } or [{ Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Timeout" } } }, ..];

    /// <summary>Whether a file or a folder exists is a plain yes or no. Whether a collection has such an element is not.</summary>
    private static bool IsExistsOfCollection(InvocationExpressionSyntax question) =>
        NameOf(question) == "Exists" && question.Expression is MemberAccessExpressionSyntax { Expression: var owner }
            && ((owner as MemberAccessExpressionSyntax)?.Name ?? owner as SimpleNameSyntax)?.Identifier.ValueText is not ("File" or "Directory");

    private static bool IsInHangGuard(SyntaxNode node) => node.Ancestors().OfType<TypeDeclarationSyntax>().Any(static type => type.Identifier.ValueText == "HangGuard");

    private static IEnumerable<InvocationExpressionSyntax> Calls(SyntaxNode root) => root.DescendantNodes().OfType<InvocationExpressionSyntax>();

    private static string NameOf(InvocationExpressionSyntax call) => (NameNode(call) as SimpleNameSyntax)?.Identifier.ValueText ?? string.Empty;

    private static ExpressionSyntax NameNode(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name,
        MemberBindingExpressionSyntax binding => binding.Name,
        var expression => expression,
    };
}
