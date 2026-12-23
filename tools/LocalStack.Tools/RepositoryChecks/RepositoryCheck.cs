using LocalStack.Tools.RepositoryChecks.Snippets;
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
        var publishedTests = List("published-tests.txt");
        var release = await ReadReleaseAsync(root, PublishedTestsCheck.ReadTag(publishedTests), cancellationToken).ConfigureAwait(false);

        Finding[] findings =
        [
            .. Unparsed(files),
            .. FileSizeCheck.Find(files, List("file-size.txt")),
            .. TestInfrastructureCheck.Find(files, inventory, List("test-infrastructure.txt")),
            .. SuppressionLedgerCheck.Find(files, List("suppressions.txt")),
            .. CommentResidueCheck.Find(files, inventory),
            .. FeatureTableCheck.Find(Single(files, FeatureTableCheck.Path), inventory),
            .. SwitchedOffTestsCheck.Find(inventory),
            .. RuntimeTestsCheck.Find(Single(files, RuntimeTestsCheck.Path), inventory),
            .. PublishedTestsCheck.Find(release, inventory, publishedTests),
            .. PublishedTestsCheck.FindNewerRelease(publishedTests, (await ToolApp.GitAsync(root, "tag", "--list").ConfigureAwait(false)).Split('\n', StringSplitOptions.TrimEntries)),
            .. await FindInSnippetsAsync(root, files, cancellationToken).ConfigureAwait(false),
        ];
        foreach (var finding in findings)
        {
            await Console.Error.WriteLineAsync(finding.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await Console.Out.WriteLineAsync(
            $"Repository checks: {findings.Length} findings in {files.Count} files with {inventory.Tests.Count} tests.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return findings.Length == 0 ? 0 : 1;
    }

    private static async Task<IReadOnlyList<Finding>> FindInSnippetsAsync(string root, IReadOnlyList<RepositoryFile> files, CancellationToken cancellationToken)
    {
        var findings = new List<Finding>();
        var pages = files.Where(SnippetReader.Reads).Select(page => SnippetReader.Read(page, findings)).Where(static page => page.Count > 0).ToArray();
        if (pages.Length == 0)
        {
            throw new InvalidDataException("No C# example was found in the documentation; the snippet check would pass without compiling anything.");
        }

        var compiler = await SnippetCompiler.CreateAsync(root, cancellationToken).ConfigureAwait(false);
        findings.AddRange(pages.SelectMany(compiler.Find));
        return findings;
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

    /// <summary>The tests as the release has them.</summary>
    private static async Task<TestInventory> ReadReleaseAsync(string root, string tag, CancellationToken cancellationToken)
    {
        if (await ToolApp.GitAsync(root, "tag", "--list", tag).ConfigureAwait(false) != tag)
        {
            throw new InvalidDataException($"This clone has no tag {tag}, so the published tests cannot be compared. Run 'git fetch <remote> tag {tag}' with the remote of localstack-dotnet/dotnet-aspire-for-localstack.");
        }

        var files = new List<RepositoryFile>();
        var listing = await ToolApp.GitAsync(root, "ls-tree", "-r", "-z", "--name-only", tag, "--", "tests").ConfigureAwait(false);
        foreach (var path in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(static path => path.EndsWith(".cs", StringComparison.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            files.Add(new RepositoryFile(path, await ToolApp.GitAsync(root, "show", $"{tag}:{path}").ConfigureAwait(false)));
        }

        return new TestInventory(files);
    }

    private static RepositoryFile Single(IReadOnlyList<RepositoryFile> files, string path) =>
        files.SingleOrDefault(file => file.Path == path) ?? throw new FileNotFoundException($"{path} is missing; restore it.");
}
