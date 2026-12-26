using System.Globalization;
using System.IO.Abstractions;

namespace LocalStack.Tools;

internal sealed class PackageBuildVersion(IFileSystem fileSystem)
{
    internal async Task<int> WriteAsync(
        string root, string gitRef, string defaultBranch, string runNumber, string output, CancellationToken cancellationToken)
    {
        RequirePositive(runNumber);

        var prefixes = await Task.WhenAll(PackageVerification.All.Select(package =>
            ToolApp.ReadProjectPropertyAsync(Path.Combine(root, package.Project), "VersionPrefix", cancellationToken))).ConfigureAwait(false);

        if (prefixes.Distinct(StringComparer.Ordinal).ToArray() is not [var prefix])
        {
            throw new InvalidDataException($"The packages get one version, but their projects have different values of VersionPrefix: {string.Join(", ", prefixes)}.");
        }

        var channel = GetChannel(gitRef, defaultBranch);
        await fileSystem.File.AppendAllLinesAsync(output, [$"version={prefix}-{channel}.{runNumber}", $"artifact_suffix={channel}-{runNumber}"],
            cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static void RequirePositive(string runNumber)
    {
        if (!long.TryParse(runNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var run) || run <= 0)
        {
            throw new ArgumentException("A positive workflow run number is required.", nameof(runNumber));
        }
    }

    private static string GetChannel(string gitRef, string defaultBranch)
    {
        const string heads = "refs/heads/";
        const string tags = "refs/tags/";

        if (gitRef.StartsWith(heads + "release/", StringComparison.Ordinal))
        {
            return "preview";
        }

        if (string.Equals(gitRef, heads + defaultBranch, StringComparison.Ordinal))
        {
            return "ci";
        }

        if (!gitRef.StartsWith(heads, StringComparison.Ordinal) && !gitRef.StartsWith(tags, StringComparison.Ordinal))
        {
            throw new ArgumentException("Expected a branch or tag ref.", nameof(gitRef));
        }

        var name = gitRef.StartsWith(heads, StringComparison.Ordinal) ? gitRef[heads.Length..] : gitRef[tags.Length..];
        return string.Concat(name.Select(character => char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-'));
    }
}
