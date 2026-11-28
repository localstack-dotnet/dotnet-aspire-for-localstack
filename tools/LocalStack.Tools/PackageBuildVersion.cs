using System.Globalization;

namespace LocalStack.Tools;

internal static class PackageBuildVersion
{
    internal static async Task<int> WriteAsync(
        string root, string gitRef, string defaultBranch, string runNumber, string output, CancellationToken cancellationToken)
    {
        if (!long.TryParse(runNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var run) || run <= 0)
        {
            throw new ArgumentException("A positive workflow run number is required.", nameof(runNumber));
        }

        var project = Path.Combine(root, "src", "Aspire.Hosting.LocalStack", "Aspire.Hosting.LocalStack.csproj");
        var prefix = await ToolApp.ReadProjectPropertyAsync(project, "VersionPrefix", cancellationToken).ConfigureAwait(false);
        var channel = GetChannel(gitRef, defaultBranch);
        await File.AppendAllLinesAsync(output, [$"version={prefix}-{channel}.{runNumber}", $"artifact_suffix={channel}-{runNumber}"],
            cancellationToken).ConfigureAwait(false);
        return 0;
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
