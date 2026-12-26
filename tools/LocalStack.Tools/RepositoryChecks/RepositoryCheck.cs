using System.Globalization;
using System.IO.Abstractions;
using LocalStack.Tools.RepositoryChecks.Snippets;
using LocalStack.Tools.RepositoryChecks.Suppressions;
using Microsoft.CodeAnalysis;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>Runs every repository check over the files Git knows and prints all findings at once.</summary>
internal sealed class RepositoryCheck(IFileSystem fileSystem)
{
    private const string Folder = "tools/LocalStack.Tools/RepositoryChecks/";

    internal async Task<int> RunAsync(string root, CancellationToken cancellationToken)
    {
        var files = await ReadFilesAsync(root, cancellationToken).ConfigureAwait(false);
        var inventory = new TestInventory(files);
        CommittedList List(string name) => new(Folder + name, Single(files, Folder + name).Text);

        var inSnippets = await FindInSnippetsAsync(root, files, cancellationToken).ConfigureAwait(false);
        Finding[] findings =
        [
            .. Unparsed(files),
            .. FileSizeCheck.Find(files, List("file-size.txt")),
            .. TestInfrastructureCheck.Find(files, inventory, List("test-infrastructure.txt")),
            .. SuppressionLedgerCheck.Find(files, List("suppressions.txt")),
            .. CommentResidueCheck.Find(files, inventory),
            .. FeatureTableCheck.Find(Single(files, FeatureTableCheck.Path), inventory),
            .. SwitchedOffTestsCheck.Find(inventory),
            .. TestRulesCheck.Find(files, List("test-rules.txt")),
            .. RuntimeTestsCheck.Find(Single(files, RuntimeTestsCheck.Path), inventory),
            .. inSnippets,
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
        where error.Severity == DiagnosticSeverity.Error
        select new Finding(file.Path, error.Location.GetLineSpan().StartLinePosition.Line + 1,
            $"Parse: {error.GetMessage(CultureInfo.InvariantCulture)} Fix the code, or update Microsoft.CodeAnalysis.CSharp when the SDK accepts it.");

    /// <summary>The tracked files and the new ones that are not ignored, as they are on disk.</summary>
    private async Task<IReadOnlyList<RepositoryFile>> ReadFilesAsync(string root, CancellationToken cancellationToken)
    {
        var listing = await ToolApp.GitAsync(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard").ConfigureAwait(false);
        var files = new List<RepositoryFile>();
        foreach (var path in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var fullPath = Path.Combine(root, path);

            if (fileSystem.File.Exists(fullPath))
            {
                var text = await fileSystem.File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);
                files.Add(new RepositoryFile(path, text));
            }
        }

        return files;
    }

    private static RepositoryFile Single(IReadOnlyList<RepositoryFile> files, string path) =>
        files.SingleOrDefault(file => file.Path == path) ?? throw new FileNotFoundException($"{path} is missing; restore it.");
}
