using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>The methods under <c>tests/</c> that assert or skip for a test, found by the way a call names them.</summary>
internal sealed class TestHelpers(IEnumerable<MethodDeclarationSyntax> methods)
{
    internal static TestHelpers None { get; } = new([]);

    private readonly ILookup<string, MethodDeclarationSyntax> _byName = methods.ToLookup(static method => method.Identifier.ValueText, StringComparer.Ordinal);

    /// <summary>
    /// The full names of the helpers that a call can reach: through its class, through an object, or, without either, in the
    /// caller's class first. A product method with the same name on another class is none.
    /// </summary>
    internal IEnumerable<string> Resolve(InvocationExpressionSyntax call, string callerType)
    {
        if (call.Expression is SimpleNameSyntax simple)
        {
            var own = _byName[simple.Identifier.ValueText].Where(method => TypeOf(method) == callerType).ToArray();
            return (own.Length > 0 ? own : _byName[simple.Identifier.ValueText].Where(static method => !IsInstanceCall(method))).Select(NameOf);
        }

        if (call.Expression is not MemberAccessExpressionSyntax member)
        {
            return [];
        }

        var candidates = _byName[member.Name.Identifier.ValueText].ToArray();
        var receiver = LastNameOf(member.Expression);
        var named = candidates.Where(method => TypeOf(method) == receiver).ToArray();
        return (named.Length > 0 ? named : candidates.Where(IsInstanceCall)).Select(NameOf);
    }

    internal static string TypeOf(MethodDeclarationSyntax method) => ((TypeDeclarationSyntax)method.Parent!).Identifier.ValueText;

    internal static string NameOf(MethodDeclarationSyntax method) => $"{TypeOf(method)}.{method.Identifier.ValueText}";

    /// <summary>The last name of a plain name or path, as <c>Skip</c> in <c>TUnit.Core.Skip</c>. A call has none.</summary>
    internal static string? LastNameOf(ExpressionSyntax expression) => expression switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        _ => null,
    };

    private static bool IsInstanceCall(MethodDeclarationSyntax method) =>
        !method.Modifiers.Any(SyntaxKind.StaticKeyword) || method.ParameterList.Parameters.Take(1).Any(static parameter => parameter.Modifiers.Any(SyntaxKind.ThisKeyword));
}
