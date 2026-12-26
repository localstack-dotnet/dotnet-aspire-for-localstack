namespace LocalStack.Tools;

/// <summary>A package of this repository, and what its archive must contain.</summary>
/// <param name="Name">The name of its cloud, which selects it on the command line.</param>
/// <param name="Project">The project that packs it.</param>
/// <param name="Library">The assembly that every target framework folder holds.</param>
/// <param name="Dependencies">The complete set of package IDs that every dependency group declares.</param>
/// <param name="Tags">Search tags that must be present.</param>
/// <param name="IsPreview">The package has no stable version yet, so <c>pack</c> refuses one.</param>
internal sealed record PackageContract(string Name, string Project, string Library, IReadOnlyList<string> Dependencies, IReadOnlyList<string> Tags, bool IsPreview);
