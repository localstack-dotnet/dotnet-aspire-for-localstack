using System.Text.RegularExpressions;

namespace LocalStack.Tools.RepositoryChecks.Suppressions;

/// <summary>
/// An <c>.editorconfig</c>, or the <c>.globalconfig</c> of the repository, read the way Roslyn reads it. Every entry that can lower a diagnostic is a
/// suppression: a severity of none, silent, refactoring or suggestion, or the default of the rule, a code-style option with such a suffix,
/// generated code, Roslynator switched off, and every rule option, because a looser threshold lowers a rule too. A line
/// that is no section, entry or comment is refused.
/// </summary>
internal sealed partial class AnalyzerConfigFile
{
    private const string GlobalConfigPath = ".globalconfig";
    private static readonly string[] LowSeverities = ["none", "silent", "refactoring", "suggestion", "default"];

    private AnalyzerConfigFile(RepositoryFile file) => File = file;

    internal RepositoryFile File { get; }

    /// <summary>The section globs as written, with their 1-based lines.</summary>
    internal List<(string Glob, int Line)> Sections { get; } = [];

    private List<(string Section, string Key, string Value, int Line)> Entries { get; } = [];

    internal static bool Is(RepositoryFile file) => Path.GetExtension(file.Path) is ".editorconfig" || file.Path == GlobalConfigPath;

    internal static AnalyzerConfigFile Parse(RepositoryFile file)
    {
        var config = new AnalyzerConfigFile(file);
        var lines = file.Text.ReplaceLineEndings("\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();

            if (line is [] or ['#' or ';', ..])
            {
                continue;
            }

            if (SectionLine().Match(line) is { Success: true } section)
            {
                config.Sections.Add((section.Groups["glob"].Value, index + 1));
            }
            else if (EntryLine().Match(line) is { Success: true } entry)
            {
                config.Entries.Add((config.Sections.LastOrDefault().Glob ?? string.Empty, entry.Groups["key"].Value, entry.Groups["value"].Value, index + 1));
            }
            else
            {
                throw new InvalidDataException($"{file.Path}:{index + 1}: Suppression ledger: '{line}' is no section, entry or comment. Fix the line.");
            }
        }

        return file.Path != GlobalConfigPath && config.Entries.Find(static entry => Same(entry.Key, "is_global")) is { Line: > 0 } global
            ? throw new InvalidDataException($"{file.Path}:{global.Line}: Suppression ledger: this makes the file a global config. The repository has one, {GlobalConfigPath} at its root. Move the entry there.")
            : config;
    }

    internal IEnumerable<Suppression> Suppressions() =>
        Entries.Where(static entry => Lowers(entry.Key, entry.Value)).Select(entry => new Suppression(
            SuppressionChannels.EditorConfig, File.Path, entry.Line, entry.Section, entry.Key, entry.Value));

    private static bool Lowers(string key, string value) =>
        key.EndsWith(".severity", StringComparison.OrdinalIgnoreCase)
            ? IsLow(value)
            : (Same(key, "generated_code") && Same(value, "true"))
                || (Same(key, "roslynator_analyzers.enabled_by_default") && Same(value, "false"))
                || RuleOption().IsMatch(key)
                || (value.Split(':') is [_, .., var severity] && IsLow(severity));

    private static bool IsLow(string severity) => LowSeverities.Any(low => Same(severity.Trim(), low));

    private static bool Same(string actual, string expected) => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\[(?<glob>(?:[^#;]|\\#|\;)+)\]\s*(?:[#;].*)?$", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex SectionLine();

    [GeneratedRegex(@"^(?<key>[\w.\-]+)\s*[=:]\s*(?<value>.*?)\s*(?:[#;].*)?$", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex EntryLine();

    [GeneratedRegex(@"^(?:[A-Za-z]{1,8}[0-9]{3,5}|dotnet_code_quality)[._]", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex RuleOption();
}
