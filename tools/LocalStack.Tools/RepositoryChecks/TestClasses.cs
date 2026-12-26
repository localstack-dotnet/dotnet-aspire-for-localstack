using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>
/// Finds the classes that run the tests of a class: itself and its heirs. An heir needs <c>[InheritsTests]</c>, and an abstract class runs none.
/// </summary>
internal sealed class TestClasses(IEnumerable<TypeDeclarationSyntax> types)
{
    private readonly ILookup<string, TypeDeclarationSyntax> _heirs =
        types.SelectMany(static type => (type.BaseList?.Types ?? []).Select(parent => (Parent: SimpleNameOf(parent.Type), Heir: type)))
            .ToLookup(static pair => pair.Parent, static pair => pair.Heir, StringComparer.Ordinal);

    internal IEnumerable<TypeDeclarationSyntax> ThatRunTestsOf(TypeDeclarationSyntax declaring) =>
        WithHeirs(declaring).Where(type => !type.Modifiers.Any(SyntaxKind.AbstractKeyword) && (type == declaring || TestMethodReader.Has(type, "InheritsTests")));

    private HashSet<TypeDeclarationSyntax> WithHeirs(TypeDeclarationSyntax declaring)
    {
        var found = new HashSet<TypeDeclarationSyntax>();
        var open = new Queue<TypeDeclarationSyntax>([declaring]);
        while (open.TryDequeue(out var type))
        {
            if (!found.Add(type))
            {
                continue;
            }

            foreach (var heir in _heirs[type.Identifier.ValueText])
            {
                open.Enqueue(heir);
            }
        }

        return found;
    }

    private static string SimpleNameOf(TypeSyntax type) => type.ToString().Split('<')[0].Split('.')[^1];
}
