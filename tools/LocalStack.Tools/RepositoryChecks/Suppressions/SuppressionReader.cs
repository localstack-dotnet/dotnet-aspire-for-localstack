using System.Text.Json;

namespace LocalStack.Tools.RepositoryChecks.Suppressions;

/// <summary>
/// Reads every suppression channel of the repository. A file that can suppress diagnostics in a way the ledger does
/// not read is refused instead of skipped.
/// </summary>
internal static class SuppressionReader
{
    private const string SlopwatchBaselinePath = ".slopwatch/baseline.json";

    internal static IEnumerable<Suppression> Read(IReadOnlyList<RepositoryFile> files) => files.SelectMany(Read);

    private static IEnumerable<Suppression> Read(RepositoryFile file) => file switch
    {
        { IsCSharp: true } => CSharpSuppressionReader.Read(file),
        _ when IsMSBuild(file) => MSBuildSuppressionReader.Read(file),
        _ when AnalyzerConfigFile.Is(file) => AnalyzerConfigFile.Parse(file).Suppressions(),
        _ when file.Path.StartsWith(".github/", StringComparison.Ordinal) && Path.GetExtension(file.Path) is ".yml" or ".yaml" => MSBuildSuppressionReader.CommandLines(file),
        { Path: SlopwatchBaselinePath } => SlopwatchBaseline(file),
        _ when (file.Path.StartsWith(".slopwatch/", StringComparison.Ordinal) && !file.Path.EndsWith(".example", StringComparison.Ordinal))
            || Path.GetExtension(file.Path).ToUpperInvariant() is ".GLOBALCONFIG" or ".RULESET" or ".RSP"
            || Path.GetFileName(file.Path).Equals("CompatibilitySuppressions.xml", StringComparison.OrdinalIgnoreCase) =>
            throw new InvalidDataException($"{file.Path}:1: Suppression ledger: this file can suppress diagnostics and the ledger does not read it. Remove it, or teach the ledger to read it."),
        _ => [],
    };

    private static bool IsMSBuild(RepositoryFile file) => Path.GetExtension(file.Path) is ".csproj" or ".props" or ".targets";

    /// <summary>Slopwatch matches a baseline entry by its hash, so pointing an entry at another place moves the ledger.</summary>
    private static List<Suppression> SlopwatchBaseline(RepositoryFile file)
    {
        using var document = JsonDocument.Parse(file.Text);
        return
        [
            .. document.RootElement.GetProperty("entries").EnumerateArray().Select(entry =>
            {
                var hash = entry.GetProperty("hash").GetString()!;
                var line = file.Text.AsSpan(0, file.Text.IndexOf(hash, StringComparison.Ordinal)).Count('\n') + 1;
                return new Suppression(SuppressionChannels.SlopwatchBaseline, file.Path, line, entry.GetProperty("filePath").GetString()!,
                    SuppressionLedgerCheck.NormalizeRule(entry.GetProperty("ruleId").GetString()!), hash);
            }),
        ];
    }
}
