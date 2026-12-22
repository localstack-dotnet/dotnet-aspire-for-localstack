using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// The assertions of a method as text that two versions of a file can be compared by: every outermost call chain in which
/// a name begins with <c>Assert</c>, that verifies a substitute, or that calls a helper which asserts, behind the
/// conditions it stands under.
/// </summary>
internal static class AssertionReader
{
    internal static IEnumerable<string> Read(MethodDeclarationSyntax method, HashSet<string> helpers) =>
        method.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(call => IsOutermost(call) && Asserts(call, helpers))
            .Select(call => string.Concat(Conditions(call, method).Reverse()) + TextOf(call));

    /// <summary>The code without comments and layout. A line break inside a token is LF, so that every checkout gives the same text.</summary>
    internal static string TextOf(SyntaxNode node) =>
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

    private static bool Asserts(InvocationExpressionSyntax call, HashSet<string> helpers)
    {
        for (ExpressionSyntax? node = call; node is not null;)
        {
            var name = node switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => string.Empty,
            };
            if (name.StartsWith("Assert", StringComparison.Ordinal) || name is "Received" or "DidNotReceive" || helpers.Contains(name))
            {
                return true;
            }

            node = node switch
            {
                InvocationExpressionSyntax inner => inner.Expression,
                MemberAccessExpressionSyntax member => member.Expression,
                _ => null,
            };
        }

        return false;
    }

    /// <summary>The conditions around a node, the innermost first. An assertion that moves under one checks less.</summary>
    private static IEnumerable<string> Conditions(SyntaxNode node, MethodDeclarationSyntax method)
    {
        for (var child = node; child != method && child.Parent is { } parent; child = parent)
        {
            switch (parent)
            {
                case IfStatementSyntax branch when child == branch.Statement:
                    yield return $"if ({TextOf(branch.Condition)}) ";
                    break;
                case ElseClauseSyntax { Parent: IfStatementSyntax branch }:
                    yield return $"else ({TextOf(branch.Condition)}) ";
                    break;
                case SwitchSectionSyntax { Parent: SwitchStatementSyntax choice } section when child is StatementSyntax:
                    yield return $"{string.Join(' ', section.Labels.Select(TextOf))} of ({TextOf(choice.Expression)}) ";
                    break;
            }
        }
    }
}
