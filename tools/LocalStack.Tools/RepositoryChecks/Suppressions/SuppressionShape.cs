using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace LocalStack.Tools.RepositoryChecks.Suppressions;

/// <summary>
/// Finds what makes a suppression hard to see: an <c>.editorconfig</c> section declared twice, a section or brace
/// alternative that names files and matches none, and a rule that one file suppresses through two channels. Roslyn's
/// own matcher resolves the globs. Where a reach is unsure it errs wide, which can only report too much.
/// </summary>
internal static class SuppressionShape
{
    private const string Root = "/repository/";
    private const string DiagnosticPrefix = "dotnet_diagnostic.";
    private const string SeveritySuffix = ".severity";
    private static readonly char[] Wildcards = ['*', '?', '[', '{'];

    internal static IEnumerable<Suppression> Find(IReadOnlyList<RepositoryFile> files, IReadOnlyList<Suppression> suppressions)
    {
        var configs = files.Where(AnalyzerConfigFile.Is).Select(AnalyzerConfigFile.Parse).ToArray();
        return
        [
            .. configs.SelectMany(DuplicateSections),
            .. configs.Where(static config => !config.IsGlobal).SelectMany(config => UnmatchedSections(config, files)),
            .. SecondChannels(files, suppressions, configs),
        ];
    }

    private static IEnumerable<Suppression> DuplicateSections(AnalyzerConfigFile config) =>
        config.Sections.GroupBy(static section => section.Glob, StringComparer.Ordinal).SelectMany(static group => group.Skip(1))
            .Select(section => new Suppression(SuppressionChannels.DuplicateSection, config.File.Path, section.Line, section.Glob, "declared again", string.Empty));

    /// <summary>A glob with a <c>/</c> or without a wildcard names files; any other glob names a kind of file, which may have none today.</summary>
    private static IEnumerable<Suppression> UnmatchedSections(AnalyzerConfigFile config, IReadOnlyList<RepositoryFile> files)
    {
        var probes = config.Sections.Where(static section => section.Glob.Contains('/', StringComparison.Ordinal) || section.Glob.IndexOfAny(Wildcards) < 0)
            .SelectMany(static section => GlobAlternatives.Expand(section.Glob).Select(alternative => (section.Glob, section.Line, Alternative: alternative)))
            .ToArray();
        var text = new StringBuilder();
        for (var index = 0; index < probes.Length; index++)
        {
            // An alternative without a "/" is still anchored to the config's folder when its whole glob has one.
            var anchor = probes[index].Glob.Contains('/', StringComparison.Ordinal) && !probes[index].Alternative.Contains('/', StringComparison.Ordinal) ? "/" : string.Empty;
            text.Append(CultureInfo.InvariantCulture, $"[{anchor}{probes[index].Alternative}]\nprobe_{index} = true\n");
        }

        var matcher = AnalyzerConfigSet.Create(new[] { AnalyzerConfig.Parse(text.ToString(), Root + config.File.Path) });
        var matched = files.SelectMany(file => matcher.GetOptionsForSourcePath(Root + file.Path).AnalyzerOptions.Keys).ToHashSet(StringComparer.Ordinal);
        return probes.Where((_, index) => !matched.Contains(string.Create(CultureInfo.InvariantCulture, $"probe_{index}")))
            .Select(probe => new Suppression(SuppressionChannels.UnmatchedSection, config.File.Path, probe.Line, probe.Glob, probe.Alternative, "no file"));
    }

