using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// The methods under <c>tests/</c> that assert or skip for a test, itself or through a method that they call, found by the
/// way a call names them.
/// </summary>
internal sealed class TestHelpers
{
    private readonly ILookup<string, MethodDeclarationSyntax> _byName;
    private readonly HashSet<MethodDeclarationSyntax> _checking;

    internal TestHelpers(IReadOnlyList<MethodDeclarationSyntax> methods)
    {
        _byName = methods.ToLookup(static method => method.Identifier.ValueText, StringComparer.Ordinal);
        _checking = [.. methods.Where(static method => !TestMethodReader.IsTest(method) && TestMethodReader.ChecksItself(method))];
        var callers = methods.Where(static method => !TestMethodReader.IsTest(method))
            .SelectMany(caller => TestMethodReader.Calls(caller).SelectMany(call => Reach(call, TypeOf(caller))).Select(callee => (Caller: caller, Callee: callee)))
            .ToLookup(static edge => edge.Callee, static edge => edge.Caller);
        var open = new Queue<MethodDeclarationSyntax>(_checking);
        while (open.TryDequeue(out var callee))
        {
            foreach (var caller in callers[callee].Where(_checking.Add))
            {
                open.Enqueue(caller);
            }
        }
    }

    /// <summary>The full names of the helpers that a call can reach.</summary>
    internal IEnumerable<string> Resolve(InvocationExpressionSyntax call, string callerType) => Reach(call, callerType).Where(_checking.Contains).Select(NameOf);

    /// <summary>
    /// The methods that a call can reach: through its class, through an object, or, without either, in the caller's class. Only
    /// when that class has none can a <c>using static</c> bring one in.
    /// </summary>
    private IEnumerable<MethodDeclarationSyntax> Reach(InvocationExpressionSyntax call, string callerType)
    {
        if (call.Expression is SimpleNameSyntax simple)
        {
            var visible = Visible(simple, call);
            var own = visible.Where(method => TypeOf(method) == callerType).ToArray();
            return own.Length > 0 ? own : visible.Where(static method => !IsInstanceCall(method));
        }

        if (call.Expression is not MemberAccessExpressionSyntax member)
        {
            return [];
        }

        var candidates = Visible(member.Name, call);
        var receiver = LastNameOf(member.Expression);
        var named = candidates.Where(method => TypeOf(method) == receiver).ToArray();
        return named.Length > 0 ? named : candidates.Where(IsInstanceCall);
    }

    internal static string TypeOf(BaseMethodDeclarationSyntax method) => ((TypeDeclarationSyntax)method.Parent!).Identifier.ValueText;

    internal static string NameOf(BaseMethodDeclarationSyntax method) => $"{TypeOf(method)}.{IdentifierOf(method).ValueText}";

    internal static SyntaxToken IdentifierOf(BaseMethodDeclarationSyntax method) =>
        method is ConstructorDeclarationSyntax constructor ? constructor.Identifier : ((MethodDeclarationSyntax)method).Identifier;

    /// <summary>The methods of a name without the private ones, and the ones in a private type, that the call stands outside of.</summary>
    private MethodDeclarationSyntax[] Visible(SimpleNameSyntax name, InvocationExpressionSyntax call)
    {
        var scopes = call.Ancestors().OfType<TypeDeclarationSyntax>().Select(static type => type.Identifier.ValueText).ToArray();
        return [.. _byName[name.Identifier.ValueText].Where(method => method.AncestorsAndSelf().OfType<MemberDeclarationSyntax>()
            .Where(IsPrivate).All(member => scopes.Contains(((TypeDeclarationSyntax)member.Parent!).Identifier.ValueText, StringComparer.Ordinal)))];
    }

    /// <summary>A member of a class or struct is private unless it says otherwise.</summary>
    private static bool IsPrivate(MemberDeclarationSyntax member) => member.Parent is TypeDeclarationSyntax and not InterfaceDeclarationSyntax
        && !member.Modifiers.Any(static modifier => modifier.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword);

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
