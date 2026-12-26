using Aspire.Hosting.AWS.Lambda;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

internal sealed class LambdaWrappers(IEnumerable<IResource> resources, string tempPath)
{
    private readonly string _tempRoot = ResolveDirectory(new DirectoryInfo(tempPath));
    /// <summary>Aspire.Hosting.AWS rewrites these same metadata objects before building the wrappers.</summary>
    private readonly (IProjectMetadata Metadata, string Original)[] _projects =
    [
        .. resources.OfType<LambdaProjectResource>()
            .Select(resource => resource.Annotations.OfType<IProjectMetadata>().First())
            .Select(metadata => (metadata, metadata.ProjectPath)),
    ];

    internal void Delete()
    {
        foreach (var (metadata, original) in _projects)
        {
            var wrapper = metadata.ProjectPath;

            if (string.Equals(wrapper, original, StringComparison.Ordinal))
            {
                continue;
            }

            // Only accept the AWS wrapper shape: a GUID directory directly under the canonical
            // temp root and a project named after the original. Never enumerate ambient temp.
            if (!Path.IsPathFullyQualified(wrapper)
                || new FileInfo(wrapper).Directory is not { } directory
                || directory.Parent is not { } parent
                || !string.Equals(ResolveDirectory(parent), _tempRoot, PathComparison)
                || !Guid.TryParseExact(directory.Name, "D", out _)
                || !string.Equals(Path.GetFileName(wrapper), $"Wrapper{Path.GetFileName(original)}", StringComparison.Ordinal)
                || _projects.Any(project => IsUnderDirectory(project.Original, Path.Combine(_tempRoot, directory.Name)))
                || directory.LinkTarget is not null)
            {
                throw new InvalidOperationException($"Refusing to delete an unrecognized Lambda wrapper path: {wrapper}");
            }

            directory.Delete(recursive: true);
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsUnderDirectory(string path, string directory)
    {
        var original = new FileInfo(path);
        var relative = Path.GetRelativePath(directory, ResolveDirectory(original.Directory!));
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static string ResolveDirectory(DirectoryInfo directory)
    {
        // AWS resolves symlinked ancestors, e.g. /var -> /private/var on macOS.
        if (directory.Parent is not { } parent)
        {
            return directory.FullName;
        }

        var path = new DirectoryInfo(Path.Combine(ResolveDirectory(parent), directory.Name));
        return path.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path.FullName;
    }
}