    private static IEnumerable<Suppression> SecondChannels(IReadOnlyList<RepositoryFile> files, IReadOnlyList<Suppression> suppressions, AnalyzerConfigFile[] configs)
    {
        var includes = files.Where(static file => file.Path.EndsWith(".csproj", StringComparison.Ordinal) || Path.GetFileName(file.Path).StartsWith("Directory.Build.", StringComparison.Ordinal))
            .ToDictionary(static file => file.Path, LinkedFiles, StringComparer.Ordinal);
        var editorConfigs = AnalyzerConfigSet.Create(configs.Where(static config => !config.IsGlobal)
            .Select(static config => AnalyzerConfig.Parse(config.File.Text, Root + config.File.Path)).ToList());
        foreach (var path in files.Where(static file => file.IsCSharp).Select(static file => file.Path))
        {
            var severities = editorConfigs.GetOptionsForSourcePath(Root + path).TreeOptions;
            var reaching = suppressions.Where(suppression => Reaches(suppression, path, includes))
                .GroupBy(static suppression => Rule(suppression), StringComparer.Ordinal);
            foreach (var rule in reaching)
            {
                var channels = rule.Select(static suppression => suppression.Channel).ToHashSet(StringComparer.Ordinal);
                if (severities.TryGetValue(rule.Key, out var severity))
                {
                    // The file-level severity wins over a global config, so it either adds a channel or cancels that one.
                    _ = severity is ReportDiagnostic.Suppress or ReportDiagnostic.Hidden or ReportDiagnostic.Info
                        ? channels.Add(SuppressionChannels.EditorConfig)
                        : channels.Remove(SuppressionChannels.GlobalConfig);
                }

                if (channels.Count > 1)
                {
                    var line = rule.Where(suppression => suppression.File == path).Select(static suppression => suppression.Line).FirstOrDefault(1);
                    yield return new Suppression(SuppressionChannels.SecondChannel, path, line, string.Empty, rule.Key, string.Join(" and ", channels.Order(StringComparer.Ordinal)));
                }
            }
        }
    }

    /// <summary>Whether a suppression that names a rule applies to a C# file, before the <c>.editorconfig</c> severities, which Roslyn resolves.</summary>
    private static bool Reaches(Suppression suppression, string path, Dictionary<string, string[]> includes) => suppression.Channel switch
    {
        _ when suppression.Rule == "*" => false,
        SuppressionChannels.Pragma or SuppressionChannels.SuppressMessage or SuppressionChannels.SlopwatchSuppress or SuppressionChannels.SlopwatchIgnore => suppression.File == path,
        SuppressionChannels.SlopwatchBaseline => suppression.Scope == path,
        SuppressionChannels.GlobalConfig => suppression.Rule.StartsWith(DiagnosticPrefix, StringComparison.OrdinalIgnoreCase),
        SuppressionChannels.WarningList when suppression.File.EndsWith(".cs", StringComparison.Ordinal) => suppression.File == path,
        SuppressionChannels.WarningList when includes.TryGetValue(suppression.File, out var linked) =>
            path.StartsWith(Folder(suppression.File), StringComparison.Ordinal) || Array.Exists(linked, prefix => path.StartsWith(prefix, StringComparison.Ordinal)),
        SuppressionChannels.WarningList => true,
        _ => false,
    };

    private static string Rule(Suppression suppression) =>
        suppression.Channel == SuppressionChannels.GlobalConfig && suppression.Rule.EndsWith(SeveritySuffix, StringComparison.OrdinalIgnoreCase)
            ? SuppressionLedgerCheck.NormalizeRule(suppression.Rule[DiagnosticPrefix.Length..^SeveritySuffix.Length])
            : suppression.Rule;

    /// <summary>The files an MSBuild file compiles from another folder, up to the first wildcard of each.</summary>
    private static string[] LinkedFiles(RepositoryFile file) =>
    [
        .. XDocument.Parse(file.Text).Descendants().Where(static element => element.Name.LocalName == "Compile")
            .Select(static element => (string?)element.Attribute("Include")).OfType<string>()
            .Select(include => new Uri(new Uri($"file://{Root}{Folder(file.Path)}"), include.Split(Wildcards)[0]).AbsolutePath)
            .Select(static path => Uri.UnescapeDataString(path)[Root.Length..]),
    ];

    private static string Folder(string path) => path[..(path.AsSpan().LastIndexOf('/') + 1)];
}
