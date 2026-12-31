using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LocalStack.Tools.RepositoryChecks.Suppressions;

/// <summary>
/// Reads the suppressions of an MSBuild file: each rule in a warning list, each property that switches analyzers,
/// their severity, nullable analysis or the check for API breaks as a whole, and Slopwatch comments. The scope is the condition, so that a wider
/// condition moves the ledger. A warning list on an item or a task, or one that takes its rules from another property,
/// is refused, and so are an analyzer config that a project names itself and an analyzer or package that it removes.
/// </summary>
internal static partial class MSBuildSuppressionReader
{
    private static readonly string[] WarningLists = ["NoWarn", "WarningsNotAsErrors", "MSBuildWarningsAsMessages", "MSBuildWarningsNotAsErrors"];

    private static readonly string[] BuildSwitches =
    [
        "TreatWarningsAsErrors", "MSBuildTreatWarningsAsErrors", "CodeAnalysisTreatWarningsAsErrors", "WarningsAsErrors", "EnableNETAnalyzers",
        "EnforceCodeStyleInBuild", "WarningLevel", "Nullable", "CodeAnalysisRuleSet", "EnablePackageValidation",
    ];

    private static readonly string[] BuildSwitchPrefixes = ["RunAnalyzers", "AnalysisLevel", "AnalysisMode"];

    /// <summary>The items that bring an analyzer config with any name into the build, past <see cref="AnalyzerConfigFile"/>.</summary>
    private static readonly string[] ConfigItems = ["GlobalAnalyzerConfigFiles", "EditorConfigFiles"];

    /// <summary>The items that bring an analyzer into the build. Without one, all its rules are silent.</summary>
    private static readonly string[] AnalyzerItems = ["Analyzer", "PackageReference", "GlobalPackageReference"];

    internal static IEnumerable<Suppression> Read(RepositoryFile file)
    {
        var document = XDocument.Parse(file.Text, LoadOptions.SetLineInfo);
        foreach (var element in document.Descendants())
        {
            var name = element.Name.LocalName;
            var line = ((IXmlLineInfo)element).LineNumber;

            if (element.Parent is { } parent && Is(parent.Name.LocalName, "PropertyGroup"))
            {
                foreach (var suppression in Property(file, line, name, element.Value, Condition(element)))
                {
                    yield return suppression;
                }
            }
            else if (IsWarningList(name) || element.Attributes().Any(static attribute => IsWarningList(attribute.Name.LocalName) || Is(attribute.Name.LocalName, "DisabledWarnings")))
            {
                throw new InvalidDataException($"{file.Path}:{line}: Suppression ledger: cannot read a warning list on the item or task <{name}>. Set it as a property.");
            }
            else if (ConfigItems.Any(item => Is(item, name)))
            {
                throw new InvalidDataException($"{file.Path}:{line}: Suppression ledger: <{name}> brings in an analyzer config that the ledger does not read. Move its entries to .editorconfig or .globalconfig.");
            }
            else if (AnalyzerItems.Any(item => Is(item, name)) && (element.Attribute("Remove") is not null || ExcludesAnalyzers(element)))
            {
                throw new InvalidDataException($"{file.Path}:{line}: Suppression ledger: this <{name}> can take an analyzer out of the build. Reference the package only where it belongs, and lower a single rule in .editorconfig.");
            }
        }

        foreach (var suppression in CommentReader.Read(file).SelectMany(comment => CSharpSuppressionReader.SlopwatchIgnores(file, comment)))
        {
            yield return suppression;
        }
    }

    /// <summary>The build properties of a workflow: on its command lines, and as environment variables, which MSBuild reads as properties.</summary>
    internal static IEnumerable<Suppression> CommandLines(RepositoryFile file) =>
        from line in file.Text.ReplaceLineEndings("\n").Split('\n').Select(static (text, index) => (Text: text, Number: index + 1))
        from Match match in CommandLineProperty().Matches(line.Text).Concat(EnvironmentProperty().Matches(line.Text))
        from suppression in Property(file, line.Number, match.Groups["name"] is { Success: true } name ? name.Value : "NoWarn", match.Groups["value"].Value.Trim('"', '\''), match.Groups["environment"].Success ? "environment" : "command line")
        select suppression;

    internal static IEnumerable<Suppression> Property(RepositoryFile file, int line, string name, string value, string scope)
    {
        if (!IsWarningList(name))
        {
            return BuildSwitches.Any(candidate => Is(candidate, name)) || BuildSwitchPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                ? [new Suppression(SuppressionChannels.BuildSwitch, file.Path, line, scope, name, value.Trim())]
                : [];
        }

        var rules = value.Split([';', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(rule => !Is(rule, $"$({name})")).ToArray();
        return Array.Exists(rules, static rule => rule.Contains("$(", StringComparison.Ordinal))
            ? throw new InvalidDataException($"{file.Path}:{line}: Suppression ledger: {name} takes rules from another property. List them in {name} itself.")
            : rules.Select(rule => new Suppression(SuppressionChannels.WarningList, file.Path, line, scope, SuppressionLedgerCheck.NormalizeRule(rule), name));
    }

    private static string Condition(XElement element) =>
        string.Join(" and ", element.AncestorsAndSelf().Select(static ancestor => (string?)ancestor.Attribute("Condition")).OfType<string>()
            .Select(static condition => string.Join(' ', condition.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Reverse());

    /// <summary><c>ExcludeAssets</c> as an attribute or as an element of its own.</summary>
    private static bool ExcludesAnalyzers(XElement reference) =>
        ((string?)reference.Attribute("ExcludeAssets") ?? reference.Elements().FirstOrDefault(static child => Is(child.Name.LocalName, "ExcludeAssets"))?.Value ?? string.Empty)
        .Contains("analyzers", StringComparison.OrdinalIgnoreCase);

    private static bool IsWarningList(string name) => WarningLists.Any(list => Is(list, name));

    private static bool Is(string actual, string expected) => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("""(?:^|\s)(?:(?:--?property|-p|/p)(?::|\s+)(?<name>[A-Za-z]+)=|(?:--?|/)nowarn:)(?<value>"[^"]*"|'[^']*'|\S+)""", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex CommandLineProperty();

    [GeneratedRegex(@"^\s*(?<environment>(?<name>[A-Za-z]+)):\s+(?<value>[^\s=]+)\s*(?:#.*)?$", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex EnvironmentProperty();
}
