using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>Reads what a method is for the test framework, and whether something switches it off.</summary>
internal static class TestMethodReader
{
    private const string Skip = "Skip";

    /// <summary>Reads a method as a member of the class that runs it, which can be an heir of the class that declares it.</summary>
    internal static TestMethod Read(string file, BaseMethodDeclarationSyntax method, TypeDeclarationSyntax runner)
    {
        var identifier = method is ConstructorDeclarationSyntax constructor ? constructor.Identifier : ((MethodDeclarationSyntax)method).Identifier;
        var role = RoleOf(method);
        var isSwitchedOff = method.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call => SkipsAlways(call, method))
            || (role == TestMethodRole.Test && (HasAround(method, runner, Skip) || HasAround(method, runner, "Explicit") || Attributes(method).Any(SkipsRow)));
        return new TestMethod(file, RepositoryFile.LineOf(identifier), $"{runner.Identifier.ValueText}.{identifier.ValueText}", role, isSwitchedOff);
    }

    internal static TestMethodRole RoleOf(BaseMethodDeclarationSyntax method)
    {
        if (Has(method, "Test"))
        {
            return TestMethodRole.Test;
        }

        return method is ConstructorDeclarationSyntax || Has(method, "Before") ? TestMethodRole.Hook : TestMethodRole.Helper;
    }

    internal static bool Has(MemberDeclarationSyntax member, string attribute) => Attributes(member).Any(candidate => NameOf(candidate) == attribute);

    /// <summary><c>Skip.When</c> and <c>Skip.Unless</c> bring their condition with them. Another call of <c>Skip</c> needs one around it.</summary>
    private static bool SkipsAlways(InvocationExpressionSyntax call, BaseMethodDeclarationSyntax method) =>
        call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: not ("When" or "Unless") } member
        && LastNameOf(member.Expression) == Skip
        && !call.Ancestors().TakeWhile(ancestor => ancestor != method).Any(IsBranch);

    /// <summary>Whether a node runs only under the condition of an <c>if</c>.</summary>
    private static bool IsBranch(SyntaxNode node) => node is ElseClauseSyntax || (node.Parent is IfStatementSyntax branch && branch.Statement == node);

    /// <summary>The last name of a plain name or path, as <c>Skip</c> in <c>TUnit.Core.Skip</c>. A call has none.</summary>
    private static string? LastNameOf(ExpressionSyntax expression) => expression switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        _ => null,
    };

    private static bool SkipsRow(AttributeSyntax attribute) =>
        NameOf(attribute) is "Arguments" or "MethodDataSource"
        && attribute.ArgumentList?.Arguments.Any(static argument => argument.NameEquals?.Name.Identifier.ValueText == Skip) == true;

    private static bool HasAround(BaseMethodDeclarationSyntax method, TypeDeclarationSyntax runner, string attribute) =>
        method.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().Union([runner]).Any(member => Has(member, attribute));

    private static IEnumerable<AttributeSyntax> Attributes(MemberDeclarationSyntax member) => member.AttributeLists.SelectMany(static list => list.Attributes);

    /// <summary>The simple name of an attribute, however the source spells it.</summary>
    private static string NameOf(AttributeSyntax attribute)
    {
        var name = attribute.Name.ToString().Split('<')[0].Split('.')[^1];
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }
}
