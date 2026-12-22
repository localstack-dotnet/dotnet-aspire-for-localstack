using LocalStack.Tools.RepositoryChecks.Suppressions;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>Runs every repository check over the files Git knows and prints all findings at once.</summary>
internal static class RepositoryCheck
{
    private const string Folder = "tools/LocalStack.Tools/RepositoryChecks/";

    internal static async Task<int> RunAsync(string root, CancellationToken cancellationToken)
    {
        var files = await ReadFilesAsync(root, cancellationToken).ConfigureAwait(false);
        var inventory = new TestInventory(files);
        CommittedList List(string name) => new(Folder + name, Single(files, Folder + name).Text);

        Finding[] findings =
        [
            .. Unparsed(files),
            .. FileSizeCheck.Find(files, List("file-size.txt")),
            .. TestInfrastructureCheck.Find(files, inventory, List("test-infrastructure.txt")),
            .. SuppressionLedgerCheck.Find(files, List("suppressions.txt")),
            .. CommentResidueCheck.Find(files, inventory, List("test-name-codes.txt")),
            .. FeatureTableCheck.Find(Single(files, FeatureTableCheck.Path), inventory),
            .. PublishedTestsCheck.Find(inventory, List("published-tests.txt")),
        ];
        foreach (var finding in findings)
        {
            await Console.Error.WriteLineAsync(finding.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await Console.Out.WriteLineAsync(
            $"Repository checks: {findings.Length} findings in {files.Count} files with {inventory.Tests.Count} tests.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return findings.Length == 0 ? 0 : 1;
    }

    /// <summary>A file this Roslyn cannot parse would lose tests and comments without a word.</summary>
    internal static IEnumerable<Finding> Unparsed(IReadOnlyList<RepositoryFile> files) =>
        from file in files
        where file.IsCSharp
        from error in file.Regions[0].Root.GetDiagnostics()
        where error.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error
        select new Finding(file.Path, error.Location.GetLineSpan().StartLinePosition.Line + 1,
            $"Parse: {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)} Fix the code, or update Microsoft.CodeAnalysis.CSharp when the SDK accepts it.");

    /// <summary>The tracked files and the new ones that are not ignored, as they are on disk.</summary>
    private static async Task<IReadOnlyList<RepositoryFile>> ReadFilesAsync(string root, CancellationToken cancellationToken)
    {
        var listing = await ToolApp.GitAsync(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard").ConfigureAwait(false);
        var files = new List<RepositoryFile>();
        foreach (var path in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var fullPath = Path.Combine(root, path);
            if (File.Exists(fullPath))
            {
                files.Add(new RepositoryFile(path, await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false)));
            }
        }

        return files;
    }

    private static RepositoryFile Single(IReadOnlyList<RepositoryFile> files, string path) =>
        files.SingleOrDefault(file => file.Path == path) ?? throw new FileNotFoundException($"{path} is missing; restore it.");
}
